using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using HarmonyLib;
using UnityEngine;

namespace Homestead;

// This is a confirmed purchase, not a background deposit. The current owner
// freezes the chest and explicitly authorizes this exact snapshot on an
// authenticated ZRpc connection. A nonce records the one final outcome.
[HarmonyPatch]
internal static class ZoneBlueprintPurchaseHandoff
{
    private const string RequestRpc = "sighsorry.Homestead_PurchaseOwnerV1";
    private const string ResponseRpc = "sighsorry.Homestead_PurchaseOwnerResultV1";
    private const string HelloRpc = "sighsorry.Homestead_PurchaseOwnerHelloV1";
    private const string ReadyRpc = "sighsorry.Homestead_PurchaseOwnerReadyV1";
    private const int MaxSnapshotBytes = 1024 * 1024;
    private const int MaxResults = 1024;
    private const long MaxResultBytes = 128L * 1024 * 1024;
    private static readonly HashSet<ZNetPeer> Connections = new();
    private static readonly HashSet<ZNetPeer> CapableServers = new();
    private static readonly Dictionary<ZNetPeer, (int Count, float Next)> HelloAttempts = new();
    private static readonly Dictionary<string, Outcome> Outcomes = new(StringComparer.Ordinal);
    private static readonly HashSet<ZDOID> Frozen = new();
    private static readonly HashSet<ZDOID> Applying = new();
    private static readonly HashSet<ZDOID> OwnerWrites = new();
    private static readonly Action<Container> Save = AccessTools.MethodDelegate<Action<Container>>(AccessTools.Method(typeof(Container), "Save", Type.EmptyTypes));
    private static readonly Func<Container, bool> Load = AccessTools.MethodDelegate<Func<Container, bool>>(AccessTools.Method(typeof(Container), "Load", Type.EmptyTypes));
    private static readonly AccessTools.FieldRef<Container, uint> LastRevision = AccessTools.FieldRefAccess<Container, uint>("m_lastRevision");
    private static readonly Action<ZDO> Dirty = AccessTools.MethodDelegate<Action<ZDO>>(AccessTools.Method(typeof(ZDO), "IncreaseDataRevision", Type.EmptyTypes));
    private static ClientRequest? _client;
    private static long _world;
    private static long _resultBytes;
    private static bool _processing;
    private static Preparation? _preparing;

    private sealed class Preparation
    {
        internal string Nonce = "";
        internal string Hash = "";
        internal ZDOID Chest;
        internal long Owner;
        internal ushort Generation;
        internal ZoneBlueprintStoreRpcEnvelope? Result;
        internal byte[]? Packet;
    }

    private sealed class ClientRequest
    {
        internal string Nonce = "";
        internal string Hash = "";
        internal ZDOID Chest;
        internal ushort Generation;
        internal long World;
        internal byte[] Packet = Array.Empty<byte>();
        internal float NextSend;
    }

    private sealed class Outcome
    {
        internal string Hash = "";
        internal long Buyer;
        internal string Platform = "";
        internal ZDOID Chest;
        internal long Owner;
        internal ushort Generation;
        internal byte[] Packet = Array.Empty<byte>();
    }

    internal static bool IsFrozen(Component? component)
    {
        ZNetView? view = component ? component.GetComponent<ZNetView>() : null;
        return view && view.IsValid() && Frozen.Contains(view.GetZDO().m_uid);
    }

    internal static bool IsFrozen(ZDO? state) => state != null && Frozen.Contains(state.m_uid);
    private static bool MayMutate(ZDO? state) => state == null || !Frozen.Contains(state.m_uid) || Applying.Contains(state.m_uid);

    [HarmonyPatch(typeof(ZRoutedRpc), nameof(ZRoutedRpc.AddPeer)), HarmonyPostfix]
    private static void Connected(ZNetPeer peer)
    {
        if (!Connections.Add(peer)) return;
        ZoneBlueprintPurchaseDelivery.Register(peer);
        peer.m_rpc.Register<ZPackage>(RequestRpc, (rpc, packet) => ReceiveRequest(peer, packet));
        peer.m_rpc.Register<ZPackage>(ResponseRpc, (rpc, packet) => ReceiveResponse(peer, packet));
        peer.m_rpc.Register<int>(HelloRpc, (rpc, protocol) =>
        {
            if (ZNet.instance && ZNet.instance.IsServer() && peer.IsReady() && protocol == 2)
            {
                ZoneBlueprintPurchaseDelivery.Enable(peer);
                peer.m_rpc.Invoke(ReadyRpc, 2);
            }
            if (ZNet.instance && ZNet.instance.IsServer() && peer.IsReady() && protocol == 1)
                peer.m_rpc.Invoke(ReadyRpc, !CraftFromCompat.IsInstalled || CraftFromCompat.IsAvailable ? 1 : 0);
        });
        peer.m_rpc.Register<int>(ReadyRpc, (rpc, protocol) =>
        {
            if (!ZNet.instance || ZNet.instance.IsServer() || peer != ZNet.instance.GetServerPeer() || !peer.IsReady()) return;
            if (protocol == 2) { ZoneBlueprintPurchaseDelivery.Enable(peer); return; }
            if (protocol == 1) CapableServers.Add(peer);
            else CapableServers.Remove(peer);
        });
    }

    [HarmonyPatch(typeof(ZRoutedRpc), nameof(ZRoutedRpc.RemovePeer)), HarmonyPrefix]
    private static void Disconnected(ZNetPeer peer)
    {
        ZoneBlueprintPurchaseDelivery.Disconnect(peer);
        Connections.Remove(peer);
        CapableServers.Remove(peer);
        HelloAttempts.Remove(peer);
    }

    private static void ProbeCapability(ZNetPeer? server, bool restart = false)
    {
        if (server == null || !server.IsReady() || CapableServers.Contains(server)) return;
        Connected(server);
        HelloAttempts.TryGetValue(server, out var attempt);
        if (restart && attempt.Count >= 15) attempt = default;
        if (attempt.Count >= 15 || Time.realtimeSinceStartup < attempt.Next) return;
        HelloAttempts[server] = (attempt.Count + 1, Time.realtimeSinceStartup + 2f);
        server.m_rpc.Invoke(HelloRpc, 2);
        server.m_rpc.Invoke(HelloRpc, 1);
    }

    internal static void Update()
    {
        // A joining client has a ZNet before it receives the server's world data.
        if (!ZNet.instance || ZNet.instance.GetWorld() == null) return;
        long world = ZNet.instance.GetWorldUID();
        if (_world != 0 && world != 0 && _world != world) Reset();
        if (world != 0) _world = world;
        foreach (ZNetPeer peer in ZNet.instance.GetPeers()) Connected(peer);
        foreach (ZNetPeer peer in Connections.Where(peer => !peer.m_rpc.IsConnected()).ToArray()) Disconnected(peer);
        if (!ZNet.instance.IsServer()) ProbeCapability(ZNet.instance.GetServerPeer());
        if (_client == null || ZNet.instance.IsServer() || world != _client.World || Time.realtimeSinceStartup < _client.NextSend) return;
        ZNetPeer? server = ZNet.instance.GetServerPeer();
        if (server == null || !server.IsReady()) return;
        _client.NextSend = Time.realtimeSinceStartup + 2f;
        server.m_rpc.Invoke(RequestRpc, new ZPackage(_client.Packet));
    }

    internal static bool Begin(ZoneBlueprintStoreChest chest, Player player)
    {
        if (ZNet.instance && !ZNet.instance.IsServer())
        {
            ZNetPeer? server = ZNet.instance.GetServerPeer();
            if (server == null || !CapableServers.Contains(server))
            {
                ProbeCapability(server, restart: true);
                return false;
            }
        }
        if (!ZNet.instance || ZNet.instance.IsServer() || !chest || !player || _client != null ||
            CraftFromCompat.IsBusy(chest) || CraftFromCompat.IsBlocked(chest) ||
            !chest.TryGetZdo(out ZDO? state) || !state!.IsOwner() || state.OwnerRevision == ushort.MaxValue ||
            IsFrozen(state) || !CraftFromCompat.CanDeposit(chest.GetComponent<Container>(), player.GetPlayerID())) return false;
        try
        {
            Container container = chest.GetComponent<Container>();
            if (container.IsInUse() || state.GetInt(ZDOVars.s_inUse) != 0 || container.GetInventory().NrOfItems() != 0) return false;
            Save(container);
            byte[] payload = Snapshot(state);
            if (payload.Length > MaxSnapshotBytes) return false;
            string nonce = Guid.NewGuid().ToString("N");
            ZPackage packet = new();
            packet.Write(nonce);
            packet.Write(ZNet.instance.GetWorldUID());
            packet.Write(state.m_uid);
            packet.Write(player.GetZDOID());
            packet.Write(state.OwnerRevision);
            packet.Write(state.DataRevision);
            packet.Write(state.GetPosition());
            packet.Write(payload);
            _client = new ClientRequest { Nonce = nonce, Hash = Hash(packet.GetArray()), Chest = state.m_uid,
                Generation = state.OwnerRevision, World = ZNet.instance.GetWorldUID(), Packet = packet.GetArray() };
            Frozen.Add(state.m_uid);
            Update();
            return true;
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning($"Could not prepare purchase ownership handoff: {ex.GetBaseException().Message}");
            return false;
        }
    }

    // A failed/retried direct request cannot enter the old routed purchase path.
    internal static bool IsApplying(ZDO? state) => state != null && Applying.Contains(state.m_uid);

    private static void ReceiveRequest(ZNetPeer peer, ZPackage packet)
    {
        if (!ZNet.instance || !ZNet.instance.IsServer() || !peer.IsReady() || packet.Size() > MaxSnapshotBytes + 256) return;
        string nonce = "";
        string hash = Hash(packet.GetArray());
        ZDOID id = ZDOID.None;
        ZDO? state = null;
        long buyer = 0;
        byte[]? previous = null;
        bool transferred = false;
        bool ownsFreeze = false;
        bool ownsProcessing = false;
        ushort transferredGeneration = 0;
        ZoneBlueprintStoreRpcEnvelope? purchase = null;
        try
        {
            nonce = packet.ReadString();
            long world = packet.ReadLong();
            id = packet.ReadZDOID();
            ZDOID character = packet.ReadZDOID();
            ushort generation = packet.ReadUShort();
            uint revision = packet.ReadUInt();
            Vector3 position = packet.ReadVector3();
            int payloadSize = packet.ReadInt();
            if (payloadSize < 0 || payloadSize > MaxSnapshotBytes || packet.Size() - packet.GetPos() != payloadSize) return;
            packet.SetPos(packet.GetPos() - sizeof(int));
            byte[] payload = packet.ReadByteArray();
            if (nonce.Length != 32 || !nonce.All(Uri.IsHexDigit) || world != ZNet.instance.GetWorldUID() ||
                payload.Length > MaxSnapshotBytes) return;
            // A reconnect can have a new character ZDO and peer UID. Authenticate
            // its CURRENT actor before returning an immutable cached outcome.
            ZDO? actor = ZDOMan.instance.GetZDO(peer.m_characterID);
            if (actor == null || actor.GetOwner() != peer.m_uid || actor.GetBool(ZDOVars.s_dead) ||
                actor.GetPrefab() != Game.instance.m_playerPrefab.name.GetStableHashCode()) return;
            buyer = actor.GetLong(ZDOVars.s_playerID);
            if (buyer == 0) return;
            string platform = ZoneBlueprintStoreAccess.ResolveRequesterPlatformId(null, peer.m_uid, buyer);
            if (Outcomes.TryGetValue(nonce, out Outcome cached))
            {
                if (cached.Hash == hash && cached.Buyer == buyer && cached.Platform == platform && cached.Chest == id)
                    peer.m_rpc.Invoke(ResponseRpc, new ZPackage(cached.Packet));
                return;
            }
            if (_processing) return;
            _processing = true;
            ownsProcessing = true;
            state = ZDOMan.instance.GetZDO(id);
            if (character != peer.m_characterID)
            {
                // The first packet may have been lost before a reconnect. Bind
                // cancellation to the authenticated buyer and this chest, then
                // remember it so a late packet from the old socket cannot buy.
                if (state == null || state.GetPrefab() != ZoneBlueprintStoreChestPrefab.PurchasePrefabHash ||
                    state.GetLong(ZoneBlueprintStoreChest.BuyerPlayerIdKey) != buyer ||
                    ZoneBlueprintChestLifecycle.GetOwnerPlatformId(state) != platform) return;
                ValidatePayload(state, payload, buyer, cancellation: true);
                Complete(peer, nonce, hash, buyer, id, state.GetOwner(), state.OwnerRevision,
                    ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.ConfirmPurchase,
                        HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete")), cancelledBeforeApply: true);
                return;
            }
            if (state == null || state.GetOwner() != peer.m_uid || state.OwnerRevision != generation || generation == ushort.MaxValue ||
                Frozen.Contains(id) || Outcomes.Count >= MaxResults || _resultBytes >= MaxResultBytes ||
                (state.GetPosition() - position).sqrMagnitude > 0.0001f ||
                (actor.GetPosition() - position).sqrMagnitude > 16f * 16f)
                throw new InvalidOperationException("Purchase handoff authority changed.");
            ValidatePayload(state, payload, buyer);
            previous = Snapshot(state);
            Frozen.Add(id);
            ownsFreeze = true;
            Applying.Add(id);
            // The authenticated CURRENT owner has frozen and granted this exact
            // value payload. Revision-ahead replicas do not override that grant.
            Replace(state, payload);
            if (!Snapshot(state).SequenceEqual(payload)) throw new InvalidOperationException("Purchase payload verification failed.");
            state.DataRevision = Math.Max(state.DataRevision, revision);
            if (state.DataRevision == uint.MaxValue) throw new InvalidOperationException("Purchase data revision is exhausted.");
            OwnerWrites.Add(id);
            try { state.SetOwner(ZNet.GetUID()); }
            finally { OwnerWrites.Remove(id); }
            Dirty(state);
            transferred = true;
            transferredGeneration = state.OwnerRevision;
            if (!CraftFromCompat.AcceptHandoff(state, peer, generation, payload))
                throw new InvalidOperationException("Purchase ownership proof could not be reconciled.");
            ZNetView? view = ZNetScene.instance.FindInstance(state);
            Container? container = view ? view.GetComponent<Container>() : null;
            if (container)
            {
                LastRevision(container) = state.DataRevision ^ 0x80000000u;
                Load(container);
                if (LastRevision(container) != state.DataRevision) throw new InvalidOperationException("Purchase inventory refresh failed.");
            }
            string listing = state.GetString(ZoneBlueprintStoreChest.ListingIdKey, "");
            string offer = state.GetString(ZoneBlueprintStoreChest.OfferIdKey, "");
            string name = peer.m_playerName;
            _preparing = new Preparation { Nonce = nonce, Hash = hash, Chest = id, Owner = ZNet.GetUID(), Generation = transferredGeneration };
            HomesteadCommandResult result = ZoneBlueprintStorePurchaseAction.ExecuteConfirm(listing, buyer, name, peer.m_uid,
                directChest: null, out purchase, offer, id, actor.GetPosition());
            Complete(peer, nonce, hash, buyer, id, ZNet.GetUID(), (ushort)(generation + 1), purchase ??
                ZoneBlueprintStoreDtos.Status(ZoneBlueprintStoreRpcType.ConfirmPurchase, result.Success, result.Message));
        }
        catch (Exception ex)
        {
            // ExecuteConfirm sets the final blueprint response immediately after
            // payment. Notification/cleanup exceptions must not turn it into failure.
            if (purchase != null)
                Complete(peer, nonce, hash, buyer, id, ZNet.GetUID(), transferredGeneration, purchase);
            else
            {
                if (!transferred && state != null && previous != null)
                {
                    try { Replace(state, previous); Dirty(state); }
                    catch (Exception restore) { HomesteadPlugin.HomesteadLogger.LogError($"Purchase handoff restore failed: {restore}"); }
                }
                if (nonce.Length == 32 && buyer != 0)
                    Complete(peer, nonce, hash, buyer, id, state?.GetOwner() ?? 0, state?.OwnerRevision ?? 0,
                        ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.ConfirmPurchase,
                            HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete")));
                HomesteadPlugin.HomesteadLogger.LogWarning($"Purchase handoff rejected: {ex.GetBaseException().Message}");
            }
        }
        finally
        {
            if (ownsFreeze) { Applying.Remove(id); Frozen.Remove(id); }
            if (ownsProcessing) { _processing = false; _preparing = null; }
        }
    }

    // Called by ExecuteConfirm before seller credit or escrow consumption. Keep
    // the exact successful response bytes so a post-payment size change cannot
    // strand the purchase outside the retry cache or the client's receive cap.
    internal static bool CanDeliverOutcome(ZoneBlueprintStoreRpcEnvelope result)
    {
        if (_preparing == null) return false;
        byte[] bytes = BuildResponse(_preparing.Nonce, _preparing.Hash, _preparing.Chest,
            _preparing.Owner, _preparing.Generation, result, false);
        if (bytes.Length > 32 * 1024 * 1024 || Outcomes.Count >= MaxResults || _resultBytes + bytes.Length > MaxResultBytes) return false;
        _preparing.Result = result;
        _preparing.Packet = bytes;
        return true;
    }

    private static void Complete(ZNetPeer peer, string nonce, string hash, long buyer, ZDOID id, long owner, ushort generation,
        ZoneBlueprintStoreRpcEnvelope result, bool cancelledBeforeApply = false)
    {
        byte[] bytes = _preparing != null && ReferenceEquals(_preparing.Result, result) && _preparing.Packet != null
            ? _preparing.Packet : BuildResponse(nonce, hash, id, owner, generation, result, cancelledBeforeApply);
        // Keep a final outcome for the whole server world session, including after
        // chest destruction and reconnect. Never evict a success on a timeout.
        if (!Outcomes.ContainsKey(nonce) && Outcomes.Count < MaxResults && _resultBytes + bytes.Length <= MaxResultBytes)
        {
            Outcomes.Add(nonce, new Outcome { Hash = hash, Buyer = buyer,
                Platform = ZoneBlueprintStoreAccess.ResolveRequesterPlatformId(null, peer.m_uid, buyer),
                Chest = id, Owner = owner, Generation = generation, Packet = bytes });
            _resultBytes += bytes.Length;
        }
        peer.m_rpc.Invoke(ResponseRpc, new ZPackage(Outcomes.TryGetValue(nonce, out Outcome cached) ? cached.Packet : bytes));
    }

    private static byte[] BuildResponse(string nonce, string hash, ZDOID id, long owner, ushort generation,
        ZoneBlueprintStoreRpcEnvelope result, bool cancelledBeforeApply)
    {
        ZPackage response = new();
        response.Write(nonce);
        response.Write(hash);
        response.Write(id);
        response.Write(owner);
        response.Write(generation);
        response.Write(cancelledBeforeApply);
        response.Write(HomesteadYaml.Serialize(result));
        response.Write(result.BlueprintPayload ?? Array.Empty<byte>());
        return response.GetArray();
    }

    private static void ReceiveResponse(ZNetPeer peer, ZPackage packet)
    {
        if (!ZNet.instance || ZNet.instance.IsServer() || peer != ZNet.instance.GetServerPeer() || !peer.IsReady() || _client == null ||
            packet.Size() > 32 * 1024 * 1024) return;
        try
        {
            string nonce = packet.ReadString();
            string hash = packet.ReadString();
            ZDOID id = packet.ReadZDOID();
            long owner = packet.ReadLong();
            ushort generation = packet.ReadUShort();
            bool cancelledBeforeApply = packet.ReadBool();
            if (nonce != _client.Nonce || hash != _client.Hash || id != _client.Chest) return;
            if (!cancelledBeforeApply && generation < _client.Generation) return;
            var result = HomesteadYaml.Deserialize<ZoneBlueprintStoreRpcEnvelope>(packet.ReadString());
            result.BlueprintPayload = packet.ReadByteArray();
            ZDO? state = ZDOMan.instance.GetZDO(id);
            if (state != null && generation >= state.OwnerRevision && owner != 0)
            {
                OwnerWrites.Add(id);
                try { state.SetOwner(owner); state.OwnerRevision = generation; }
                finally { OwnerWrites.Remove(id); }
            }
            if (!cancelledBeforeApply && state != null && state.IsOwner() && generation != _client.Generation) return;
            _client = null;
            Frozen.Remove(id);
            ZoneBlueprintStoreRpcTransport.HandleResponse(result);
        }
        catch (Exception ex) { HomesteadPlugin.HomesteadLogger.LogWarning($"Invalid purchase ownership result: {ex.GetBaseException().Message}"); }
    }

    private static void ValidatePayload(ZDO current, byte[] payload, long buyer, bool cancellation = false)
    {
        ZDO shadow = new() { m_uid = new ZDOID(BitConverter.ToInt64(Guid.NewGuid().ToByteArray(), 0), uint.MaxValue) };
        shadow.Init();
        try
        {
            shadow.Deserialize(new ZPackage(payload));
            if (cancellation)
            {
                if (shadow.GetPrefab() != current.GetPrefab() || shadow.GetLong(ZoneBlueprintStoreChest.BuyerPlayerIdKey) != buyer ||
                    ZoneBlueprintChestLifecycle.GetOwnerPlatformId(shadow) != ZoneBlueprintChestLifecycle.GetOwnerPlatformId(current))
                    throw new InvalidOperationException("Purchase cancellation identity mismatch.");
                return;
            }
            if (current.GetPrefab() != ZoneBlueprintStoreChestPrefab.PurchasePrefabHash || shadow.GetPrefab() != current.GetPrefab() ||
                current.GetLong(ZoneBlueprintStoreChest.BuyerPlayerIdKey) != buyer || shadow.GetLong(ZoneBlueprintStoreChest.BuyerPlayerIdKey) != buyer ||
                current.GetBool(ZoneBlueprintStoreChest.ConfirmedKey) || shadow.GetBool(ZoneBlueprintStoreChest.ConfirmedKey) ||
                current.GetInt(ZDOVars.s_inUse) != 0 || shadow.GetInt(ZDOVars.s_inUse) != 0 ||
                current.GetLong(ZDOVars.s_creator) != shadow.GetLong(ZDOVars.s_creator))
                throw new InvalidOperationException("Purchase snapshot identity mismatch.");
            foreach (string key in new[] { ZoneBlueprintStoreChest.ModeKey, ZoneBlueprintStoreChest.ListingIdKey,
                ZoneBlueprintStoreChest.OfferIdKey, ZoneBlueprintStoreChest.BlueprintNameKey, ZoneBlueprintStoreChest.BlueprintFileKey,
                "hs_store_price_payload" })
                if (current.GetString(key, "") != shadow.GetString(key, "")) throw new InvalidOperationException("Purchase snapshot contract changed.");
            if (shadow.GetString(ZoneBlueprintStoreChest.ModeKey, "") != ZoneBlueprintStoreChest.ModePurchase ||
                ZoneBlueprintChestLifecycle.GetOwnerPlatformId(current) != ZoneBlueprintChestLifecycle.GetOwnerPlatformId(shadow))
                throw new InvalidOperationException("Purchase snapshot buyer contract changed.");
            if (!HasEmptyPhysicalInventory(shadow)) throw new InvalidOperationException("Remove remaining items before confirming this purchase.");
        }
        finally { shadow.Reset(); }
    }

    private static byte[] Snapshot(ZDO state) { ZPackage packet = new(); state.Serialize(packet); return packet.GetArray(); }
    private static bool HasEmptyPhysicalInventory(ZDO state)
    {
        byte[]? bytes = state.GetByteArray(ZDOVars.s_items);
        if (bytes == null || bytes.Length == 0) return false;
        try
        {
            ZPackage inventory = new(bytes);
            return inventory.ReadInt() == 110 && inventory.ReadUShort() == 0 && inventory.GetPos() == inventory.Size();
        }
        catch { return false; }
    }
    private static string Hash(byte[] data) { using SHA256 hash = SHA256.Create(); return Convert.ToBase64String(hash.ComputeHash(data)); }
    private static void Replace(ZDO state, byte[] payload)
    {
        ZDOExtraData.GetData(state.m_uid, out var floats, out var vectors, out var rotations, out var ints,
            out var longs, out var strings, out var bytes, out _);
        foreach (int key in SnapshotKeys(floats)) ZDOExtraData.RemoveFloat(state.m_uid, key);
        foreach (int key in SnapshotKeys(vectors)) ZDOExtraData.RemoveVec3(state.m_uid, key);
        foreach (int key in SnapshotKeys(rotations)) ZDOExtraData.RemoveQuaternion(state.m_uid, key);
        foreach (int key in SnapshotKeys(ints)) ZDOExtraData.RemoveInt(state.m_uid, key);
        foreach (int key in SnapshotKeys(longs)) ZDOExtraData.RemoveLong(state.m_uid, key);
        foreach (int key in SnapshotKeys(strings)) ZDOExtraData.RemoveString(state.m_uid, key);
        foreach (int key in SnapshotKeys(bytes)) ZDOExtraData.RemoveByteArray(state.m_uid, key);
        state.Deserialize(new ZPackage(payload));
    }

    private static int[] SnapshotKeys<T>(FastIterableKeyValues<int, T> values)
    {
        // GetData returns a view into the arrays that Remove mutates.
        if (values.Count == 0) return Array.Empty<int>();
        int[] keys = new int[values.Count];
        for (int i = 0; i < keys.Length; i++) keys[i] = values[i].Key;
        return keys;
    }

    // Reconnect to the same world retains the immutable pending request. A world
    // change/shutdown drops references; remote-owned ledgers still cannot be written.
    internal static void Reset()
    {
        _client = null;
        Frozen.Clear(); Applying.Clear(); OwnerWrites.Clear(); Outcomes.Clear(); Connections.Clear(); _resultBytes = 0; _world = 0;
        _processing = false; _preparing = null;
        CapableServers.Clear(); HelloAttempts.Clear();
        ZoneBlueprintPurchaseDelivery.ResetPeers();
        ZoneBlueprintPurchaseDelivery.Reset();
    }

    [HarmonyPatch(typeof(ZDO), nameof(ZDO.SetOwner)), HarmonyPrefix]
    private static bool OwnerChange(ZDO __instance) => !Frozen.Contains(__instance.m_uid) || OwnerWrites.Contains(__instance.m_uid);
    [HarmonyPatch(typeof(ZNetView), nameof(ZNetView.IsOwner)), HarmonyPostfix]
    private static void OwnerView(ZNetView __instance, ref bool __result)
    {
        ZDO? state = __instance.GetZDO();
        if (__result && state != null && Frozen.Contains(state.m_uid) && !Applying.Contains(state.m_uid)) __result = false;
    }
    [HarmonyPatch(typeof(Container), "Load"), HarmonyPrefix]
    private static bool LoadGuard(Container __instance) => MayMutate(__instance.GetComponent<ZNetView>()?.GetZDO());
    [HarmonyPatch(typeof(Container), "Save"), HarmonyPrefix]
    private static bool SaveGuard(Container __instance) => MayMutate(__instance.GetComponent<ZNetView>()?.GetZDO());
    [HarmonyPatch(typeof(Container), "RPC_RequestOpen"), HarmonyPrefix]
    private static bool OpenGuard(Container __instance) => !IsFrozen(__instance);
    [HarmonyPatch(typeof(Container), "RPC_RequestStack"), HarmonyPrefix]
    private static bool StackGuard(Container __instance) => !IsFrozen(__instance);
    [HarmonyPatch(typeof(Container), "RPC_RequestTakeAll"), HarmonyPrefix]
    private static bool TakeGuard(Container __instance) => !IsFrozen(__instance);
    [HarmonyPatch(typeof(ZNetScene), nameof(ZNetScene.Destroy)), HarmonyPrefix]
    private static bool DestroyGuard(GameObject go) => !go || MayMutate(go.GetComponent<ZNetView>()?.GetZDO());
}
