using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Homestead;

internal static class ZoneGridSnap
{
    private static ManualLogSource Log = null!;
    private static bool _active;

    internal static bool IsActive => _active;

    internal static bool IsCultivator(Player player)
    {
        PieceTable table = player.GetBuildTool();
        return table && table.name.StartsWith("_CultivatorPieceTable", System.StringComparison.Ordinal);
    }

    internal static bool TryGetSpacing(Player player, out float spacing)
    {
        bool cultivator = IsCultivator(player);
        spacing = cultivator ? PlacementControlConfig.CultivatorGridSize : PlacementControlConfig.HammerGridSize;
        return !cultivator || !GroundworkCompat.OwnsPlantingGrid(player);
    }

    // Blueprint and store previews always belong to the hammer.
    internal static Vector3 SnapPosition(Vector3 position) =>
        _active ? RoundHorizontal(position, PlacementControlConfig.HammerGridSize) : position;

    private static Vector3 RoundHorizontal(Vector3 position, float grid)
    {
        position.x = RoundToGrid(position.x, grid);
        position.z = RoundToGrid(position.z, grid);
        return position;
    }

    internal static void Initialize(ManualLogSource logger)
    {
        Log = logger;
    }

    internal static void Update()
    {
        if (!IsLocalPlaceModeContext())
        {
            return;
        }

        if (IsShortcutDownLenient(PlacementControlConfig.GridSnapToggleHotkey) &&
            TryGetSpacing(Player.m_localPlayer, out _))
        {
            _active = !_active;
            Log.LogDebug($"Grid Snap toggled {(_active ? "on" : "off")}.");
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.UpdatePlacementGhost))]
    private static class PlayerUpdatePlacementGhostPatch
    {
        // Groundwork builds its batch preview from the ghost in the same postfix as its own snap.
        [HarmonyBefore(GroundworkCompat.PluginGuid)]
        private static void Postfix(Player __instance)
        {
            if (!IsLocalPlacementContext(__instance))
            {
                return;
            }

            if (!_active || InfinityHammerCompat.SuspendsGrid(__instance))
            {
                return;
            }

            SnapPlacementGhost(__instance);
        }
    }

    internal static bool IsLocalPlacementContext(Player player)
    {
        return IsLocalPlaceModeContext() &&
               player == Player.m_localPlayer &&
               player.m_placementGhost;
    }

    private static bool IsLocalPlaceModeContext()
    {
        Player player = Player.m_localPlayer;
        return player &&
               player.InPlaceMode() &&
               !player.IsDead() &&
               player.TakeInput() &&
               !global::Console.IsVisible() &&
               !HomesteadInputBlockers.IsTextInputVisible() &&
               !Menu.IsVisible();
    }

    private static bool IsShortcutDownLenient(KeyboardShortcut shortcut)
    {
        if (shortcut.MainKey == KeyCode.None || !Input.GetKeyDown(shortcut.MainKey))
        {
            return false;
        }

        foreach (KeyCode modifier in shortcut.Modifiers)
        {
            if (!IsShortcutModifierHeld(modifier))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsShortcutModifierHeld(KeyCode key)
    {
        return key switch
        {
            KeyCode.LeftShift or KeyCode.RightShift => Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift),
            KeyCode.LeftControl or KeyCode.RightControl => Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl),
            KeyCode.LeftAlt or KeyCode.RightAlt => Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt),
            KeyCode.None => true,
            _ => Input.GetKey(key)
        };
    }

    private static void SnapPlacementGhost(Player player)
    {
        if (ShouldSkipGhost(player.m_placementGhost))
        {
            return;
        }

        GameObject ghost = player.m_placementGhost;
        if (!IsCultivator(player))
        {
            ghost.transform.position = SnapPosition(ghost.transform.position);
            return;
        }

        if (GroundworkCompat.OwnsPlantingGrid(player) || !ghost.TryGetComponent(out Piece piece)) return;

        Vector3 target = RoundHorizontal(ghost.transform.position, PlacementControlConfig.CultivatorGridSize);
        if (!ZoneSystem.instance)
        {
            if (player.GetPlacementStatus() == Player.PlacementStatus.Valid)
                player.m_placementStatus = Player.PlacementStatus.Invalid;
            player.SetPlacementGhostValid(false);
            return;
        }
        ZoneSystem.instance.GetGroundData(ref target, out Vector3 normal, out var biome, out _, out Heightmap terrain);
        ghost.transform.position = target;

        // Keep the native ray's rejection. TryPlacePiece repeats this check on click.
        if (player.GetPlacementStatus() != Player.PlacementStatus.Valid) return;
        Player.PlacementStatus status = CheckCultivatorTarget(player, piece, target, terrain, normal, biome);
        if (status != Player.PlacementStatus.Valid)
        {
            player.m_placementStatus = status;
            player.SetPlacementGhostValid(false);
        }
    }

    private static Player.PlacementStatus CheckCultivatorTarget(Player player, Piece piece, Vector3 target,
        Heightmap terrain, Vector3 normal, Heightmap.Biome biome)
    {
        Vector3 origin = ZoneBuildCamera.TryGetBuildCameraOrigin(out Vector3 camera) ? camera : player.m_eye.position;
        if (!terrain || Vector3.Distance(origin, target) >= player.m_maxPlaceDistance + piece.m_extraPlacementDistance ||
            (piece.m_notOnTiltingSurface && normal.y < 0.8f) ||
            (piece.m_noInWater && target.y < Floating.GetLiquidLevel(target, 0f, LiquidType.Water)))
            return Player.PlacementStatus.Invalid;

        if ((piece.m_cultivatedGroundOnly || (piece.TryGetComponent(out Plant plant) && plant.m_needCultivatedGround)) &&
            !terrain.IsCultivated(target))
            return Player.PlacementStatus.NeedCultivated;

        if (piece.m_vegetationGroundOnly)
        {
            float vegetation = terrain.GetVegetationMask(target);
            if (biome == Heightmap.Biome.AshLands ? vegetation > 0.1f : vegetation < 0.25f)
                return Player.PlacementStatus.NeedDirt;
        }

        bool deepNorth = player.GetCurrentBiome() == Heightmap.Biome.DeepNorth;
        if (!piece.m_allowedInDeepSnow && deepNorth && terrain.GetCultivationMask(target) > player.m_deepSnowBuildHeight)
            return Player.PlacementStatus.DeepSnow;
        if (piece.m_requireDeepSnow && (!deepNorth || terrain.GetCultivationMask(target) <= 0f))
            return Player.PlacementStatus.NoSnow;
        return Player.PlacementStatus.Valid;
    }

    private static bool ShouldSkipGhost(GameObject ghost)
    {
        string ghostName = ghost.name;
        if (ghostName.StartsWith("Homestead_BlueprintSaveTool") ||
            ghostName.StartsWith("Homestead_AreaDismantleTool"))
        {
            return true;
        }

        Piece piece = ghost.GetComponent<Piece>();
        return piece && (piece.m_name == "Area Save" || piece.m_name == "Area Dismantle");
    }

    private static float RoundToGrid(float value, float grid)
    {
        if (grid <= 0f)
        {
            return value;
        }

        return Mathf.Round(value / grid) * grid;
    }
}
