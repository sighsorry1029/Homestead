using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;

namespace Homestead;

internal sealed partial class ZoneBlueprintPlanAnchor
{
    private int _inventoryPreviewFrame = -2;

    [HarmonyPatch]
    private static class InventorySlotsContainerPreviewPatch
    {
        private static MethodInfo? _target;

        private static bool Prepare()
        {
            if (!Chainloader.PluginInfos.TryGetValue("sighsorry.InventorySlots", out var plugin) || !plugin.Instance)
                return false;

            var type = plugin.Instance.GetType();
            _target = AccessTools.DeclaredMethod(type, "RenderContainerPreview", [typeof(InventoryGui)]);
            const BindingFlags fields = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
            if (_target is { IsStatic: true } && _target.ReturnType == typeof(void) &&
                type.GetField("_containerPreviewActive", fields)?.FieldType == typeof(bool) &&
                type.GetField("_containerPreviewTarget", fields)?.FieldType == typeof(Container)) return true;

            HomesteadPlugin.HomesteadLogger.LogWarning("Unsupported InventorySlots preview. Using the Homestead material hover.");
            return false;
        }

        private static MethodBase TargetMethod() => _target!;

        // Follow the panel that InventorySlots actually rendered, including its close delay.
        // Only decorate the grid. InventorySlots owns access, the real inventory and input.
        private static void Postfix(InventoryGui __0, bool ____containerPreviewActive, Container? ____containerPreviewTarget)
        {
            if (!____containerPreviewActive || !__0 || !__0.ContainerGrid ||
                !TryGetAnchor(____containerPreviewTarget, out var anchor) ||
                !anchor.DrawRequirementOverlay(__0.ContainerGrid, preview: true)) return;

            anchor._inventoryPreviewFrame = Time.frameCount;
            if (_materialHover && _materialHover!.gameObject.activeSelf)
                _materialHover.gameObject.SetActive(false);
        }
    }
}
