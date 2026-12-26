using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Homestead;

internal static class ZoneBlueprintStoreListingAction
{
    private readonly struct UploadedListingDraft
    {
        public UploadedListingDraft(string name, string iconPngBase64, ZoneBlueprintFile blueprint, ZoneBlueprintStoreDraftLease lease)
        {
            Name = name;
            IconPngBase64 = iconPngBase64;
            Blueprint = blueprint;
            ListingId = lease.ListingId;
            BlueprintFile = lease.BlueprintFile;
        }

        public string Name { get; }
        public string IconPngBase64 { get; }
        public ZoneBlueprintFile Blueprint { get; }
        public string ListingId { get; }
        public string BlueprintFile { get; }
        public int EntryCount => Blueprint.Entries.Count;
    }

    private static string GetListingExpiryAt(DateTime utcNow)
    {
        int listingDays = BlueprintConfig.StoreSettings.ListingDays;
        return listingDays <= 0 ? "" : HomesteadTimestamp.Format(utcNow.AddDays(listingDays));
    }

    private static bool TryNormalizeListingName(string requestedName, out string name, out string reason)
    {
        name = ZoneBlueprintStoreDraftRepository.TrimName(requestedName);
        if (!string.IsNullOrWhiteSpace(name))
        {
            reason = "";
            return true;
        }

        reason = HomesteadLocalization.Text("hs_store_blueprint_name_required");
        return false;
    }

    private static bool TryCreateUploadedListingDraft(
        string name,
        string iconPngBase64,
        IZoneBlueprintPayloadCarrier upload,
        long sellerPlayerId,
        string sellerPlatformId,
        out UploadedListingDraft draft,
        out string reason)
    {
        draft = default;
        ZoneBlueprintStoreCatalog catalog = ZoneBlueprintStoreDraftRepository.LoadActiveCatalog();
        if (!ZoneBlueprintStoreAccess.CheckStoreListingLimit(catalog, sellerPlatformId, out reason))
        {
            return false;
        }

        if (!ZoneBlueprintNetworkPayload.TryValidateIconBase64(iconPngBase64, out reason))
        {
            return false;
        }

        if (!ZoneBlueprintNetworkPayload.TryDeserializeBlueprintUpload(upload.BlueprintPayload, upload.BlueprintEncoding, out ZoneBlueprintFile blueprint, out reason))
        {
            return false;
        }

        reason = ZoneBlueprintStoreBlueprints.ValidateStoreBlueprint(blueprint);
        if (!string.IsNullOrWhiteSpace(reason))
        {
            return false;
        }

        draft = new UploadedListingDraft(name, iconPngBase64, blueprint, ZoneBlueprintStoreDraftRepository.CreateDraft(name, blueprint));
        reason = "";
        return true;
    }

    public static ZoneBlueprintStoreRpcEnvelope ExecutePublish(ZoneBlueprintStorePublishRequest request, Player? player, long sender)
    {
        if (!ZoneBlueprintStoreAccess.TryResolveRequester(player, sender, out long sellerPlayerId, out string sellerName, out _, out _, out string reason))
        {
            return ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.Publish, reason);
        }

        string sellerPlatformId = ZoneBlueprintStoreAccess.ResolveRequesterPlatformId(player, sender, sellerPlayerId);
        if (!Guid.TryParseExact(request.RequestId, "N", out _))
            return ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.Publish, HomesteadLocalization.Text("hs_store_blueprint_name_required"));
        if (ZoneBlueprintStoreDraftRepository.LoadActiveCatalog().Listings.Any(l =>
            l.SellerPlayerId == sellerPlayerId && l.PublishId == request.RequestId))
            return ZoneBlueprintStoreDtos.Status(ZoneBlueprintStoreRpcType.Publish, true, "");

        if (!TryNormalizeListingName(request.Name, out string name, out reason))
        {
            return ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.Publish, reason);
        }

        List<ZoneBlueprintStorePriceItem> priceItems = ZoneBlueprintStorePrices.NormalizePriceItems(request.PriceItems);
        if (priceItems.Count == 0)
        {
            return ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.Publish, HomesteadLocalization.Text("hs_store_price_required"));
        }

        if (priceItems.Count > ZoneBlueprintStorePrices.MaxPriceItemTypes)
        {
            return ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.Publish, HomesteadLocalization.Format("hs_store_price_too_many_types", ZoneBlueprintStorePrices.MaxPriceItemTypes));
        }

        if (!ZoneBlueprintStorePrices.TryValidatePriceItems(priceItems, out priceItems, out string priceReason))
        {
            return ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.Publish, priceReason);
        }

        if (!TryCreateUploadedListingDraft(name, request.IconPngBase64, request, sellerPlayerId, sellerPlatformId, out UploadedListingDraft draft, out reason))
        {
            return ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.Publish, reason);
        }

        ZoneBlueprintStoreCatalog catalog = ZoneBlueprintStoreDraftRepository.LoadActiveCatalog();
        DateTime utcNow = DateTime.UtcNow;
        ZoneBlueprintStoreListing listing = new()
        {
            PublishId = request.RequestId,
            ListingId = draft.ListingId,
            Name = draft.Name,
            SellerName = sellerName,
            SellerPlayerId = sellerPlayerId,
            SellerPlatformId = sellerPlatformId,
            CreatedAt = HomesteadTimestamp.Format(utcNow),
            ExpiresAt = GetListingExpiryAt(utcNow),
            PriceItems = priceItems,
            EntryCount = draft.EntryCount,
            BlueprintFile = draft.BlueprintFile,
            IconPngBase64 = draft.IconPngBase64,
            Active = true
        };
        catalog.Listings.Add(listing);
        ZoneBlueprintStoreNotification notification = ZoneBlueprintStoreNotifications.AddPublicNewListingNotification(catalog, sellerName, listing);
        if (!ZoneBlueprintStoreDraftRepository.TrySaveCatalogImmediate(catalog, out string saveReason))
        {
            catalog.Listings.Remove(listing);
            catalog.Notifications.Remove(notification);
            ZoneBlueprintStoreDraftRepository.SaveCatalog(catalog);
            ZoneBlueprintStoreDraftRepository.DeleteFile(draft.BlueprintFile);
            return ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.Publish, saveReason);
        }

        ZoneBlueprintStoreNotifications.PushNotification(notification);

        return ZoneBlueprintStoreDtos.Status(ZoneBlueprintStoreRpcType.Publish, true, HomesteadLocalization.Format("hs_store_listed", draft.Name, ZoneBlueprintStorePrices.FormatPrice(priceItems)));
    }

    public static ZoneBlueprintStoreRpcEnvelope ExecuteDelist(ZoneBlueprintStoreDelistRequest request, Player? player, long sender)
    {
        if (!ZoneBlueprintStoreAccess.TryResolveRequester(player, sender, out long playerId, out _, out _, out _, out string reason))
        {
            return ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.Delist, reason);
        }

        ZoneBlueprintStoreCatalog catalog = ZoneBlueprintStoreDraftRepository.LoadActiveCatalog();
        ZoneBlueprintStoreListing? listing = catalog.Listings.FirstOrDefault(item =>
            item.Active &&
            string.Equals(item.ListingId, request.ListingId, StringComparison.Ordinal));
        if (listing == null)
        {
            return ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.Delist, HomesteadLocalization.Text("hs_store_listing_not_found"));
        }

        if (!ZoneBlueprintStoreAccess.IsStoreListingOwner(listing, playerId))
        {
            return ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.Delist, HomesteadLocalization.Text("hs_store_only_seller_delist"));
        }

        if (!ZoneBlueprintStoreDraftRepository.TryRemoveListingsImmediate(catalog, new[] { listing }, out string saveReason))
        {
            return ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.Delist, saveReason);
        }

        return ZoneBlueprintStoreDtos.StatusWithListingPatch(ZoneBlueprintStoreRpcType.Delist, true, HomesteadLocalization.Format("hs_store_delisted", listing.Name), catalog, listing, playerId, removeListing: true);
    }

    public static ZoneBlueprintStoreRpcEnvelope ExecuteEditPrice(ZoneBlueprintStoreEditPriceRequest request, Player? player, long sender)
    {
        if (!ZoneBlueprintStoreAccess.TryResolveRequester(player, sender, out long playerId, out _, out _, out _, out string reason))
        {
            return ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.EditPrice, reason);
        }

        if (!ZoneBlueprintStorePrices.TryValidatePriceItems(request.PriceItems, out List<ZoneBlueprintStorePriceItem> priceItems, out reason))
        {
            return ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.EditPrice, reason);
        }

        ZoneBlueprintStoreCatalog catalog = ZoneBlueprintStoreDraftRepository.LoadActiveCatalog();
        ZoneBlueprintStoreListing? listing = catalog.Listings.FirstOrDefault(item =>
            item.Active &&
            string.Equals(item.ListingId, request.ListingId, StringComparison.Ordinal));
        if (listing == null)
        {
            return ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.EditPrice, HomesteadLocalization.Text("hs_store_listing_not_found"));
        }

        if (!ZoneBlueprintStoreAccess.IsStoreListingOwner(listing, playerId))
        {
            return ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.EditPrice, HomesteadLocalization.Text("hs_store_edit_price_owner_only"));
        }

        listing.PriceItems = priceItems;
        if (!ZoneBlueprintStoreDraftRepository.TrySaveCatalogImmediate(catalog, out string saveReason))
        {
            return ZoneBlueprintStoreDtos.Fail(ZoneBlueprintStoreRpcType.EditPrice, saveReason);
        }

        return ZoneBlueprintStoreDtos.StatusWithListingPatch(ZoneBlueprintStoreRpcType.EditPrice, true, HomesteadLocalization.Format("hs_store_price_updated", listing.Name, ZoneBlueprintStorePrices.FormatPrice(priceItems)), catalog, listing, playerId);
    }
}
