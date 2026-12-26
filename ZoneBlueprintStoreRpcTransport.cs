using System;
using System.Collections.Generic;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Homestead;

[HarmonyPatch]
internal static class ZoneBlueprintStoreRpcTransport
{
    private const string RequestRpcName = HomesteadPlugin.ModGUID + "_BlueprintStoreRequest";
    private const string ResponseRpcName = HomesteadPlugin.ModGUID + "_BlueprintStoreResponse";
    private static readonly HashSet<ZNetPeer> Connections = [];
    private static ManualLogSource _logger = null!;
    private static float _nextPeerCheck;

    public static void Initialize(ManualLogSource logger)
    {
        _logger = logger;
    }

    // Bind requests to their real connection. In particular, an inventory transfer must
    // never accept an actor ID or a reply address supplied by another routed client.
    [HarmonyPatch(typeof(ZRoutedRpc), nameof(ZRoutedRpc.AddPeer)), HarmonyPostfix]
    private static void RegisterPeer(ZNetPeer peer)
    {
        if (!Connections.Add(peer)) return;
        ZoneBlueprintPurchaseDelivery.Register(peer);
        peer.m_rpc.Register<ZPackage>(RequestRpcName, (_, packet) =>
        {
            if (!ZNet.instance || !ZNet.instance.IsServer() || !peer.IsReady() || ZNet.instance.GetPeer(peer.m_uid) != peer) return;
            ZDOID character = peer.m_characterID;
            ZoneBlueprintRpcTransport.HandleServerRequest<ZoneBlueprintStoreRpcEnvelope>(
                peer.m_uid, packet, _logger, "Blueprint store RPC", CreateError,
                (request, sender) => ZNet.instance && ZNet.instance.GetPeer(sender) == peer &&
                    peer.IsReady() && character == peer.m_characterID
                    ? ExecuteRequest(request, null, sender) : CreateError(HomesteadLocalization.Text("hs_common_player_not_ready")),
                (sender, result) => { if (ZNet.instance && ZNet.instance.GetPeer(sender) == peer) SendResponse(sender, result); });
        });
        peer.m_rpc.Register<ZPackage>(ResponseRpcName, (_, packet) =>
        {
            if (ZNet.instance && !ZNet.instance.IsServer() && peer.IsReady() && ZNet.instance.GetServerPeer() == peer)
                ZoneBlueprintRpcTransport.HandleClientResponse<ZoneBlueprintStoreRpcEnvelope>(peer.m_uid, packet, _logger, "blueprint store", HandleResponse);
        });
    }

    internal static void DispatchRequest<TPayload>(string type, TPayload request, Player? player)
    {
        if (ZNet.instance == null)
        {
            ZoneBlueprintStoreVisuals.Message(HomesteadLocalization.Text("hs_common_world_not_ready"), MessageHud.MessageType.Center);
            return;
        }

        ZoneBlueprintStoreRpcEnvelope envelope = CreateEnvelope(type, request);
        if (ZNet.instance.IsServer())
        {
            ZoneBlueprintStoreRpcEnvelope response;
            try
            {
                response = ExecuteRequest(envelope, player, sender: 0L);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Blueprint store local request failed: {ex}");
                response = CreateError(ex.Message);
            }

            HandleResponse(response);
            return;
        }

        var server = ZNet.instance.GetServerPeer();
        if (server != null && server.IsReady())
            server.m_rpc.Invoke(RequestRpcName, ZoneBlueprintRpcTransport.WritePackage(envelope));
    }

    [HarmonyPatch(typeof(ZRoutedRpc), nameof(ZRoutedRpc.RemovePeer)), HarmonyPrefix]
    private static void Disconnect(ZNetPeer peer)
    {
        Connections.Remove(peer);
        ZoneBlueprintPurchaseDelivery.Disconnect(peer);
    }

    internal static void Update()
    {
        // Reattach after a world reset or a peer added before initialization.
        if (!ZNet.instance || Time.unscaledTime < _nextPeerCheck || ZNet.instance.GetWorld() == null) return;
        _nextPeerCheck = Time.unscaledTime + 2f;
        foreach (var peer in ZNet.instance.GetPeers()) RegisterPeer(peer);
        Connections.RemoveWhere(peer =>
        {
            if (peer.m_rpc.IsConnected()) return false;
            ZoneBlueprintPurchaseDelivery.Disconnect(peer);
            return true;
        });
        if (!ZNet.instance.IsServer()) ZoneBlueprintPurchaseDelivery.CheckServer();
    }

    internal static void ResetForWorldSession()
    {
        _nextPeerCheck = 0f;
        Connections.Clear();
        ZoneBlueprintPurchaseDelivery.ResetPeers();
    }

    internal static void SendResponse(long target, ZoneBlueprintStoreRpcEnvelope response)
    {
        var peer = ZNet.instance.GetPeer(target);
        if (peer != null && peer.IsReady()) peer.m_rpc.Invoke(ResponseRpcName, ZoneBlueprintRpcTransport.WritePackage(response));
    }

    internal static void HandleResponse(ZoneBlueprintStoreRpcEnvelope response)
    {
        if (response.Type == ZoneBlueprintStoreRpcType.List)
        {
            HandleListResponse(response);
            return;
        }

        if (response.Type == ZoneBlueprintStoreRpcType.SyncHidden)
        {
            return;
        }

        if (ZoneBlueprintStoreNotifications.TryHandleNotificationResponse(response))
        {
            return;
        }

        switch (response.Type)
        {
            case ZoneBlueprintStoreRpcType.Preview:
                HandlePreviewResponse(response);
                return;
            case ZoneBlueprintStoreRpcType.Delist:
                HandleListingPatchStatusResponse(response, refreshOffers: false);
                return;
            case ZoneBlueprintStoreRpcType.EditPrice:
            case ZoneBlueprintStoreRpcType.CreateOffer:
            case ZoneBlueprintStoreRpcType.DecideOffer:
            case ZoneBlueprintStoreRpcType.DeleteOffer:
                HandleListingPatchStatusResponse(
                    response,
                    refreshOffers: response.Type == ZoneBlueprintStoreRpcType.DecideOffer ||
                                   response.Type == ZoneBlueprintStoreRpcType.DeleteOffer);
                return;
            case ZoneBlueprintStoreRpcType.ListOffers:
                ZoneBlueprintStoreOffersUi.SetOffers(ReadPayload<ZoneBlueprintStoreListOffersResponse>(response));
                return;
            case ZoneBlueprintStoreRpcType.Publish:
                ZoneBlueprintStorePriceInputUi.Published(ReadPayload<ZoneBlueprintStoreStatusResponse>(response));
                break;
            case ZoneBlueprintStoreRpcType.Trade:
                ZoneBlueprintStoreTrade.Receive(ReadPayload<StoreTradeReply>(response));
                return;
        }

        HandleStatusResponse(response);
    }

    private static void HandleListResponse(ZoneBlueprintStoreRpcEnvelope response)
    {
        ZoneBlueprintStoreListResponse payload = ReadPayload<ZoneBlueprintStoreListResponse>(response);
        if (payload.IconsOnly)
        {
            ZoneBlueprintStoreUi.ApplyListingIcons(payload);
            return;
        }

        if (!ZoneBlueprintStoreUi.SetListings(payload))
        {
            return;
        }

        if (payload.Notifications.Count > 0)
        {
            ZoneBlueprintStoreNotificationsUi.SetNotifications(payload.Notifications);
        }
    }

    private static void HandlePreviewResponse(ZoneBlueprintStoreRpcEnvelope response)
    {
        ZoneBlueprintStorePreviewResponse payload = ReadPayload<ZoneBlueprintStorePreviewResponse>(response);
        if (!ZoneBlueprintStore.TryAcceptPreviewResponse(payload.RequestId, payload.ListingId, payload.OfferId))
        {
            return;
        }

        string reason = payload.Message;
        if (payload.Success && ZoneBlueprintNetworkPayload.TryDeserializeBlueprintPayload(payload.BlueprintPayload,
                payload.BlueprintEncoding, out ZoneBlueprintFile blueprint, out reason))
        {
            ZoneBlueprintStorePreviewTool.Activate(payload.Name, blueprint);
            return;
        }

        ZoneBlueprintStoreTradeUi.ReturnFromPreview();
        ZoneBlueprintStoreTradeUi.Status(reason);
    }

    internal static void HandlePurchasedBlueprint(ZoneBlueprintStorePurchaseCompleteResponse payload)
    {
        if (!Guid.TryParseExact(payload.ReceiptId, "N", out _) || !ZoneBlueprintPurchaseDelivery.ForCurrentPlayer(payload)) return;
        if (payload.Success)
        {
            if (ZoneBlueprintNetworkPayload.TryDeserializeBlueprintPayload(payload.BlueprintPayload, payload.BlueprintEncoding, out ZoneBlueprintFile blueprint, out string reason))
            {
                if (!TrySavePurchasedBlueprint(payload, blueprint, out Exception? error))
                {
                    ZoneBlueprintPurchaseDelivery.ScheduleRetry(payload.ReceiptId);
                    _logger.LogWarning($"Purchased blueprint '{payload.Name}' awaits local save: {error?.Message}");
                    ZoneBlueprintStoreVisuals.Message(HomesteadLocalization.Text("hs_store_purchase_save_pending"), MessageHud.MessageType.Center);
                }
                else ZoneBlueprintPurchaseDelivery.Saved(payload);
            }
            else
            {
                ZoneBlueprintStoreVisuals.Message(reason, MessageHud.MessageType.Center);
            }

            return;
        }

        ShowStatusMessage(payload.Message, success: false);
    }

    private static bool TrySavePurchasedBlueprint(
        ZoneBlueprintStorePurchaseCompleteResponse payload,
        ZoneBlueprintFile blueprint,
        out Exception? error)
    {
        string path;
        try
        {
            path = ZoneBlueprintCommands.SavePurchaseFile(payload.Name, blueprint, payload.ReceiptId ?? "", out bool alreadySaved);
            if (alreadySaved)
            {
                error = null;
                return true;
            }
        }
        catch (Exception ex)
        {
            error = ex;
            return false;
        }

        error = null;
        ZoneBlueprintStoreVisuals.PlayTradeSound();
        try
        {
            ZoneBlueprintSaveTool.QueueMenuRefresh(blueprint.Name);
            ZoneBlueprintStoreVisuals.Message(
                HomesteadLocalization.Format("hs_store_purchase_saved_to_path", payload.Message, path),
                MessageHud.MessageType.TopLeft);
        }
        catch (Exception ex)
        {
            _logger.LogWarning($"Purchased blueprint was saved to '{path}', but completion UI failed: {ex}");
        }

        return true;
    }

    private static void HandleListingPatchStatusResponse(ZoneBlueprintStoreRpcEnvelope response, bool refreshOffers)
    {
        ZoneBlueprintStoreStatusResponse payload = ReadPayload<ZoneBlueprintStoreStatusResponse>(response);
        ShowStatusMessage(payload.Message, payload.Success);
        if (!payload.Success)
        {
            return;
        }

        if (refreshOffers)
        {
            ZoneBlueprintStoreOffersUi.RefreshCurrent();
        }

        if (!ZoneBlueprintStoreUi.TryApplyListingPatch(payload))
        {
            ZoneBlueprintStore.ScheduleListingRefresh();
        }
    }

    private static void HandleStatusResponse(ZoneBlueprintStoreRpcEnvelope response)
    {
        ZoneBlueprintStoreStatusResponse status = ReadPayload<ZoneBlueprintStoreStatusResponse>(response);
        ShowStatusMessage(status.Message, status.Success);
    }

    private static void ShowStatusMessage(string message, bool success)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            ZoneBlueprintStoreVisuals.Message(message, success ? MessageHud.MessageType.TopLeft : MessageHud.MessageType.Center);
        }
    }

    internal static ZoneBlueprintStoreRpcEnvelope CreateEnvelope<TPayload>(string type, TPayload payload)
    {
        return ZoneBlueprintRpcTransport.CreateEnvelope<ZoneBlueprintStoreRpcEnvelope, TPayload>(type, payload);
    }

    internal static TPayload ReadPayload<TPayload>(ZoneBlueprintStoreRpcEnvelope envelope)
    {
        return ZoneBlueprintRpcTransport.ReadPayload<TPayload, ZoneBlueprintStoreRpcEnvelope>(envelope);
    }

    private static ZoneBlueprintStoreRpcEnvelope ExecuteRequest(
        ZoneBlueprintStoreRpcEnvelope envelope,
        Player? player,
        long sender)
    {
        return envelope.Type switch
        {
            ZoneBlueprintStoreRpcType.List => ZoneBlueprintStoreListAction.Execute(ReadPayload<ZoneBlueprintStoreListRequest>(envelope), player, sender),
            ZoneBlueprintStoreRpcType.Publish => Publish(ReadPayload<ZoneBlueprintStorePublishRequest>(envelope), player, sender),
            ZoneBlueprintStoreRpcType.Trade => ZoneBlueprintStoreTrade.Execute(ReadPayload<StoreTradeRequest>(envelope), player, sender),
            ZoneBlueprintStoreRpcType.Preview => ZoneBlueprintStorePreviewAction.ExecutePreview(ReadPayload<ZoneBlueprintStorePreviewRequest>(envelope)),
            ZoneBlueprintStoreRpcType.Delist => ZoneBlueprintStoreListingAction.ExecuteDelist(ReadPayload<ZoneBlueprintStoreDelistRequest>(envelope), player, sender),
            ZoneBlueprintStoreRpcType.EditPrice => ZoneBlueprintStoreListingAction.ExecuteEditPrice(ReadPayload<ZoneBlueprintStoreEditPriceRequest>(envelope), player, sender),
            ZoneBlueprintStoreRpcType.CreateOffer => ZoneBlueprintStoreOfferAction.ExecuteCreate(ReadPayload<ZoneBlueprintStoreCreateOfferRequest>(envelope), player, sender),
            ZoneBlueprintStoreRpcType.ListOffers => ZoneBlueprintStoreOfferAction.ExecuteList(ReadPayload<ZoneBlueprintStoreListOffersRequest>(envelope), player, sender),
            ZoneBlueprintStoreRpcType.DecideOffer => ZoneBlueprintStoreOfferAction.ExecuteDecision(ReadPayload<ZoneBlueprintStoreDecideOfferRequest>(envelope), player, sender),
            ZoneBlueprintStoreRpcType.DeleteOffer => ZoneBlueprintStoreOfferAction.ExecuteDelete(ReadPayload<ZoneBlueprintStoreDeleteOfferRequest>(envelope), player, sender),
            ZoneBlueprintStoreRpcType.GetNotifications => ZoneBlueprintStoreNotificationAction.ExecuteGet(player, sender),
            ZoneBlueprintStoreRpcType.RecentNotifications => ZoneBlueprintStoreNotificationAction.ExecuteRecent(ReadPayload<ZoneBlueprintStoreRecentNotificationsRequest>(envelope), player, sender),
            ZoneBlueprintStoreRpcType.ReadNotifications => ZoneBlueprintStoreNotificationAction.ExecuteRead(ReadPayload<ZoneBlueprintStoreReadNotificationsRequest>(envelope), player, sender),
            ZoneBlueprintStoreRpcType.SyncHidden => ZoneBlueprintStoreListAction.ExecuteHiddenState(ReadPayload<ZoneBlueprintStoreSyncHiddenRequest>(envelope), player, sender),
            _ => ZoneBlueprintStoreDtos.Fail(envelope.Type, $"Unknown blueprint store action '{envelope.Type}'.")
        };
    }

    private static ZoneBlueprintStoreRpcEnvelope Publish(ZoneBlueprintStorePublishRequest request, Player? player, long sender)
    {
        var result = ReadPayload<ZoneBlueprintStoreStatusResponse>(ZoneBlueprintStoreListingAction.ExecutePublish(request, player, sender));
        result.RequestId = request.RequestId;
        return CreateEnvelope(ZoneBlueprintStoreRpcType.Publish, result);
    }

    private static ZoneBlueprintStoreRpcEnvelope CreateError(string message)
    {
        return CreateEnvelope(ZoneBlueprintStoreRpcType.Error, new ZoneBlueprintStoreStatusResponse
        {
            Success = false,
            Message = message
        });
    }
}
