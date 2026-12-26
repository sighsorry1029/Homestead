namespace Homestead;

internal static class ZoneBlueprintStorePreviewAction
{
    public static ZoneBlueprintStoreRpcEnvelope ExecutePreview(ZoneBlueprintStorePreviewRequest request)
    {
        if (!ZoneBlueprintStoreBlueprints.TryLoadListingBlueprint(request.ListingId, out ZoneBlueprintStoreListing listing, out ZoneBlueprintFile blueprint, out string reason))
        {
            return ZoneBlueprintStoreRpcTransport.CreateEnvelope(ZoneBlueprintStoreRpcType.Preview, new ZoneBlueprintStorePreviewResponse { RequestId = request.RequestId, Success = false, Message = reason, ListingId = request.ListingId, OfferId = request.OfferId });
        }

        if (!ZoneBlueprintNetworkPayload.TryCreatePreviewPayload(blueprint, out byte[] previewPayload, out reason))
        {
            return ZoneBlueprintStoreRpcTransport.CreateEnvelope(ZoneBlueprintStoreRpcType.Preview, new ZoneBlueprintStorePreviewResponse { RequestId = request.RequestId, Success = false, Message = reason, ListingId = request.ListingId, OfferId = request.OfferId });
        }

        return ZoneBlueprintStoreRpcTransport.CreateEnvelope(ZoneBlueprintStoreRpcType.Preview, new ZoneBlueprintStorePreviewResponse
        {
            RequestId = request.RequestId,
            Success = true,
            ListingId = listing.ListingId,
            OfferId = request.OfferId,
            Name = listing.Name,
            BlueprintEncoding = ZoneBlueprintNetworkPayload.GzipEncoding,
            BlueprintPayload = previewPayload
        });
    }
}
