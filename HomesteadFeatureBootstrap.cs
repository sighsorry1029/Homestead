using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;

namespace Homestead;

internal static class HomesteadFeatureBootstrap
{
    private static Player? _lastLocalPlayer;

    public static void Initialize(ManualLogSource logger, Harmony harmony)
    {
        HomesteadInputBlockers.Initialize(logger);
        ZoneSessionResetRegistry.Initialize(logger);
        ZoneBlueprintCommands.Initialize(logger);
        ZoneBlueprintSaveTool.Initialize(logger);
        ZoneBlueprintSaveAccess.Initialize();
        ZoneAreaDismantleTool.Initialize(logger);
        ZoneBlueprintSnapPointTool.Initialize(logger);
        ZoneBlueprintPlacementTool.Initialize(logger);
        ZoneBlueprintChestVfx.Initialize(logger);
        ZoneBlueprintPlanChestPrefab.Initialize(logger);
        ZoneBlueprintChestZdoRegistry.Initialize(logger);
        ZoneBlueprintChestMapPins.Initialize(logger);
        ZoneBlueprintChestCommands.Initialize(logger);
        ZoneBlueprintStore.Initialize(logger);
        ZoneAreaRepair.Initialize(logger);
        ZoneBuildCamera.Initialize(logger);
        GroundworkCompat.Initialize(logger);
        ZoneGridSnap.Initialize(logger);
        ZonePlacementAdjust.Initialize(logger);
        ZoneDvergrCirclet.Initialize(logger);
        RegisterSessionResetters();

        harmony.PatchAll(Assembly.GetExecutingAssembly());
        PlantEasilyCompat.Initialize(logger, harmony);
        InfinityHammerCompat.Initialize(logger, harmony);
        PathOfValheimanCompat.Initialize(logger, harmony);
        ZoneBuildCameraFirstPersonCompat.Initialize(logger, harmony);
        VeiledRecipesCompat.Initialize(logger);
        AzuCraftyBoxesCompat.Initialize(logger, harmony);
        CraftFromCompat.Initialize(logger);
        ZoneWorldEditTerrainCompat.Initialize(logger, harmony);
    }

    private static void RegisterSessionResetters()
    {
        ZoneSessionResetRegistry.Register("Homestead input", HomesteadUi.ResetInput);
        ZoneSessionResetRegistry.Register("Blueprint material requests", CraftFromCompat.Reset);
        ZoneSessionResetRegistry.Register("Icon render queue", HomesteadIconRenderer.Instance.Shutdown);
        ZoneSessionResetRegistry.Register("Blueprint RPC queue", ZoneBlueprintNetworkPayload.ResetForWorldSession);
        ZoneSessionResetRegistry.Register("Blueprint plan ghost cleanup", ZoneBlueprintCommands.ResetForWorldSession);
        ZoneSessionResetRegistry.Register("Area Save Clan access", ZoneBlueprintSaveAccess.ResetForWorldSession);
        ZoneSessionResetRegistry.Register("Area dismantle tool", ZoneAreaDismantleTool.Deactivate);
        ZoneSessionResetRegistry.Register("Blueprint snap point tool", ZoneBlueprintSnapPointTool.ResetForWorldSession);
        ZoneSessionResetRegistry.Register("Blueprint placement tool", ZoneBlueprintPlacementTool.Deactivate);
        ZoneSessionResetRegistry.Register("Blueprint menu", ZoneBlueprintSaveToolMenu.ResetForWorldSession);
        ZoneSessionResetRegistry.Register("Blueprint visual descriptors", ZoneBlueprintPreviewBuilder.ClearCache);
        ZoneSessionResetRegistry.Register("Blueprint plan RPC", ZoneBlueprintPlanRpc.ResetForWorldSession);
        ZoneSessionResetRegistry.Register("Blueprint store", ZoneBlueprintStore.ResetForWorldSession);
        ZoneSessionResetRegistry.Register("Build camera", ZoneBuildCamera.ResetForWorldSession);
        ZoneSessionResetRegistry.Register("Path of Valheiman passive queries", PathOfValheimanCompat.ResetForWorldSession);
        ZoneSessionResetRegistry.Register("Placement adjustments", ZonePlacementAdjust.ResetForWorldSession);
        ZoneSessionResetRegistry.Register("ContentsWithin preview", ZoneContentsWithinBlueprintChestPreview.ResetForWorldSession);
        ZoneSessionResetRegistry.Register("Dvergr circlet", ZoneDvergrCirclet.ResetForWorldSession);
        ZoneSessionResetRegistry.Register("Status HUD", ZoneAreaToolStatusHud.Shutdown);
    }

    public static void Update()
    {
        ZoneBlueprintNetworkPayload.Update();
        ZoneBlueprintChestZdoRegistry.Update();
        ZoneBlueprintCommands.Update();
        ZoneBlueprintSaveAccess.Update();
        ZoneBlueprintChestCommands.RegisterRpcs();
        ZoneBlueprintChestVfx.Update();
        ZoneAreaDismantleTool.RegisterRpcs();
        ZoneBlueprintSaveToolMenu.Update();
        ZoneBlueprintPlanRpc.Update();
        ZoneBlueprintStore.Update();
        ZoneBlueprintPurchaseHandoff.Update();
        ZoneBuildCamera.Update();
        ZoneGridSnap.Update();
        ZoneDvergrCirclet.Update();
        VeiledRecipesCompat.Update();
        ZoneWorldEditTerrainCompat.Update();
    }

    public static void Shutdown()
    {
        ZoneSessionResetRegistry.ResetForWorldSession("shutdown");
        CraftFromCompat.Shutdown();
        ZoneBlueprintPurchaseHandoff.Reset();
        ZoneBuildCameraFirstPersonCompat.Shutdown();
        PlantEasilyCompat.Shutdown();
        GroundworkCompat.Shutdown();
        InfinityHammerCompat.Shutdown();
        PathOfValheimanCompat.Shutdown();
        ZoneBlueprintChestMapPins.Shutdown();
        ZoneBlueprintChestZdoRegistry.Shutdown();
        ZoneBlueprintStoreDraftRepository.Flush(force: true);
        HomesteadUi.Shutdown();
        HomesteadPrefabs.Shutdown();
        ZoneBlueprintDitherShader.Shutdown();
    }

    public static void OnLocalPlayerSet()
    {
        ZoneBuildCamera.DisableBuildMode();
        Player? player = Player.m_localPlayer;
        if (player == null || player == _lastLocalPlayer)
        {
            return;
        }

        _lastLocalPlayer = player;
        ZoneSessionResetRegistry.ResetForWorldSession("local player changed");
    }
}

[HarmonyPatch(typeof(Player), nameof(Player.SetLocalPlayer))]
internal static class HomesteadPlayerSetLocalPlayerPatch
{
    private static void Postfix()
    {
        HomesteadFeatureBootstrap.OnLocalPlayerSet();
    }
}
