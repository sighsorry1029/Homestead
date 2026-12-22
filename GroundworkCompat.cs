using System;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;

namespace Homestead;

internal static class GroundworkCompat
{
    internal const string PluginGuid = "sighsorry.Groundwork";
    private delegate bool SelectedPlant(Player player, out Piece? piece, out Plant? plant);
    private static AccessTools.FieldRef<bool>? _gridMode;
    private static AccessTools.FieldRef<bool>? _placingBatch;
    private static SelectedPlant? _selectedPlant;
    private static Func<Player, Piece?, bool>? _povOwnsPlanting;
    private static bool _unavailable;

    internal static void Initialize(ManualLogSource log)
    {
        Shutdown();
        if (!Chainloader.PluginInfos.TryGetValue(PluginGuid, out var plugin)) return;
        try
        {
            Assembly assembly = plugin.Instance.GetType().Assembly;
            Type planting = assembly.GetType("Groundwork.MassPlantingSystem", throwOnError: true)!;
            Type pov = assembly.GetType("Groundwork.PathOfValheimanCompatSystem", throwOnError: true)!;
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
            var ghost = AccessTools.DeclaredMethod(typeof(Player), nameof(Player.UpdatePlacementGhost), [typeof(bool)]);
            if (Harmony.GetPatchInfo(ghost)?.Postfixes.Any(p => p.owner == PluginGuid &&
                p.PatchMethod.DeclaringType?.Assembly == assembly) != true)
                throw new MissingMethodException("Groundwork placement postfix");

            _gridMode = AccessTools.StaticFieldRefAccess<bool>(planting.GetField("_gridPlantingMode", flags)!);
            _placingBatch = AccessTools.StaticFieldRefAccess<bool>(planting.GetField("_placingBatch", flags)!);
            _selectedPlant = (SelectedPlant)planting.GetMethod("TryGetSelectedPlant", flags, null,
                [typeof(Player), typeof(Piece).MakeByRefType(), typeof(Plant).MakeByRefType()], null)!
                .CreateDelegate(typeof(SelectedPlant));
            _povOwnsPlanting = (Func<Player, Piece?, bool>)pov.GetMethod("OwnsPlanting", flags, null,
                [typeof(Player), typeof(Piece)], null)!.CreateDelegate(typeof(Func<Player, Piece, bool>));
        }
        catch (Exception ex)
        {
            Suspend(log, ex);
        }
    }

    internal static bool OwnsPlantingGrid(Player player)
    {
        if (_gridMode == null) return _unavailable;
        try
        {
            // Groundwork also supports forage pieces without a Plant component.
            return _placingBatch!() || (_gridMode() && !_povOwnsPlanting!(player, null) &&
                _selectedPlant!(player, out _, out _));
        }
        catch (Exception ex)
        {
            Suspend(HomesteadPlugin.HomesteadLogger, ex);
            return true;
        }
    }

    private static void Suspend(ManualLogSource log, Exception ex)
    {
        Shutdown();
        _unavailable = true;
        log.LogWarning($"Homestead cultivator grid paused because Groundwork planting state is unavailable: {ex.Message}");
    }

    internal static void Shutdown()
    {
        _unavailable = false;
        _gridMode = null;
        _placingBatch = null;
        _selectedPlant = null;
        _povOwnsPlanting = null;
    }
}
