using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Homestead;

internal sealed partial class ZoneBlueprintPlanAnchor
{
    private int _inventoryPreviewFrame = -2;
    private int _lastMaterialHoverFrame = -2;

    private bool ShouldDeferMaterialHover()
    {
        int frame = Time.frameCount;
        bool entering = _lastMaterialHoverFrame != frame - 1;
        _lastMaterialHoverFrame = frame;

        // InventoryGui may have sampled the previous target before Player.UpdateHover.
        // Allow one update on entry, then defer only to a preview that actually rendered.
        return _inventoryPreviewFrame >= frame - 1 ||
               (entering && InventorySlotsContainerPreviewPatch.PreviewEnabled);
    }

    [HarmonyPatch]
    private static class InventorySlotsContainerPreviewPatch
    {
        private static MethodInfo? _target;
        private static ConfigEntry<float>? _closeDelay;
        internal static bool PreviewEnabled => _closeDelay?.Value > 0f;

        private static bool Prepare()
        {
            if (!Chainloader.PluginInfos.TryGetValue("sighsorry.InventorySlots", out var plugin) || !plugin.Instance)
                return false;

            var type = plugin.Instance.GetType();
            _target = AccessTools.DeclaredMethod(type, "RenderContainerPreview", [typeof(InventoryGui)]);
            const BindingFlags fields = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
            if (_target is { IsStatic: true } && _target.ReturnType == typeof(void) &&
                type.GetField("_containerPreviewActive", fields)?.FieldType == typeof(bool) &&
                type.GetField("_containerPreviewTarget", fields)?.FieldType == typeof(Container))
            {
                // Zero disables previews. Keep the entry so live edits take effect without polling reflection.
                _closeDelay = type.GetField("_containerPreviewCloseDelay", fields)?.GetValue(null) as ConfigEntry<float>;
                return true;
            }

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
