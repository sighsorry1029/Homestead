namespace Homestead;

internal static class ZoneBlueprintChestLifecycle
{
    internal const string OwnerPlatformIdKey = "hs_blueprint_chest_owner_platform";

    public static void Initialize(ZDO? zdo)
    {
        if (zdo == null) return;
        ZoneBlueprintChestZdoRegistry.Refresh(zdo);
        ZoneBlueprintChestMapPins.Track(zdo);
    }

    internal static bool HasContainerAccess(Container? container, long playerId)
    {
        if (container == null)
        {
            return false;
        }

        switch (container.m_privacy)
        {
            case Container.PrivacySetting.Public:
                return true;
            case Container.PrivacySetting.Private:
                Piece piece = container.GetComponent<Piece>();
                return piece != null && piece.GetCreator() == playerId;
            default:
                return false;
        }
    }

    public static bool CanPlaceChests(string ownerPlatformId, int requestedCount, out string reason)
    {
        reason = "";
        int max = BlueprintConfig.MaxActiveChestsPerPlayer;
        ownerPlatformId = HomesteadPlayerIdentity.NormalizePlatformId(ownerPlatformId);
        if (max <= 0 || string.IsNullOrWhiteSpace(ownerPlatformId) || requestedCount <= 0)
        {
            return true;
        }

        if (!ZoneBlueprintChestZdoRegistry.TryGetActiveCount(ownerPlatformId, out int active))
        {
            reason = HomesteadLocalization.Text("hs_common_world_not_ready");
            return false;
        }

        if (active + requestedCount <= max)
        {
            return true;
        }

        reason = HomesteadLocalization.Format("hs_blueprint_chest_limit_reached", active, max);
        return false;
    }

    public static void SetOwnerPlatformId(ZDO? zdo, string ownerPlatformId)
    {
        if (zdo == null)
        {
            return;
        }

        zdo.Set(OwnerPlatformIdKey, HomesteadPlayerIdentity.NormalizePlatformId(ownerPlatformId));
        ZoneBlueprintChestZdoRegistry.Refresh(zdo);
        ZoneBlueprintChestMapPins.Track(zdo, refreshExisting: true);
    }

    public static string GetOwnerPlatformId(ZDO? zdo)
    {
        return HomesteadPlayerIdentity.NormalizePlatformId(zdo?.GetString(OwnerPlatformIdKey, "") ?? "");
    }
}
