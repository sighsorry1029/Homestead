using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Homestead;


internal sealed class ZoneBlueprintStoreChest : MonoBehaviour
{
    internal const string ListingIdKey = "hs_store_listing";
    internal const string ModeKey = "hs_store_mode";
    internal const string ModePrice = "price";
    internal const string ModePurchase = "buy";
    internal const string ModePayout = "payout";
    internal const int MaxPriceItemTypes = 8;
    internal const string BuyerPlayerIdKey = "hs_store_buyer";
    internal const string SellerPlayerIdKey = "hs_store_seller";
    private const string BuyerNameKey = "hs_store_buyer_name";
    private const string SellerNameKey = "hs_store_seller_name";
    internal const string BlueprintNameKey = "hs_store_blueprint_name";
    internal const string BlueprintFileKey = "hs_store_blueprint_file";
    private const string IconPngKey = "hs_store_icon_png";
    private const string EntryCountKey = "hs_store_entry_count";
    private const string PricePayloadKey = "hs_store_price_payload";
    private const string PurchaseDepositPayloadKey = "hs_store_purchase_deposit_payload";
    internal const string OfferIdKey = "hs_store_offer";
    internal const string ConfirmedKey = "hs_store_confirmed";
    internal const string DraftOwnedByChestKey = "hs_store_draft_owned_by_chest";
    private const float CleanupCheckInterval = 30f;
    private const int PreviewRestoreBlueprintCacheLimit = 32;
    private const float PreviewRestoreRequestTimeoutSeconds = 10f;
    private static readonly Dictionary<string, ZoneBlueprintFile> PreviewRestoreBlueprintCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> PreviewRestoreBlueprintCacheOrder = [];
    private static readonly Dictionary<string, float> PendingPreviewRestoreFiles = new(StringComparer.OrdinalIgnoreCase);

    private ZNetView? _nview;
    private Container? _container;
    private int _lastInventorySignatureHash;
    private bool _hasInventorySignature;
    private string _cachedMode = "";
    private string _cachedListingId = "";
    private string _cachedBlueprintName = "";
    private readonly ZoneBlueprintGhostOwner _ownedPreview = new();
    private float _nextCleanupCheck;
    private bool _purchaseConfirmInProgress;

    internal static void ResetPreviewRestoreCacheForWorldSession()
    {
        PreviewRestoreBlueprintCache.Clear();
        PreviewRestoreBlueprintCacheOrder.Clear();
        PendingPreviewRestoreFiles.Clear();
    }

    private void Awake()
    {
        _nview = GetComponent<ZNetView>();
        _container = GetComponent<Container>();
        ZoneBlueprintChestLifecycle.RegisterTouchRpc(_nview, _container);
        InvokeRepeating(nameof(Tick), 0.5f, 0.5f);
        ZoneBlueprintChestZdoRegistry.Refresh(_nview != null && _nview.IsValid() ? _nview.GetZDO() : null);
        ZoneBlueprintStoreChestRegistry.Refresh(this);
    }

    public void SetPurchase(
        ZoneBlueprintStoreListing listing,
        IReadOnlyList<ZoneBlueprintStorePriceItem> priceItems,
        string offerId,
        long buyerPlayerId,
        string buyerName,
        string buyerPlatformId,
        Vector3 previewAnchor,
        Quaternion previewRotation)
    {
        if (_nview == null || !_nview.IsValid())
        {
            return;
        }

        ZDO zdo = _nview.GetZDO();
        zdo.Set(ModeKey, ModePurchase);
        zdo.Set(ListingIdKey, listing.ListingId);
        zdo.Set(BlueprintNameKey, listing.Name);
        zdo.Set(BlueprintFileKey, listing.BlueprintFile);
        zdo.Set(IconPngKey, listing.IconPngBase64);
        zdo.Set(EntryCountKey, listing.EntryCount);
        zdo.Set(BuyerPlayerIdKey, buyerPlayerId);
        zdo.Set(BuyerNameKey, buyerName);
        ZoneBlueprintChestLifecycle.SetOwnerPlatformId(zdo, buyerPlatformId);
        zdo.Set(PricePayloadKey, ZoneBlueprintStorePrices.SerializePriceItems(priceItems));
        zdo.Set(PurchaseDepositPayloadKey, "");
        zdo.Set(OfferIdKey, offerId ?? "");
        zdo.Set(ConfirmedKey, false);
        zdo.Set(DraftOwnedByChestKey, false);
        ZoneBlueprintStorePreviewPayload.Write(zdo, previewAnchor, previewRotation);
        _cachedMode = ModePurchase;
        _cachedListingId = listing.ListingId;
        _cachedBlueprintName = listing.Name;
        ZoneBlueprintChestLifecycle.Initialize(zdo);
        ZoneBlueprintStoreChestRegistry.Refresh(this);
        if (ZoneBlueprintStorePreviewPayload.CanCreateLocalPreview)
        {
            TryClaimLocalPreview();
        }
    }

    public void SetPriceDraft(string listingId, string blueprintName, string blueprintFile, string iconPngBase64, int entryCount, long sellerPlayerId, string sellerName, string sellerPlatformId, Vector3 previewAnchor, Quaternion previewRotation)
    {
        if (_nview == null || !_nview.IsValid())
        {
            return;
        }

        ZDO zdo = _nview.GetZDO();
        zdo.Set(ModeKey, ModePrice);
        zdo.Set(ListingIdKey, listingId);
        zdo.Set(BlueprintNameKey, blueprintName);
        zdo.Set(BlueprintFileKey, blueprintFile);
        zdo.Set(IconPngKey, iconPngBase64);
        zdo.Set(EntryCountKey, entryCount);
        zdo.Set(SellerPlayerIdKey, sellerPlayerId);
        zdo.Set(SellerNameKey, sellerName);
        ZoneBlueprintChestLifecycle.SetOwnerPlatformId(zdo, sellerPlatformId);
        zdo.Set(ConfirmedKey, false);
        zdo.Set(DraftOwnedByChestKey, true);
        ZoneBlueprintStorePreviewPayload.Write(zdo, previewAnchor, previewRotation);
        _cachedMode = ModePrice;
        _cachedListingId = listingId;
        _cachedBlueprintName = blueprintName;
        ZoneBlueprintChestLifecycle.Initialize(zdo);
        ZoneBlueprintStoreChestRegistry.Refresh(this);
        if (ZoneBlueprintStorePreviewPayload.CanCreateLocalPreview)
        {
            TryClaimLocalPreview();
        }
    }

    public void SetPayout(long sellerPlayerId, string sellerName, string sellerPlatformId)
    {
        if (_nview == null || !_nview.IsValid())
        {
            return;
        }

        ZDO zdo = _nview.GetZDO();
        zdo.Set(ModeKey, ModePayout);
        zdo.Set(SellerPlayerIdKey, sellerPlayerId);
        zdo.Set(SellerNameKey, sellerName);
        ZoneBlueprintChestLifecycle.SetOwnerPlatformId(zdo, sellerPlatformId);
        zdo.Set(ConfirmedKey, false);
        _cachedMode = ModePayout;
        _cachedListingId = "";
        _cachedBlueprintName = "";
        ZoneBlueprintChestLifecycle.Initialize(zdo);
        ZoneBlueprintStoreChestRegistry.Refresh(this);
    }

    public string GetHoverText()
    {
        if (_nview == null || !_nview.IsValid())
        {
            return HomesteadLocalization.Text("hs_store_chest_name");
        }

        if (IsPriceMode())
        {
            string name = _nview.GetZDO().GetString(BlueprintNameKey, HomesteadLocalization.Text("hs_store_default_blueprint"));
            string price = ZoneBlueprintStorePrices.FormatPrice(ReadPriceItems());
            string text = HomesteadLocalization.Format("hs_store_listing_hover", name, price);
            text += HomesteadLocalization.Format("hs_hover_action", "$KEY_Use", HomesteadLocalization.Text("hs_store_edit_price_action")) + "\n";
            text += HomesteadLocalization.Format("hs_hover_action", FormatShortcut(BlueprintConfig.ChestConfirmHotkey), HomesteadLocalization.Text("hs_store_list_on_store"));
            return Localization.instance.Localize(text);
        }

        if (IsPayoutMode())
        {
            string seller = _nview.GetZDO().GetString(SellerNameKey, HomesteadLocalization.Text("hs_common_unknown"));
            string text = HomesteadLocalization.Format("hs_store_payout_hover", seller);
            text += HomesteadLocalization.Format("hs_hover_action", "$KEY_Use", HomesteadLocalization.Text("hs_common_open"));
            return Localization.instance.Localize(text);
        }

        List<ZoneBlueprintStorePriceItem> priceItems = GetPriceItems();
        string purchaseText = HomesteadLocalization.Format("hs_store_purchase_hover", FormatDeposited(priceItems));
        purchaseText += HomesteadLocalization.Format("hs_hover_action", FormatShortcut(BlueprintConfig.ChestConfirmHotkey), HomesteadLocalization.Text("hs_store_confirm_purchase"));
        return Localization.instance.Localize(purchaseText);
    }

    public bool TryConfirm(Player player)
    {
        if (CraftFromCompat.IsBlocked(this) && !(CraftFromCompat.IsAvailable && BlueprintConfig.AzuCraftyBoxesPullOnConfirm)) return true;
        if (_nview == null || !_nview.IsValid())
        {
            return true;
        }

        ZDO zdo = _nview.GetZDO();
        ZoneBlueprintStoreActor actor = ZoneBlueprintStoreIdentity.Actor(player.GetPlayerID(), HomesteadPlayerIdentity.ResolveLocalPlatformId(player.GetPlayerID()));
        string listingId = zdo.GetString(ListingIdKey, "");
        if (string.IsNullOrWhiteSpace(listingId))
        {
            return true;
        }

        Touch();
        if (IsPriceMode())
        {
            long seller = zdo.GetLong(SellerPlayerIdKey, 0L);
            if (seller != 0L && !actor.MatchesPlayer(seller))
            {
                player.Message(MessageHud.MessageType.Center, HomesteadLocalization.Text("hs_store_other_seller"));
                return true;
            }

            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                HomesteadCommandResult result = ZoneBlueprintStore.ConfirmListingLocal(listingId, player.GetPlayerID(), this, ReadPriceItems());
                player.Message(result.Success ? MessageHud.MessageType.TopLeft : MessageHud.MessageType.Center, result.Message);
                if (result.Success)
                {
                    ZoneBlueprintStorePreviewTool.RemoveListingPreview(listingId);
                    ZoneBlueprintStoreVisuals.PlayCompletionVfx(player.transform.position);
                }

                return true;
            }

            ZoneBlueprintStore.RequestConfirmListing(listingId, ReadPriceItems());
            player.Message(MessageHud.MessageType.TopLeft, HomesteadLocalization.Text("hs_store_listing_request_sent"));
            return true;
        }

        long buyer = zdo.GetLong(BuyerPlayerIdKey, 0L);
        if (buyer != 0L && !actor.MatchesPlayer(buyer))
        {
            player.Message(MessageHud.MessageType.Center, HomesteadLocalization.Text("hs_store_other_buyer"));
            return true;
        }

        if (_purchaseConfirmInProgress || CraftFromCompat.IsBusy(this))
        {
            player.Message(MessageHud.MessageType.Center, HomesteadLocalization.Text("hs_blueprint_confirmation_in_progress"));
            return true;
        }

        if (BlueprintConfig.AzuCraftyBoxesPullOnConfirm && CraftFromCompat.IsAvailable)
        {
            _purchaseConfirmInProgress = true;
            HomesteadPlugin.Instance.StartCoroutine(ConfirmPurchaseAfterDeposit(player));
            return true;
        }
        if (BlueprintConfig.AzuCraftyBoxesPullOnConfirm && !CraftFromCompat.IsInstalled)
        {
            TryPullAvailableMaterials(player, "confirm", message: true);
        }

        return ConfirmPurchase(player);
    }

    private IEnumerator ConfirmPurchaseAfterDeposit(Player player)
    {
        ZDO? initial = _nview != null && _nview.IsValid() ? _nview.GetZDO() : null;
        string listing = initial?.GetString(ListingIdKey, "") ?? "";
        string offer = initial?.GetString(OfferIdKey, "") ?? "";
        string price = initial?.GetString(PricePayloadKey, "") ?? "";
        try
        {
            bool finished = false;
            string status = "unavailable";
            if (!BeginCraftFromPull(player, "confirm", message: true, (_, result) => { status = result; finished = true; }))
            {
                player.Message(MessageHud.MessageType.Center, HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete"));
                yield break;
            }
            while (!finished && this && player && CraftFromCompat.IsBusy(this)) yield return null;
            if (finished && this && player && _nview && _nview.IsValid() && CraftFromCompat.Succeeded(status) &&
                _nview.GetZDO().GetString(ListingIdKey, "") == listing && _nview.GetZDO().GetString(OfferIdKey, "") == offer &&
                _nview.GetZDO().GetString(PricePayloadKey, "") == price) ConfirmPurchase(player);
        }
        finally
        {
            CraftFromCompat.Cancel(this);
            _purchaseConfirmInProgress = false;
        }
    }

    private bool ConfirmPurchase(Player player)
    {
        if (!_nview || !_nview.IsValid() || !IsPurchaseMode()) return true;
        if (_container != null && _container.GetInventory().NrOfItems() != 0)
        {
            player.Message(MessageHud.MessageType.Center, HomesteadLocalization.Text("hs_blueprint_clear_chest_before_confirm"));
            return true;
        }
        ZDO zdo = _nview.GetZDO();
        string listingId = zdo.GetString(ListingIdKey, "");
        long buyer = zdo.GetLong(BuyerPlayerIdKey, 0L);
        if (string.IsNullOrWhiteSpace(listingId) || (buyer != 0L && buyer != player.GetPlayerID())) return true;

        if (ZNet.instance != null && ZNet.instance.IsServer())
        {
            HomesteadCommandResult result = ZoneBlueprintStore.ConfirmPurchaseLocal(listingId, player.GetPlayerID(), player.GetPlayerName(), this);
            if (!result.Success)
            {
                player.Message(MessageHud.MessageType.Center, result.Message);
            }

            return true;
        }

        if (!TryGetZdoId(out ZDOID chestId))
        {
            player.Message(MessageHud.MessageType.Center, HomesteadLocalization.Text("hs_store_purchase_chest_missing_nearby"));
            return true;
        }

        if (ZoneBlueprintPurchaseHandoff.Begin(this, player))
            player.Message(MessageHud.MessageType.TopLeft, HomesteadLocalization.Text("hs_store_purchase_request_sent"));
        else player.Message(MessageHud.MessageType.Center, HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete"));
        return true;
    }

    public bool TryReadListingDraft(out string name, out string sellerName, out string blueprintFile, out int entryCount, out string reason)
    {
        ZDO? zdo = _nview != null && _nview.IsValid() ? _nview.GetZDO() : null;
        return TryReadListingDraft(zdo, out name, out sellerName, out blueprintFile, out entryCount, out reason);
    }

    internal static bool TryReadListingDraft(ZDO? zdo, out string name, out string sellerName, out string blueprintFile, out int entryCount, out string reason)
    {
        name = "";
        sellerName = "";
        blueprintFile = "";
        entryCount = 0;
        reason = "";
        if (zdo == null ||
            !zdo.IsValid() ||
            !string.Equals(zdo.GetString(ModeKey, ""), ModePrice, StringComparison.Ordinal))
        {
            reason = HomesteadLocalization.Text("hs_store_listing_chest_not_ready");
            return false;
        }

        name = zdo.GetString(BlueprintNameKey, "");
        sellerName = zdo.GetString(SellerNameKey, HomesteadLocalization.Text("hs_common_unknown"));
        blueprintFile = zdo.GetString(BlueprintFileKey, "");
        entryCount = zdo.GetInt(EntryCountKey, 0);
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(blueprintFile))
        {
            reason = HomesteadLocalization.Text("hs_store_listing_draft_missing_data");
            return false;
        }

        return true;
    }

    public bool TryTakePriceItems(IEnumerable<ZoneBlueprintStorePriceItem> priceItems, out string deposited)
    {
        if (!CanTakePriceItems(priceItems, out deposited))
        {
            return false;
        }

        try
        {
            SetDepositedPriceItems([]);
        }
        catch (Exception ex)
        {
            if (GetDepositedPriceItems().Count > 0)
            {
                HomesteadPlugin.HomesteadLogger.LogError(
                    $"Failed to clear blueprint store purchase escrow: {ex}");
                return false;
            }

            HomesteadPlugin.HomesteadLogger.LogWarning(
                $"Blueprint store purchase escrow was cleared despite a write exception: {ex.Message}");
        }

        try
        {
            _container?.Save();
            Touch();
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning(
                $"Blueprint store purchase payment was committed, but chest bookkeeping failed: {ex.Message}");
        }

        return true;
    }

    public string GetOfferId()
    {
        return _nview?.GetZDO()?.GetString(OfferIdKey, "") ?? "";
    }

    internal bool TryGetZdo(out ZDO? zdo)
    {
        zdo = _nview != null && _nview.IsValid() ? _nview.GetZDO() : null;
        return zdo != null && zdo.IsValid();
    }

    private bool TryGetZdoId(out ZDOID id)
    {
        if (TryGetZdo(out ZDO? zdo))
        {
            id = zdo!.m_uid;
            return true;
        }

        id = ZDOID.None;
        return false;
    }

    public bool CanTakePriceItems(IEnumerable<ZoneBlueprintStorePriceItem> priceItems, out string deposited)
    {
        deposited = "";
        ZDO? state = _nview?.GetZDO();
        if (state == null || !state.IsOwner() || CraftFromCompat.IsBlocked(this) ||
            ZoneBlueprintPurchaseHandoff.IsFrozen(state) && !ZoneBlueprintPurchaseHandoff.IsApplying(state)) return false;
        return CreatePurchaseReadSession(_nview?.GetZDO(), ZoneMaterialEscrow.ToRequirements(priceItems)).HasAllRequired(out deposited);
    }

    internal static bool CanTakePurchasePriceItems(ZDO? zdo, IEnumerable<ZoneBlueprintStorePriceItem> priceItems, out string deposited)
    {
        deposited = "";
        if (zdo == null || !zdo.IsOwner() || ZoneBlueprintPurchaseHandoff.IsFrozen(zdo) && !ZoneBlueprintPurchaseHandoff.IsApplying(zdo)) return false;
        return CreatePurchaseReadSession(zdo, ZoneMaterialEscrow.ToRequirements(priceItems)).HasAllRequired(out deposited);
    }

    internal static bool TryTakePurchasePriceItems(ZDO? zdo, IEnumerable<ZoneBlueprintStorePriceItem> priceItems, out string deposited)
    {
        if (!CanTakePurchasePriceItems(zdo, priceItems, out deposited))
        {
            return false;
        }

        try
        {
            SetDepositedPriceItems(zdo, []);
        }
        catch (Exception ex)
        {
            if (GetDepositedPriceItems(zdo).Count > 0)
            {
                HomesteadPlugin.HomesteadLogger.LogError(
                    $"Failed to clear unloaded blueprint store purchase escrow: {ex}");
                return false;
            }

            HomesteadPlugin.HomesteadLogger.LogWarning(
                $"Unloaded blueprint store purchase escrow was cleared despite a write exception: {ex.Message}");
        }

        try
        {
            ZoneBlueprintChestZdoRegistry.Refresh(zdo);
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning(
                $"Blueprint store purchase payment was committed, but its registry refresh failed: {ex.Message}");
        }

        return true;
    }

    internal static bool HasExpectedPurchasePrice(ZDO? zdo, IEnumerable<ZoneBlueprintStorePriceItem> priceItems)
    {
        if (zdo == null || !zdo.IsValid())
        {
            return false;
        }

        string storedPrice = zdo.GetString(PricePayloadKey, "");
        return !string.IsNullOrWhiteSpace(storedPrice) &&
               string.Equals(
                   storedPrice,
                   ZoneBlueprintStorePrices.SerializePriceItems(priceItems),
                   StringComparison.Ordinal);
    }

    public bool TryAcceptPurchaseMaterialFromInventory(Inventory sourceInventory, ItemDrop.ItemData item, int requestedAmount, bool message)
    {
        if (_nview == null || !_nview.IsValid() || !_nview.IsOwner() || CraftFromCompat.IsBusy(this) || CraftFromCompat.IsBlocked(this)) return false;
        if (!IsPurchaseMode() || _container?.m_inventory == null || sourceInventory == null || item == null || requestedAmount <= 0)
        {
            return false;
        }

        int accepted = CreatePurchaseEscrow().AcceptNeededOnly(sourceInventory, item, requestedAmount);
        if (accepted > 0)
        {
            _container.Save();
            Touch();
            if (message && Player.m_localPlayer != null && accepted < requestedAmount)
            {
                Player.m_localPlayer.Message(MessageHud.MessageType.Center, HomesteadLocalization.Format("hs_store_accepted_excess_inventory", accepted));
            }

            return true;
        }

        if (message && Player.m_localPlayer != null)
        {
            Player.m_localPlayer.Message(MessageHud.MessageType.Center, HomesteadLocalization.Text("hs_store_material_not_needed_purchase"));
        }

        return false;
    }

    public bool TryAcceptAllPurchaseMaterialsFromPlayer(Player player)
    {
        if (_nview == null || !_nview.IsValid() || !_nview.IsOwner() || CraftFromCompat.IsBusy(this) || CraftFromCompat.IsBlocked(this)) return false;
        if (player == null || _nview == null || !_nview.IsValid() || !_nview.IsOwner() || !IsPurchaseMode() || _container?.m_inventory == null)
        {
            return false;
        }

        int accepted = AcceptAllPurchaseMaterialsFromInventory(
            player.GetInventory(),
            item => item.m_shared.m_questItem || player.IsItemEquiped(item));
        if (accepted > 0)
        {
            _container.Save();
            Touch();
            player.Message(MessageHud.MessageType.Center, HomesteadLocalization.Format("hs_store_accepted_purchase_materials", accepted));
            return true;
        }

        player.Message(MessageHud.MessageType.Center, HomesteadLocalization.Text("hs_store_no_matching_purchase_materials"));
        return false;
    }

    public int TryPullAvailableMaterials(Player player, string trigger, bool message)
    {
        if (CraftFromCompat.IsInstalled)
        {
            BeginCraftFromPull(player, trigger, message, (_, _) => { });
            return 0;
        }
        if (player == null || !IsPurchaseMode() || _container?.m_inventory == null)
        {
            return 0;
        }

        int playerAccepted = AcceptAllPurchaseMaterialsFromInventory(
            player.GetInventory(),
            item => item.m_shared.m_questItem || player.IsItemEquiped(item));
        int containerAccepted = 0;
        if ((trigger == "confirm" && BlueprintConfig.AzuCraftyBoxesPullOnConfirm) ||
            (trigger == "open" && BlueprintConfig.AzuCraftyBoxesPullOnOpen))
        {
            containerAccepted = PullNearbyPurchaseMaterials();
        }

        int total = playerAccepted + containerAccepted;
        if (total > 0)
        {
            _container.Save();
            Touch();
            if (message)
            {
                player.Message(MessageHud.MessageType.TopLeft, HomesteadLocalization.Format("hs_store_pulled_purchase_materials", total, playerAccepted, containerAccepted));
            }
        }

        return total;
    }

    internal bool BeginCraftFromPull(Player player, string trigger, bool message, Action<int, string> completed)
    {
        if (!player || !_nview || !_nview.IsValid() || !_container || !IsPurchaseMode()) return false;
        ZDO zdo = _nview.GetZDO();
        string listing = zdo.GetString(ListingIdKey, "");
        string offer = zdo.GetString(OfferIdKey, "");
        string price = zdo.GetString(PricePayloadKey, "");
        return CraftFromCompat.Begin(this, player,
            () => CreatePurchaseEscrow().GetMissingAfterInventory(_container.GetInventory(), CraftFromCompat.IsPlainItem),
            () => IsPurchaseMode() && _nview.GetZDO().GetString(ListingIdKey, "") == listing &&
                _nview.GetZDO().GetString(OfferIdKey, "") == offer && _nview.GetZDO().GetString(PricePayloadKey, "") == price &&
                (trigger == "confirm" ? _purchaseConfirmInProgress : !_purchaseConfirmInProgress),
            amounts =>
            {
                ZoneMaterialEscrow.Session session = CreatePurchaseEscrow();
                session.AcceptAllNeeded(_container.GetInventory(), item => !CraftFromCompat.IsPlainItem(item), exactPrefabs: true);
                return session.AcceptPulledByPrefab(amounts);
            },
            () => { _hasInventorySignature = false; },
            (amount, status) =>
            {
                if (CraftFromCompat.Succeeded(status))
                {
                    _hasInventorySignature = false;
                    Touch();
                    if (amount > 0 && message) player.Message(MessageHud.MessageType.TopLeft,
                        HomesteadLocalization.Format("hs_store_accepted_purchase_materials", amount));
                }
                else if (message) player.Message(MessageHud.MessageType.Center, HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete"));
                completed(amount, status);
            });
    }

    private int AcceptAllPurchaseMaterialsFromInventory(Inventory sourceInventory, Func<ItemDrop.ItemData, bool>? skip = null)
    {
        if (sourceInventory == null)
        {
            return 0;
        }

        return CreatePurchaseEscrow().AcceptAllNeeded(sourceInventory, skip);
    }

    private int PullNearbyPurchaseMaterials()
    {
        ZoneMaterialEscrow.Session session = CreatePurchaseEscrow();
        return AzuCraftyBoxesCompat.PullMissingMaterials(
            this,
            session.GetMissingRequirements(),
            (requirement, amount) => session.AcceptPulled(requirement, amount));
    }

    public List<ZoneBlueprintStorePriceItem> ReadPriceItems()
    {
        if (IsPriceMode())
        {
            List<ZoneBlueprintStorePriceItem> configured = GetPriceItems();
            if (configured.Count > 0)
            {
                return configured;
            }
        }

        return ZoneMaterialEscrow.ReadPriceItems(_container?.m_inventory);
    }

    public void SetPriceItems(IReadOnlyList<ZoneBlueprintStorePriceItem> priceItems)
    {
        if (_nview == null || !_nview.IsValid() || !IsPriceMode())
        {
            return;
        }

        ZDO zdo = _nview.GetZDO();
        zdo.Set(PricePayloadKey, ZoneBlueprintStorePrices.SerializePriceItems(priceItems));
        Touch();
    }

    public string GetIconPngBase64()
    {
        return _nview?.GetZDO()?.GetString(IconPngKey, "") ?? "";
    }

    internal static string GetIconPngBase64(ZDO? zdo)
    {
        return zdo?.GetString(IconPngKey, "") ?? "";
    }

    public string GetBlueprintNameForUi()
    {
        return _nview?.GetZDO()?.GetString(BlueprintNameKey, "Blueprint") ?? "Blueprint";
    }

    public void MarkConfirmed()
    {
        ZDO? zdo = _nview?.GetZDO();
        MarkConfirmed(zdo);
        ZoneBlueprintStoreChestRegistry.Refresh(this);
    }

    internal static void MarkConfirmed(ZDO? zdo)
    {
        zdo?.Set(ConfirmedKey, true);
        ZoneBlueprintChestZdoRegistry.Refresh(zdo);
    }

    public void ReleaseDraftFileOwnership()
    {
        ZDO? zdo = _nview?.GetZDO();
        zdo?.Set(DraftOwnedByChestKey, false);
        ZoneBlueprintChestZdoRegistry.Refresh(zdo);
    }

    public void CleanupOwnedDraftFile(string source)
    {
        if (ZNet.instance == null || !ZNet.instance.IsServer() || _nview == null)
        {
            return;
        }

        ZDO? zdo = _nview.GetZDO();
        if (zdo == null ||
            !string.Equals(zdo.GetString(ModeKey, ""), ModePrice, StringComparison.Ordinal) ||
            zdo.GetBool(ConfirmedKey, false) ||
            !zdo.GetBool(DraftOwnedByChestKey, false))
        {
            return;
        }

        string blueprintFile = zdo.GetString(BlueprintFileKey, "");
        if (IsReferencedByActiveListing(blueprintFile))
        {
            zdo.Set(DraftOwnedByChestKey, false);
            ZoneBlueprintChestZdoRegistry.Refresh(zdo);
            return;
        }

        ZoneBlueprintStoreDraftRepository.DeleteFile(blueprintFile);
        zdo.Set(DraftOwnedByChestKey, false);
        ZoneBlueprintChestZdoRegistry.Refresh(zdo);
        HomesteadPlugin.HomesteadLogger.LogInfo($"Blueprint store draft cleanup ({source}): {Path.GetFileName(blueprintFile)}");
    }

    private static bool IsReferencedByActiveListing(string blueprintFile)
    {
        string fileName = Path.GetFileName(blueprintFile);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        try
        {
            return ZoneBlueprintStoreDraftRepository.LoadActiveCatalog().Listings.Any(listing =>
                listing.Active &&
                string.Equals(
                    Path.GetFileName(listing.BlueprintFile),
                    fileName,
                    StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning(
                $"Refusing to delete blueprint store draft '{fileName}' because active listing references could not be checked: {ex.Message}");
            return true;
        }
    }

    public void PlayCompletionVfx()
    {
        ZoneBlueprintStoreVisuals.PlayCompletionVfx(transform.position);
    }

    public void DropAllContents()
    {
        if (ZoneBlueprintPurchaseHandoff.IsFrozen(this) || CraftFromCompat.IsBlocked(this)) return;
        if (IsPurchaseMode())
        {
            List<ZoneBlueprintStorePriceItem> deposited = GetDepositedPriceItems();
            if (deposited.Count > 0)
            {
                ZoneMaterialEscrow.DropPriceItems(deposited, transform.position);
                SetDepositedPriceItems([]);
            }
        }

        ZoneMaterialEscrow.DropAllContents(_container?.m_inventory, transform.position);
        _container?.Save();
    }

    internal void RefundPurchaseDepositsBeforeDestroy(string source)
    {
        if (CraftFromCompat.IsBlocked(this) || ZoneBlueprintPurchaseHandoff.IsFrozen(this)) return;
        if (!IsPurchaseMode() ||
            _nview == null ||
            !_nview.IsValid() ||
            !_nview.IsOwner())
        {
            return;
        }

        List<ZoneBlueprintStorePriceItem> deposited = GetDepositedPriceItems();
        if (deposited.Count == 0)
        {
            return;
        }

        // Clear the replicated escrow before spawning drops so duplicate destroy
        // callbacks cannot refund the same deposit twice.
        try
        {
            SetDepositedPriceItems([]);
        }
        catch (Exception ex)
        {
            if (GetDepositedPriceItems().Count > 0)
            {
                HomesteadPlugin.HomesteadLogger.LogError(
                    $"Failed to clear blueprint store purchase escrow before chest destruction ({source}): {ex}");
                return;
            }

            HomesteadPlugin.HomesteadLogger.LogWarning(
                $"Blueprint store purchase escrow was cleared despite a write exception before chest destruction ({source}): {ex.Message}");
        }

        try
        {
            ZoneBlueprintChestZdoRegistry.Refresh(_nview.GetZDO());
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning(
                $"Failed to refresh blueprint chest registry after clearing purchase escrow ({source}): {ex.Message}");
        }

        try
        {
            ZoneMaterialEscrow.DropPriceItems(deposited, transform.position);
            HomesteadPlugin.HomesteadLogger.LogInfo(
                $"Refunded blueprint store purchase escrow before chest destruction ({source}).");
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogError(
                $"Failed to refund blueprint store purchase escrow before chest destruction ({source}): {ex}");
        }
    }

    public bool PreparePayoutInventory(IReadOnlyList<ZoneBlueprintStorePriceItem> stacks)
    {
        if (_container == null)
        {
            return false;
        }

        _container.m_name = HomesteadLocalization.Token("hs_store_payout_chest_name");
        _container.m_width = 8;
        _container.m_height = 4;
        _container.m_privacy = Container.PrivacySetting.Private;
        _container.m_inventory = new Inventory(_container.m_name, _container.m_bkg, _container.m_width, _container.m_height);
        _container.m_inventory.m_onChanged += _container.OnContainerChanged;

        bool filled = ZoneMaterialEscrow.TryFillInventory(_container.m_inventory, stacks);
        if (filled)
        {
            _container.Save();
            Touch();
        }

        return filled;
    }

    public void DestroyChest()
    {
        if (ZoneBlueprintPurchaseHandoff.IsFrozen(this) && !ZoneBlueprintPurchaseHandoff.IsApplying(_nview?.GetZDO())) return;
        ReleaseAzuCraftyBoxesContainer("StoreChest.DestroyChest");
        if (_nview != null && _nview.IsValid())
        {
            _nview.Destroy();
            return;
        }

        Destroy(gameObject);
    }

    internal void ReleaseAzuCraftyBoxesContainer(string source)
    {
        AzuCraftyBoxesCompat.RemoveContainer(_container != null && _container ? _container : GetComponent<Container>(), source);
    }

    private void Tick()
    {
        if (CraftFromCompat.IsBusy(this) || CraftFromCompat.IsBlocked(this)) return;
        if (_nview == null || !_nview.IsValid())
        {
            return;
        }

        RefreshCachedIdentity();
        if (ZoneBlueprintStorePreviewPayload.CanCreateLocalPreview)
        {
            TryClaimLocalPreview();
        }
        if (!_nview.IsOwner())
        {
            return;
        }

        if (IsPurchaseMode())
        {
            AbsorbPurchaseInventoryMaterials();
        }

        TouchWhenInventoryChanged();
        if (CheckPayoutEmptied())
        {
            return;
        }

        CheckAutoCleanup();
    }

    public void Touch()
    {
        ZoneBlueprintChestLifecycle.Touch(_nview);
    }

    public bool IsPurchaseChest()
    {
        return IsPurchaseMode();
    }

    public bool IsPriceChest()
    {
        return IsPriceMode();
    }

    public bool IsPriceChestPrefab()
    {
        ZDO? zdo = _nview != null && _nview.IsValid() ? _nview.GetZDO() : null;
        if (zdo != null && zdo.GetPrefab() == ZoneBlueprintStoreChestPrefab.PricePrefabHash)
        {
            return true;
        }

        return gameObject != null &&
               gameObject.name.StartsWith(ZoneBlueprintStoreChestPrefab.PricePrefabName, StringComparison.OrdinalIgnoreCase);
    }

    public bool IsPayoutChest()
    {
        return IsPayoutMode();
    }

    public void DrawRequirementOverlay(InventoryGrid grid)
    {
        if (grid == null || !IsPurchaseMode())
        {
            return;
        }

        ZoneMaterialEscrow.DrawRequirementOverlay(grid, GetMissingPurchaseRequirementList(), "hs_store_requirement_tooltip");
    }

    public List<ZoneBlueprintRequirement> GetMissingPurchaseRequirementList()
    {
        return IsPurchaseMode()
            ? CreatePurchaseReadSession(_nview?.GetZDO(), GetPriceRequirements()).GetMissingRequirements()
            : [];
    }

    private void TouchWhenInventoryChanged()
    {
        int signature = ZoneMaterialEscrow.GetInventorySignatureHash(_container?.m_inventory);
        if (!_hasInventorySignature)
        {
            _lastInventorySignatureHash = signature;
            _hasInventorySignature = true;
            return;
        }

        if (signature == _lastInventorySignatureHash)
        {
            return;
        }

        _lastInventorySignatureHash = signature;
        Touch();
    }

    private void CheckAutoCleanup()
    {
        if (Time.time < _nextCleanupCheck)
        {
            return;
        }

        _nextCleanupCheck = Time.time + CleanupCheckInterval;
        ZDO? zdo = _nview?.GetZDO();
        if (zdo == null)
        {
            return;
        }

        if (!IsPriceMode() && !IsPurchaseMode() && !IsPayoutMode())
        {
            return;
        }

        if (!ZoneBlueprintChestLifecycle.IsExpired(zdo, BlueprintConfig.ChestTimeoutMinutes) ||
            HasRetainedMaterials())
        {
            return;
        }

        if (IsPriceMode())
        {
            CleanupOwnedDraftFile("timeout");
        }

        MarkConfirmed();
        DestroyChest();
    }

    private bool CheckPayoutEmptied()
    {
        if (!IsPayoutMode())
        {
            return false;
        }

        ZDO? zdo = _nview?.GetZDO();
        if (zdo != null && zdo.GetBool(ConfirmedKey, false))
        {
            return false;
        }

        if ((_container?.m_inventory?.NrOfItems() ?? 0) > 0)
        {
            return false;
        }

        PlayPayoutEmptiedVfx();
        MarkConfirmed();
        DestroyChest();
        return true;
    }

    private void PlayPayoutEmptiedVfx()
    {
        Vector3 position = transform.position;
        Quaternion rotation = transform.rotation;
        if (ZNet.instance != null && ZNet.instance.IsServer())
        {
            if (Player.m_localPlayer != null)
            {
                ZoneBlueprintStoreVisuals.PlayCompletionVfx(position);
            }

            ZoneBlueprintChestVfx.BroadcastPayoutComplete(position, rotation);
            return;
        }

        ZoneBlueprintStoreVisuals.PlayCompletionVfx(position);
    }

    private bool HasRetainedMaterials()
    {
        if ((_container?.m_inventory?.NrOfItems() ?? 0) > 0)
        {
            return true;
        }

        if (IsPurchaseMode())
        {
            return GetDepositedPriceItems().Any(item => item.Amount > 0);
        }

        return false;
    }

    private void RefreshCachedIdentity()
    {
        ZDO? zdo = _nview != null && _nview.IsValid() ? _nview.GetZDO() : null;
        if (zdo == null)
        {
            return;
        }

        string mode = zdo.GetString(ModeKey, _cachedMode);
        string listingId = zdo.GetString(ListingIdKey, _cachedListingId);
        string blueprintName = zdo.GetString(BlueprintNameKey, _cachedBlueprintName);
        bool changed =
            !string.Equals(mode, _cachedMode, StringComparison.Ordinal) ||
            !string.Equals(listingId, _cachedListingId, StringComparison.Ordinal) ||
            !string.Equals(blueprintName, _cachedBlueprintName, StringComparison.Ordinal);

        _cachedMode = mode;
        _cachedListingId = listingId;
        _cachedBlueprintName = blueprintName;
        if (!changed)
        {
            return;
        }

        ZoneBlueprintChestZdoRegistry.Refresh(zdo);
        ZoneBlueprintStoreChestRegistry.Refresh(this);
    }

    internal bool TryGetStoreLookup(out string mode, out string listingId, out ZoneBlueprintStoreActor actor)
    {
        mode = "";
        listingId = "";
        actor = default;
        ZDO? zdo = _nview != null && _nview.IsValid() ? _nview.GetZDO() : null;
        if (zdo == null || zdo.GetBool(ConfirmedKey, false))
        {
            return false;
        }

        mode = zdo.GetString(ModeKey, "");
        listingId = zdo.GetString(ListingIdKey, "");

        if (string.Equals(mode, ModePayout, StringComparison.Ordinal))
        {
            actor = ZoneBlueprintStoreIdentity.Actor(zdo.GetLong(SellerPlayerIdKey, 0L), ZoneBlueprintChestLifecycle.GetOwnerPlatformId(zdo));
            return actor.IsValid;
        }

        if (string.Equals(mode, ModePurchase, StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(listingId))
            {
                return false;
            }

            actor = ZoneBlueprintStoreIdentity.Actor(zdo.GetLong(BuyerPlayerIdKey, 0L), ZoneBlueprintChestLifecycle.GetOwnerPlatformId(zdo));
            return actor.IsValid;
        }

        if (string.Equals(mode, ModePrice, StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(listingId))
            {
                return false;
            }

            actor = ZoneBlueprintStoreIdentity.Actor(zdo.GetLong(SellerPlayerIdKey, 0L), ZoneBlueprintChestLifecycle.GetOwnerPlatformId(zdo));
            return actor.IsValid;
        }

        return false;
    }

    private void TryClaimLocalPreview()
    {
        if (!ZoneBlueprintStorePreviewPayload.CanCreateLocalPreview)
        {
            return;
        }

        if (_ownedPreview.HasRoot)
        {
            return;
        }

        if (!string.Equals(_cachedMode, ModePurchase, StringComparison.Ordinal) &&
            !string.Equals(_cachedMode, ModePrice, StringComparison.Ordinal))
        {
            return;
        }

        if (!ZoneBlueprintStorePreviewTool.TryTransferPreviewToChest(
                _cachedMode,
                _cachedListingId,
                _cachedBlueprintName,
                out GameObject? root,
                out Material? material))
        {
            TryRestoreLocalPreview();
            return;
        }

        if (root == null)
        {
            TryRestoreLocalPreview();
            return;
        }

        _ownedPreview.Adopt(root, material);
        return;
    }

    private void TryRestoreLocalPreview()
    {
        if (_ownedPreview.HasRoot)
        {
            return;
        }

        ZDO? zdo = _nview != null && _nview.IsValid() ? _nview.GetZDO() : null;
        if (zdo == null ||
            !ZoneBlueprintStorePreviewPayload.TryRead(zdo, zdo.GetString(BlueprintFileKey, ""), out ZoneBlueprintStorePreviewDescriptor descriptor))
        {
            return;
        }

        if (ZoneBlueprintStoreDraftRepository.TryLoadBlueprintFile(descriptor.BlueprintFile, out ZoneBlueprintFile blueprint, out _))
        {
            ZoneBlueprintFile previewBlueprint = ZoneBlueprintStorePreviewPayload.CreatePreviewBlueprint(blueprint);
            CachePreviewRestoreBlueprint(descriptor.BlueprintFile, previewBlueprint);
            CreateOwnedPreview(previewBlueprint, descriptor.Anchor, descriptor.Rotation);
            return;
        }

        if (TryGetCachedPreviewRestoreBlueprint(descriptor.BlueprintFile, out ZoneBlueprintFile cachedBlueprint))
        {
            CreateOwnedPreview(cachedBlueprint, descriptor.Anchor, descriptor.Rotation);
            return;
        }

        if (IsPreviewRestorePending(descriptor.BlueprintFile))
        {
            return;
        }

        MarkPreviewRestorePending(descriptor.BlueprintFile);
        ZoneBlueprintStore.RequestPreviewRestore(_cachedMode, _cachedListingId, _cachedBlueprintName, descriptor.BlueprintFile);
    }

    private void CreateOwnedPreview(ZoneBlueprintFile blueprint, Vector3 anchor, Quaternion rotation)
    {
        // Match plan chest behavior: the ghost is owned by this component, but it
        // is not a child of the destructible chest object. That keeps chest break
        // effects from tinting or animating the preview during cleanup.
        _ownedPreview.CreateBlueprint(blueprint, $"HomesteadStoreChestPreview_{_cachedBlueprintName}", anchor, rotation);
        Color color = string.Equals(_cachedMode, ModePurchase, StringComparison.Ordinal)
            ? BlueprintConfig.StorePurchasePreviewColor
            : BlueprintConfig.StoreListingPreviewColor;
        _ownedPreview.ApplyMaterial(color);
    }

    internal static void HandlePreviewRestoreResponse(ZoneBlueprintStorePreviewRestoreResponse response)
    {
        if (response.Success)
        {
            ClearPreviewRestorePending(response.BlueprintFile);
        }
        else
        {
            MarkPreviewRestorePending(response.BlueprintFile);
        }

        foreach (ZoneBlueprintStoreChest chest in Object.FindObjectsByType<ZoneBlueprintStoreChest>(FindObjectsSortMode.None))
        {
            chest.TryApplyPreviewRestoreResponse(response);
        }
    }

    private void TryApplyPreviewRestoreResponse(ZoneBlueprintStorePreviewRestoreResponse response)
    {
        if (_ownedPreview.HasRoot)
        {
            return;
        }

        RefreshCachedIdentity();
        if (!string.Equals(_cachedMode, response.Mode, StringComparison.Ordinal))
        {
            return;
        }

        ZDO? zdo = _nview != null && _nview.IsValid() ? _nview.GetZDO() : null;
        if (zdo == null ||
            !ZoneBlueprintStorePreviewPayload.TryRead(zdo, zdo.GetString(BlueprintFileKey, ""), out ZoneBlueprintStorePreviewDescriptor descriptor))
        {
            return;
        }

        bool sameListing = !string.IsNullOrWhiteSpace(response.ListingId) &&
                           string.Equals(_cachedListingId, response.ListingId, StringComparison.Ordinal);
        bool sameFile = !string.IsNullOrWhiteSpace(response.BlueprintFile) &&
                        string.Equals(Path.GetFileName(descriptor.BlueprintFile), Path.GetFileName(response.BlueprintFile), StringComparison.OrdinalIgnoreCase);
        if (!sameListing && !sameFile)
        {
            return;
        }

        if (!response.Success)
        {
            return;
        }

        try
        {
            if (ZoneBlueprintNetworkPayload.TryDeserializeBlueprintPayload(response.BlueprintPayload, response.BlueprintEncoding, out ZoneBlueprintFile blueprint, out string reason))
            {
                CachePreviewRestoreBlueprint(response.BlueprintFile, blueprint);
                CreateOwnedPreview(blueprint, descriptor.Anchor, descriptor.Rotation);
            }
            else
            {
                MarkPreviewRestorePending(response.BlueprintFile);
                HomesteadPlugin.HomesteadLogger.LogWarning($"Failed to restore blueprint store chest preview: {reason}");
            }
        }
        catch (Exception ex)
        {
            MarkPreviewRestorePending(response.BlueprintFile);
            HomesteadPlugin.HomesteadLogger.LogWarning($"Failed to restore blueprint store chest preview: {ex.Message}");
        }
    }

    private static bool TryGetCachedPreviewRestoreBlueprint(string blueprintFile, out ZoneBlueprintFile blueprint)
    {
        return PreviewRestoreBlueprintCache.TryGetValue(CreatePreviewRestoreCacheKey(blueprintFile), out blueprint!);
    }

    private static void CachePreviewRestoreBlueprint(string blueprintFile, ZoneBlueprintFile blueprint)
    {
        string cacheKey = CreatePreviewRestoreCacheKey(blueprintFile);
        if (string.IsNullOrWhiteSpace(cacheKey) || PreviewRestoreBlueprintCache.ContainsKey(cacheKey))
        {
            return;
        }

        PreviewRestoreBlueprintCache[cacheKey] = blueprint;
        PreviewRestoreBlueprintCacheOrder.Enqueue(cacheKey);
        while (PreviewRestoreBlueprintCache.Count > PreviewRestoreBlueprintCacheLimit &&
               PreviewRestoreBlueprintCacheOrder.Count > 0)
        {
            string oldestKey = PreviewRestoreBlueprintCacheOrder.Dequeue();
            PreviewRestoreBlueprintCache.Remove(oldestKey);
        }
    }

    private static bool IsPreviewRestorePending(string blueprintFile)
    {
        string cacheKey = CreatePreviewRestoreCacheKey(blueprintFile);
        if (string.IsNullOrWhiteSpace(cacheKey) ||
            !PendingPreviewRestoreFiles.TryGetValue(cacheKey, out float expiresAt))
        {
            return false;
        }

        if (Time.realtimeSinceStartup < expiresAt)
        {
            return true;
        }

        PendingPreviewRestoreFiles.Remove(cacheKey);
        return false;
    }

    private static void MarkPreviewRestorePending(string blueprintFile)
    {
        string cacheKey = CreatePreviewRestoreCacheKey(blueprintFile);
        if (!string.IsNullOrWhiteSpace(cacheKey))
        {
            PendingPreviewRestoreFiles[cacheKey] = Time.realtimeSinceStartup + PreviewRestoreRequestTimeoutSeconds;
        }
    }

    private static void ClearPreviewRestorePending(string blueprintFile)
    {
        string cacheKey = CreatePreviewRestoreCacheKey(blueprintFile);
        if (!string.IsNullOrWhiteSpace(cacheKey))
        {
            PendingPreviewRestoreFiles.Remove(cacheKey);
        }
    }

    private static string CreatePreviewRestoreCacheKey(string blueprintFile)
    {
        return Path.GetFileName(blueprintFile ?? "");
    }

    private bool IsPriceMode()
    {
        return string.Equals(_nview?.GetZDO()?.GetString(ModeKey, ""), ModePrice, StringComparison.Ordinal);
    }

    private bool IsPurchaseMode()
    {
        return string.Equals(_nview?.GetZDO()?.GetString(ModeKey, ""), ModePurchase, StringComparison.Ordinal);
    }

    private bool IsPayoutMode()
    {
        return string.Equals(_nview?.GetZDO()?.GetString(ModeKey, ""), ModePayout, StringComparison.Ordinal);
    }

    private List<ZoneBlueprintStorePriceItem> GetPriceItems()
    {
        return ZoneBlueprintStorePrices.DeserializePriceItems(_nview?.GetZDO()?.GetString(PricePayloadKey, "") ?? "");
    }

    private List<ZoneBlueprintRequirement> GetPriceRequirements()
    {
        return ZoneMaterialEscrow.ToRequirements(GetPriceItems());
    }

    private int GetPurchaseDeposited(string itemName)
    {
        return GetDepositedPriceItems()
            .Where(item => string.Equals(item.ItemName, itemName, StringComparison.Ordinal))
            .Sum(item => item.Amount);
    }

    private void AbsorbPurchaseInventoryMaterials()
    {
        if (_container?.m_inventory == null || CraftFromCompat.IsBusy(this) || CraftFromCompat.IsBlocked(this))
        {
            return;
        }

        if (_container.m_inventory.NrOfItems() == 0)
        {
            return;
        }

        ZoneMaterialEscrow.AbsorbResult result = CreatePurchaseEscrow()
            .AbsorbUnexpectedInventoryItems(_container.m_inventory, transform.position, preferInventory: false,
                skip: CraftFromCompat.IsAvailable ? item => !CraftFromCompat.IsPlainItem(item) : null,
                exactPrefabs: CraftFromCompat.IsAvailable);

        if (result.Changed)
        {
            _container.Save();
            Touch();
        }
    }

    private string FormatDeposited(IEnumerable<ZoneBlueprintStorePriceItem> priceItems)
    {
        return FormatDeposited(ZoneMaterialEscrow.ToRequirements(priceItems));
    }

    private string FormatDeposited(IEnumerable<ZoneBlueprintRequirement> requirements)
    {
        return CreatePurchaseReadSession(_nview?.GetZDO(), requirements).FormatDeposited();
    }

    private List<ZoneBlueprintStorePriceItem> GetDepositedPriceItems()
    {
        return ZoneBlueprintStorePrices.DeserializePriceItems(_nview?.GetZDO()?.GetString(PurchaseDepositPayloadKey, "") ?? "");
    }

    private static List<ZoneBlueprintStorePriceItem> GetDepositedPriceItems(ZDO? zdo)
    {
        return ZoneBlueprintStorePrices.DeserializePriceItems(zdo?.GetString(PurchaseDepositPayloadKey, "") ?? "");
    }

    private void SetDepositedPriceItems(IReadOnlyList<ZoneBlueprintStorePriceItem> priceItems)
    {
        _nview?.GetZDO()?.Set(PurchaseDepositPayloadKey, ZoneBlueprintStorePrices.SerializePriceItems(priceItems));
    }

    private static void SetDepositedPriceItems(ZDO? zdo, IReadOnlyList<ZoneBlueprintStorePriceItem> priceItems)
    {
        zdo?.Set(PurchaseDepositPayloadKey, ZoneBlueprintStorePrices.SerializePriceItems(priceItems));
    }

    private void AddPurchaseDeposit(ZoneBlueprintRequirement requirement, int amount)
    {
        if (_nview == null || !_nview.IsValid() || !_nview.IsOwner() || CraftFromCompat.IsBlocked(this))
            throw new InvalidOperationException("Purchase material ledger lost authority.");
        if (amount <= 0)
        {
            return;
        }

        List<ZoneBlueprintStorePriceItem> deposits = GetDepositedPriceItems();
        ZoneBlueprintStorePriceItem? existing = deposits.FirstOrDefault(item => string.Equals(item.ItemName, requirement.ItemName, StringComparison.Ordinal));
        if (existing == null)
        {
            deposits.Add(new ZoneBlueprintStorePriceItem
            {
                ItemName = requirement.ItemName,
                PrefabName = requirement.PrefabName,
                DisplayName = requirement.DisplayName,
                Amount = amount
            });
        }
        else
        {
            existing.Amount = ZoneMaterialEscrow.AddAmountsSaturating(existing.Amount, amount);
            if (string.IsNullOrWhiteSpace(existing.PrefabName))
            {
                existing.PrefabName = requirement.PrefabName;
            }

            if (string.IsNullOrWhiteSpace(existing.DisplayName))
            {
                existing.DisplayName = requirement.DisplayName;
            }
        }

        SetDepositedPriceItems(ZoneBlueprintStorePrices.NormalizePriceItems(deposits));
    }

    private ZoneMaterialEscrow.Session CreatePurchaseEscrow()
    {
        return CreatePurchaseEscrow(GetPriceRequirements());
    }

    private ZoneMaterialEscrow.Session CreatePurchaseEscrow(IEnumerable<ZoneBlueprintRequirement> requirements)
    {
        return new ZoneMaterialEscrow.Session(requirements, GetPurchaseDeposited, AddPurchaseDeposit);
    }

    private static ZoneMaterialEscrow.Session CreatePurchaseReadSession(ZDO? zdo, IEnumerable<ZoneBlueprintRequirement> requirements)
    {
        // Keep this snapshot local to a read operation. Mutation sessions must
        // observe each accepted deposit before taking the next inventory stack.
        Dictionary<string, int> deposits = GetDepositedPriceItems(zdo)
            .ToDictionary(item => item.ItemName, item => item.Amount, StringComparer.Ordinal);
        return new ZoneMaterialEscrow.Session(
            requirements,
            itemName => deposits.TryGetValue(itemName, out int amount) ? amount : 0,
            (_, _) => { });
    }

    private static string FormatShortcut(BepInEx.Configuration.KeyboardShortcut shortcut)
    {
        string text = ConfigValueHelpers.FormatShortcut(shortcut);
        return string.Equals(text, "None", StringComparison.OrdinalIgnoreCase) ? "Unbound" : text;
    }

    private void OnDestroy()
    {
        CraftFromCompat.Cancel(this);
        ReleaseAzuCraftyBoxesContainer("StoreChest.OnDestroy");
        ZDO? zdo = _nview != null && _nview.IsValid() ? _nview.GetZDO() : null;
        if (zdo != null)
        {
            _cachedMode = zdo.GetString(ModeKey, _cachedMode);
            _cachedListingId = zdo.GetString(ListingIdKey, _cachedListingId);
            _cachedBlueprintName = zdo.GetString(BlueprintNameKey, _cachedBlueprintName);
        }

        DestroyOwnedPreview();
        ZoneBlueprintStoreChestRegistry.Unregister(this);
        ZoneBlueprintStorePreviewTool.NotifyStoreChestDestroyed(_cachedMode, _cachedListingId, _cachedBlueprintName);
    }

    private void DestroyOwnedPreview()
    {
        _ownedPreview.Destroy();
    }
}
