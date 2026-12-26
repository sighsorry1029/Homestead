using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Homestead;

// The server keeps a reference to the immutable store draft until this buyer acknowledges a local save.
internal static class ZoneBlueprintPurchaseDelivery
{
    private const string RequestRpc = "sighsorry.Homestead_ClaimPurchaseV1";
    private const string ResultRpc = "sighsorry.Homestead_ClaimPurchaseResultV1";
    private const string HelloRpc = "sighsorry.Homestead_DeliveryHelloV1";
    private const string ReadyRpc = "sighsorry.Homestead_DeliveryReadyV1";
    private const float RetrySeconds = 8f;
    private static readonly HashSet<ZNetPeer> Supported = new();
    private static readonly Dictionary<ZNetPeer, float> NextFetch = new();
    private static float _nextCheck;
    private static string _cursor = "";

    internal static void Register(ZNetPeer peer)
    {
        peer.m_rpc.Register<int>(HelloRpc, (_, protocol) =>
        {
            if (protocol != 1 || !ZNet.instance || !ZNet.instance.IsServer() || !peer.IsReady() ||
                ZNet.instance.GetPeer(peer.m_uid) != peer) return;
            Supported.Add(peer);
            peer.m_rpc.Invoke(ReadyRpc, 1);
        });
        peer.m_rpc.Register<int>(ReadyRpc, (_, protocol) =>
        {
            if (protocol == 1 && ZNet.instance && !ZNet.instance.IsServer() && peer.IsReady() &&
                ZNet.instance.GetServerPeer() == peer && Supported.Add(peer)) Reset();
        });
        peer.m_rpc.Register<ZPackage>(RequestRpc, (_, packet) => ReceiveRequest(peer, packet));
        peer.m_rpc.Register<ZPackage>(ResultRpc, (_, packet) =>
        {
            if (!ZNet.instance || ZNet.instance.IsServer() || peer != ZNet.instance.GetServerPeer() || !peer.IsReady()) return;
            try
            {
                string yaml = ZoneBlueprintNetworkPayload.ReadEnvelope(packet, out byte[] bytes);
                var result = HomesteadYaml.Deserialize<ZoneBlueprintStorePurchaseCompleteResponse>(yaml);
                result.BlueprintPayload = bytes;
                Receive(result);
            }
            catch (Exception ex) { Log(ex); }
        });
    }

    internal static void CheckServer()
    {
        var server = ZNet.instance.GetServerPeer();
        if (server != null && server.IsReady() && !Supported.Contains(server)) server.m_rpc.Invoke(HelloRpc, 1);
    }

    internal static bool CanRecover(long sender) => sender == 0 || Supported.Contains(ZNet.instance.GetPeer(sender));
    internal static void Disconnect(ZNetPeer peer) { Supported.Remove(peer); NextFetch.Remove(peer); }
    internal static void ResetPeers() { Supported.Clear(); NextFetch.Clear(); }

    internal static void Reset()
    {
        _cursor = "";
        _nextCheck = 0f;
    }

    internal static void Update()
    {
        if (Time.unscaledTime < _nextCheck || !Player.m_localPlayer || !ZNet.instance) return;
        _nextCheck = Time.unscaledTime + RetrySeconds;
        Send(_cursor, acknowledge: false);
    }

    internal static bool ForCurrentPlayer(ZoneBlueprintStorePurchaseCompleteResponse result) =>
        Player.m_localPlayer && ZNet.instance && result.Buyer != 0 && result.World != 0 && result.World == ZNet.instance.GetWorldUID() &&
        result.Buyer == Player.m_localPlayer.GetPlayerID();

    internal static void Saved(ZoneBlueprintStorePurchaseCompleteResponse result)
    {
        if (!ForCurrentPlayer(result)) return;
        ScheduleRetry(result.ReceiptId);
        Send(result.ReceiptId, acknowledge: true);
    }

    internal static void ScheduleRetry(string receipt)
    {
        _cursor = receipt;
        _nextCheck = Time.unscaledTime + RetrySeconds;
    }

    private static void Send(string id, bool acknowledge)
    {
        if (!Player.m_localPlayer || !ZNet.instance) return;
        long world = ZNet.instance.GetWorldUID();
        if (world == 0) return;
        try
        {
            if (ZNet.instance.IsServer())
            {
                var player = Player.m_localPlayer;
                var buyer = ZoneBlueprintStoreAccess.ResolveRequesterActor(player, 0L, player.GetPlayerID());
                var result = Process(world, buyer, id, acknowledge);
                if (result != null) Receive(result);
                return;
            }

            ZNetPeer peer = ZNet.instance.GetServerPeer();
            if (peer == null || !peer.IsReady() || !Supported.Contains(peer)) return;
            ZPackage packet = new();
            packet.Write(world);
            packet.Write(id);
            packet.Write(acknowledge);
            peer.m_rpc.Invoke(RequestRpc, packet);
        }
        catch (Exception ex) { Log(ex); }
    }

    private static void ReceiveRequest(ZNetPeer peer, ZPackage packet)
    {
        if (!ZNet.instance || !ZNet.instance.IsServer() || !peer.IsReady() || !Supported.Contains(peer) ||
            packet.Size() > 64 || !ZoneBlueprintNetworkPayload.TryReserveIngress(peer.m_uid, out _)) return;
        try
        {
            long world = packet.ReadLong();
            string id = packet.ReadString();
            bool acknowledge = packet.ReadBool();
            if (world == 0 || world != ZNet.instance.GetWorldUID() || packet.GetPos() != packet.Size() ||
                (id.Length != 0 || acknowledge) && !Guid.TryParseExact(id, "N", out _)) return;
            ZDO actor = ZDOMan.instance.GetZDO(peer.m_characterID);
            if (actor == null || actor.GetOwner() != peer.m_uid || actor.GetPrefab() != Game.instance.m_playerPrefab.name.GetStableHashCode()) return;
            long buyerId = actor.GetLong(ZDOVars.s_playerID);
            if (buyerId == 0) return;
            if (!acknowledge)
            {
                if (NextFetch.TryGetValue(peer, out float next) && Time.unscaledTime < next) return;
                NextFetch[peer] = Time.unscaledTime + 4f;
            }

            var buyer = ZoneBlueprintStoreAccess.ResolveRequesterActor(null, peer.m_uid, buyerId);
            var result = Process(world, buyer, id, acknowledge);
            if (result == null) return;
            ZPackage response = new();
            ZoneBlueprintNetworkPayload.WriteEnvelope(response, HomesteadYaml.Serialize(result), result.BlueprintPayload);
            peer.m_rpc.Invoke(ResultRpc, response);
        }
        catch (Exception ex) { Log(ex); }
    }

    private static ZoneBlueprintStorePurchaseCompleteResponse? Process(long world, ZoneBlueprintStoreActor buyer, string id, bool acknowledge)
    {
        if (!buyer.IsValid || string.IsNullOrEmpty(buyer.PlatformId)) return null;
        var catalog = ZoneBlueprintStoreDraftRepository.LoadCatalogForEdit();
        var mine = catalog.PendingDeliveries.Where(r => r.Paid && r.World == world && r.Buyer == buyer.PlayerId &&
            r.Platform == buyer.PlatformId).ToList();
        int index = mine.FindIndex(r => r.Id == id);
        if (acknowledge)
        {
            if (index >= 0)
            {
                catalog.PendingDeliveries.Remove(mine[index]);
                if (!ZoneBlueprintStoreDraftRepository.TrySaveCatalogImmediate(catalog, out string error)) throw new IOException(error);
            }
            return null;
        }

        var result = new ZoneBlueprintStorePurchaseCompleteResponse { World = world, Buyer = buyer.PlayerId, QueryCursor = id };
        if (mine.Count == 0) return result;
        var receipt = mine[(index + 1) % mine.Count];
        result.ReceiptId = receipt.Id;
        if (!ZoneBlueprintStoreDraftRepository.TryLoadBlueprintFile(receipt.BlueprintFile, out var blueprint, out string reason) ||
            !ZoneBlueprintNetworkPayload.TryCreatePurchasePayload(blueprint, out var bytes, out reason))
        {
            result.Message = reason;
            return result;
        }
        result.Success = true;
        result.ListingId = receipt.ListingId;
        result.OfferId = receipt.OfferId;
        result.Name = receipt.Name;
        result.Message = HomesteadLocalization.Text("hs_store_purchase_recovered");
        result.BlueprintPayload = bytes;
        return result;
    }

    private static void Receive(ZoneBlueprintStorePurchaseCompleteResponse result)
    {
        if (!ForCurrentPlayer(result)) return;
        if (!result.Success && result.ReceiptId.Length == 0)
        {
            // A subsequent shop visit also checks for a lost purchase result or acknowledgement.
            if (result.QueryCursor == _cursor) _nextCheck = float.PositiveInfinity;
            return;
        }
        if (!Guid.TryParseExact(result.ReceiptId, "N", out _)) return;
        ScheduleRetry(result.ReceiptId);
        ZoneBlueprintStoreRpcTransport.HandlePurchasedBlueprint(result);
    }

    private static void Log(Exception ex) =>
        HomesteadPlugin.HomesteadLogger.LogWarning($"Could not synchronize an outstanding blueprint purchase: {ex.Message}");
}
