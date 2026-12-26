using HarmonyLib;
using UnityEngine;

namespace Homestead;

internal static class ZoneBlueprintPlanDestroyPatches
{
    [HarmonyPatch(typeof(WearNTear), nameof(WearNTear.Destroy))]
    private static class WearNTearDestroyPatch
    {
        private static void Prefix(WearNTear __instance)
        {
            CleanupBeforeDestroy(__instance.gameObject, "WearNTear.Destroy");
        }
    }

    [HarmonyPatch(typeof(ZNetScene), nameof(ZNetScene.Destroy))]
    private static class ZNetSceneDestroyPatch
    {
        private static void Prefix(GameObject go)
        {
            CleanupBeforeDestroy(go, "ZNetScene.Destroy");
        }
    }

    private static void CleanupBeforeDestroy(GameObject go, string source)
    {
        if (!go)
        {
            return;
        }

        ZoneBlueprintPlanAnchor anchor = go.GetComponent<ZoneBlueprintPlanAnchor>();
        if (anchor != null)
        {
            try
            {
                anchor.HandleDestroyPrefix($"PlanChest.{source} prefix");
            }
            catch (System.Exception ex)
            {
                HomesteadPlugin.HomesteadLogger.LogError(
                    $"Failed to clean up blueprint plan anchor before destruction ({source}): {ex}");
            }
        }
    }
}

[HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.OnSelectedItem))]
internal static class ZoneBlueprintPlanInventorySelectedPatch
{
    private static bool Prefix(InventoryGui __instance, InventoryGrid grid, ref ItemDrop.ItemData? item, Vector2i pos, InventoryGrid.Modifier mod)
    {
        if (__instance == null || grid == null)
        {
            return true;
        }

        if (ZoneBlueprintPlanAnchor.TryGetAnchor(BlueprintInventoryGui.Current(__instance), out ZoneBlueprintPlanAnchor anchor))
        {
            return HandlePlanChest(__instance, grid, ref item, pos, mod, anchor);
        }

        return true;
    }

    private static bool HandlePlanChest(InventoryGui gui, InventoryGrid grid, ref ItemDrop.ItemData? item, Vector2i pos,
        InventoryGrid.Modifier mod, ZoneBlueprintPlanAnchor anchor)
    {
        Player player = Player.m_localPlayer;
        if (player == null || player.IsTeleporting())
        {
            return true;
        }

        Inventory containerInventory = BlueprintInventoryGui.Current(gui).GetInventory();
        bool targetIsPlanChest = grid.GetInventory() == containerInventory;
        if (BlueprintInventoryGui.DragObject(gui))
        {
            if (anchor.FinishMaterialDrag(gui, player, grid, pos)) return false;
            Inventory source = BlueprintInventoryGui.Source(gui);
            if (!targetIsPlanChest || source == containerInventory)
            {
                return true;
            }

            var drag = BlueprintInventoryGui.DragItem(gui);
            if (drag != null && source == player.GetInventory() && source.ContainsItem(drag) && !drag.m_shared.m_questItem)
            {
                anchor.TryAcceptMaterialFromInventory(source, drag, BlueprintInventoryGui.Amount(gui), message: true);
            }

            BlueprintInventoryGui.ClearDrag(gui);
            BlueprintInventoryGui.Refresh(gui);
            return false;
        }

        if (item == null)
        {
            if (!targetIsPlanChest) return true;
            if (grid != gui.ContainerGrid || mod == InventoryGrid.Modifier.Drop) return false;
            item = anchor.SelectMaterial(gui, player, pos, mod == InventoryGrid.Modifier.Move);
            // Reuse vanilla's cursor, split dialog and controller handling for the display item.
            return item != null;
        }

        if (mod == InventoryGrid.Modifier.Move && !targetIsPlanChest && !item.m_shared.m_questItem)
        {
            if (grid.GetInventory() == player.GetInventory() && player.GetInventory().ContainsItem(item))
                anchor.TryAcceptMaterialFromInventory(player.GetInventory(), item, item.m_stack, message: true);
            BlueprintInventoryGui.Refresh(gui);
            return false;
        }

        return true;
    }
}

[HarmonyPatch(typeof(InventoryGui), "OnTakeAll")]
internal static class ZoneBlueprintPlanInventoryTakeAllPatch
{
    private static bool Prefix(InventoryGui __instance)
    {
        if (!ZoneBlueprintPlanAnchor.TryGetAnchor(BlueprintInventoryGui.Current(__instance), out var anchor)) return true;
        if (Player.m_localPlayer) anchor.TakeAllMaterials(__instance, Player.m_localPlayer);
        return false;
    }
}

[HarmonyPatch(typeof(Container), nameof(Container.Interact))]
internal static class ZoneBlueprintPlanChestContainerPatch
{
    private static bool Prefix(Container __instance, Humanoid character, bool hold, ref bool __result)
    {
        if (hold || character is not Player player)
        {
            return true;
        }

        if (CraftFromCompat.IsBusy(__instance) || CraftFromCompat.IsBlocked(__instance))
        {
            __result = true;
            return false;
        }

        if (ZoneBlueprintPlanAnchor.TryGetAnchor(__instance, out ZoneBlueprintPlanAnchor anchor))
        {
            if (anchor.Busy)
            {
                __result = true;
                return false;
            }
            if (BlueprintConfig.ChestConfirmHotkey.IsDown())
            {
                ZoneBlueprintPlanAnchor.NoteConfirmInputFrame();
                __result = anchor.TryConfirm(player);
                return false;
            }

            anchor.BeginMaterialVisit();
            anchor.Touch();
        }

        return true;
    }
}

[HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.Hide))]
internal static class ZoneBlueprintPlanChestClosePatch
{
    private static void Prefix(Container? ___m_currentContainer, out Container? __state) => __state = ___m_currentContainer;

    private static void Postfix(Container? ___m_currentContainer, Container? __state)
    {
        // Hide releases the container before clearing the reference. Walking out of
        // range uses CloseContainer instead and must not initiate a build.
        if (__state && !___m_currentContainer && __state!.TryGetComponent(out ZoneBlueprintPlanAnchor anchor))
            anchor.EndMaterialVisit();
    }
}

[HarmonyPatch(typeof(Container), nameof(Container.GetHoverText))]
internal static class ZoneBlueprintPlanChestHoverPatch
{
    private const string MyLittleUiGuid = "shudnal.MyLittleUI";

    private static bool Prefix(Container __instance, ref string __result)
    {
        if (!TryBuildHoverText(__instance, out string hoverText))
        {
            return true;
        }

        __result = hoverText;
        return false;
    }

    [HarmonyAfter(new[] { MyLittleUiGuid })]
    [HarmonyPriority(Priority.Last)]
    private static void Postfix(Container __instance, ref string __result)
    {
        if (TryBuildHoverText(__instance, out string hoverText))
        {
            __result = hoverText;
        }
    }

    private static bool TryBuildHoverText(Container container, out string hoverText)
    {
        hoverText = "";
        if (ZoneBlueprintPlanAnchor.TryGetAnchor(container, out ZoneBlueprintPlanAnchor anchor))
        {
            hoverText = anchor.GetPlanHoverText();
            return true;
        }

        return false;
    }
}

[HarmonyPatch(typeof(InventoryGrid), nameof(InventoryGrid.UpdateGui))]
internal static class ZoneBlueprintPlanInventoryGridUpdateGuiPatch
{
    private static void Postfix(InventoryGrid __instance)
    {
        ZoneBlueprintChestInventoryScroll.TryKeepContainerGridAtTop(__instance);
        InventoryGui gui = InventoryGui.instance;
        if (gui == null || gui.ContainerGrid != __instance)
        {
            return;
        }

        if (ZoneBlueprintPlanAnchor.TryGetAnchor(BlueprintInventoryGui.Current(gui), out ZoneBlueprintPlanAnchor anchor))
        {
            anchor.DrawRequirementOverlay(__instance);
        }
    }
}

[HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.OnStackAll))]
internal static class ZoneBlueprintPlanInventoryStackAllPatch
{
    private static bool Prefix(InventoryGui __instance)
    {
        if (__instance == null)
        {
            return true;
        }

        Player player = Player.m_localPlayer;
        if (player == null)
        {
            return true;
        }

        if (ZoneBlueprintPlanAnchor.TryGetAnchor(BlueprintInventoryGui.Current(__instance), out ZoneBlueprintPlanAnchor anchor))
        {
            BlueprintInventoryGui.ClearDrag(__instance);
            anchor.TryAcceptAllFromPlayer(player);
            return false;
        }

        return true;
    }
}

[HarmonyPatch(typeof(Container), nameof(Container.StackAll))]
internal static class ZoneBlueprintPlanContainerStackAllPatch
{
    private static bool Prefix(Container __instance)
    {
        Player player = Player.m_localPlayer;
        if (player == null)
        {
            return true;
        }

        if (ZoneBlueprintPlanAnchor.TryGetAnchor(__instance, out ZoneBlueprintPlanAnchor anchor))
        {
            anchor.TryAcceptAllFromPlayer(player);
            return false;
        }

        return true;
    }
}
