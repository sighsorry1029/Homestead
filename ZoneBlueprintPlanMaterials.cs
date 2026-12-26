using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Homestead;

// The vanilla grid exposes selection events, but the active drag and its cleanup are private.
internal static class BlueprintInventoryGui
{
    internal static readonly AccessTools.FieldRef<InventoryGui, Container> Current =
        AccessTools.FieldRefAccess<InventoryGui, Container>("m_currentContainer");
    internal static readonly AccessTools.FieldRef<InventoryGui, GameObject> DragObject =
        AccessTools.FieldRefAccess<InventoryGui, GameObject>("m_dragGo");
    internal static readonly AccessTools.FieldRef<InventoryGui, ItemDrop.ItemData> DragItem =
        AccessTools.FieldRefAccess<InventoryGui, ItemDrop.ItemData>("m_dragItem");
    internal static readonly AccessTools.FieldRef<InventoryGui, Inventory> Source =
        AccessTools.FieldRefAccess<InventoryGui, Inventory>("m_dragInventory");
    internal static readonly AccessTools.FieldRef<InventoryGui, int> Amount =
        AccessTools.FieldRefAccess<InventoryGui, int>("m_dragAmount");
    private static readonly Action<InventoryGui, ItemDrop.ItemData?, Inventory?, int> SetupDrag =
        AccessTools.MethodDelegate<Action<InventoryGui, ItemDrop.ItemData?, Inventory?, int>>(
            AccessTools.Method(typeof(InventoryGui), "SetupDragItem", [typeof(ItemDrop.ItemData), typeof(Inventory), typeof(int)]));
    private static readonly Action<InventoryGui, bool> SplitDropping =
        AccessTools.MethodDelegate<Action<InventoryGui, bool>>(AccessTools.PropertySetter(typeof(InventoryGui), "IsSplitDropping"));
    private static readonly Action<InventoryGui, bool> UpdatePanel =
        AccessTools.MethodDelegate<Action<InventoryGui, bool>>(AccessTools.Method(typeof(InventoryGui), "UpdateCraftingPanel", [typeof(bool)]));

    internal static void ClearDrag(InventoryGui gui)
    {
        SetupDrag(gui, null, null, 1);
        SplitDropping(gui, false);
    }

    internal static void Refresh(InventoryGui gui) => UpdatePanel(gui, false);
}

internal sealed partial class ZoneBlueprintPlanAnchor
{
    private static int CompareMaterials(ZoneBlueprintRequirement a, int storedA, ZoneBlueprintRequirement b, int storedB)
    {
        int order = Math.Max(0, b.Amount - storedB).CompareTo(Math.Max(0, a.Amount - storedA));
        if (order == 0) order = b.Amount.CompareTo(a.Amount);
        return order != 0 ? order : string.CompareOrdinal(a.ItemName, b.ItemName);
    }

    // The grid shows one balance per material, never an oversized item in an Inventory.
    // Requirements are replaced when the plan or the set of completed pieces changes.
    private sealed class MaterialSlot(ZoneBlueprintRequirement cost)
    {
        internal readonly ZoneBlueprintRequirement Cost = cost;
        internal readonly string Key = MaterialPrefix + cost.ItemName;
        internal int Stored;
        internal ItemDrop? Drop;
        private int _shown = -1;
        private string _language = "";
        private string _label = "", _title = "", _tooltip = "";

        internal void Draw(InventoryElement cell)
        {
            int stored = Stored;
            if (_shown != stored || _language != HomesteadLocalization.CurrentLanguage)
            {
                _shown = stored;
                _language = HomesteadLocalization.CurrentLanguage;
                string color = stored == 0 ? "#FF8170" : stored < Cost.Amount ? "#FFDA62" : "#8DEB91";
                string ratio = $"{stored}/{Cost.Amount}";
                int scale = Math.Min(100, 700 / ratio.Length);
                _label = $"<size={scale}%><color={color}>{ratio}</color></size>";
                _title = Localization.instance.Localize(Cost.DisplayName);
                // External translations of this key already use {0} for the shortage.
                _tooltip = HomesteadLocalization.Format("hs_blueprint_requirement_tooltip",
                    Math.Max(0, Cost.Amount - stored), stored, Cost.Amount);
            }
            cell.m_used = true;
            cell.m_icon.enabled = true;
            cell.m_icon.sprite = Drop!.m_itemData.GetIcon();
            cell.m_icon.color = stored > 0 ? Color.white : new Color(1f, 1f, 1f, .45f);
            cell.m_amount.enabled = true;
            cell.m_amount.text = _label;
            cell.m_tooltip.m_topic = _title;
            cell.m_tooltip.m_text = _tooltip;
        }
    }

    private MaterialSlot?[] _slots = [];
    private List<ZoneBlueprintRequirement>? _slotRequirements;
    private bool _slotOrderFrozen;
    private bool _sortPending;
    private ItemDrop.ItemData? _materialCursor;
    private bool _withdrawing;

    // Show runs after access is granted, including a reopen after walking out of range.
    internal void StartMaterialDisplay() => _slotOrderFrozen = false;

    private void RebuildMaterialSlots(bool keepPositions)
    {
        // A late server plan can replace every requirement during an open visit.
        // Keep surviving items in their cells, leaving any gaps until the next sort.
        var slots = new MaterialSlot?[keepPositions ? Math.Max(_slots.Length, _requirements.Count) : _requirements.Count];
        Dictionary<string, int>? positions = null;
        if (keepPositions)
        {
            positions = new Dictionary<string, int>(_slots.Length, StringComparer.Ordinal);
            for (int i = 0; i < _slots.Length; i++)
                if (_slots[i] is { } previous) positions[previous.Cost.ItemName] = i;
            foreach (var cost in _requirements)
                if (positions.TryGetValue(cost.ItemName, out int index)) slots[index] = new MaterialSlot(cost);
        }
        int next = 0;
        foreach (var cost in _requirements)
        {
            if (positions != null && positions.ContainsKey(cost.ItemName)) continue;
            while (slots[next] != null) ++next;
            slots[next++] = new MaterialSlot(cost);
        }
        _slots = slots;
        _slotRequirements = _requirements;
        _sortPending = true;
    }

    internal bool DrawRequirementOverlay(InventoryGrid grid, bool preview = false)
    {
        if (!_container || grid.GetInventory() != _container!.GetInventory() || !_nview || !_nview!.IsValid()) return false;
        var cells = HomesteadGameAccess.InventoryElements(grid);
        var chest = _nview.GetZDO();
        bool keepPositions = !preview && _slotOrderFrozen;
        if (_slotRequirements != _requirements || (!keepPositions && _slots.Length != _requirements.Count))
            RebuildMaterialSlots(keepPositions);

        foreach (var slot in _slots)
        {
            if (slot == null) continue;
            int stored = Math.Max(0, chest.GetInt(slot.Key));
            if (slot.Stored == stored) continue;
            slot.Stored = stored;
            _sortPending = true;
        }
        if (!keepPositions && _sortPending)
        {
            Array.Sort(_slots, static (a, b) => CompareMaterials(a!.Cost, a.Stored, b!.Cost, b.Stored));
            _sortPending = false;
        }
        _slotOrderFrozen = !preview;
        for (int i = 0; i < _slots.Length && i < cells.Count; ++i)
        {
            // Never cover a real item waiting for absorption, or shift other cells under the cursor.
            if (cells[i].m_used || _slots[i] is not { } slot) continue;
            if (!slot.Drop) slot.Drop = FindPrefab(slot.Cost.PrefabName)?.GetComponent<ItemDrop>();
            if (slot.Drop) slot.Draw(cells[i]);
        }
        return true;
    }

    private MaterialSlot? SlotAt(Vector2i pos)
    {
        var inventory = _container!.GetInventory();
        int width = inventory.GetWidth();
        if (pos.x < 0 || pos.y < 0 || pos.x >= width || pos.y >= inventory.GetHeight() ||
            inventory.GetItemAt(pos.x, pos.y) != null) return null;
        int index = pos.y * width + pos.x;
        if (!_slotOrderFrozen || _slotRequirements != _requirements || index >= _slots.Length) return null;
        var slot = _slots[index];
        return slot != null && slot.Drop ? slot : null;
    }

    private bool CanWithdraw(InventoryGui gui, Player player)
    {
        if (Busy || _absorbing || _refundStarted || _planMismatch || !_nview || !_nview!.IsValid() ||
            !_nview.IsOwner() || _nview.GetZDO().GetBool(ConfirmedKey) || !_container ||
            BlueprintInventoryGui.Current(gui) != _container || !_container!.IsInUse() || player != Player.m_localPlayer ||
            !player || player.IsDead() || player.IsTeleporting() || player.InCutscene() ||
            Vector3.Distance(player.transform.position, transform.position) > gui.m_autoCloseDistance ||
            CraftFromCompat.IsBusy(this) || CraftFromCompat.IsBlocked(this)) return false;
        long id = player.GetPlayerID();
        return id != 0 && ZoneBlueprintChestLifecycle.HasContainerAccess(_container, id) &&
               (!_container.m_checkGuardStone || PrivateArea.CheckAccess(transform.position, 0f, flash: false));
    }

    internal ItemDrop.ItemData? SelectMaterial(InventoryGui gui, Player player, Vector2i pos, bool quickMove)
    {
        if (!CanWithdraw(gui, player) || SlotAt(pos) is not { } slot) return null;
        ItemDrop.ItemData prototype = slot.Drop!.m_itemData;
        int amount = Math.Min(GetDeposited(slot.Cost.ItemName), prototype.m_shared.m_maxStackSize);
        if (amount <= 0 || prototype.m_shared.m_name != slot.Cost.ItemName || prototype.m_shared.m_questItem) return null;
        if (quickMove)
        {
            Withdraw(gui, player, slot.Cost, amount, null);
            return null;
        }

        // Vanilla split and drag keep this same reference. Cancelling cannot lose anything:
        // it is never inserted in the chest and no balance has been debited yet.
        _materialCursor = prototype.Clone();
        _materialCursor.m_dropPrefab = slot.Drop.gameObject;
        _materialCursor.m_stack = amount;
        _materialCursor.m_gridPos = pos;
        return _materialCursor;
    }

    internal bool FinishMaterialDrag(InventoryGui gui, Player player, InventoryGrid target, Vector2i pos)
    {
        var cursor = _materialCursor;
        if (cursor == null || !ReferenceEquals(cursor, BlueprintInventoryGui.DragItem(gui))) return false;
        _materialCursor = null;
        int amount = Math.Min(BlueprintInventoryGui.Amount(gui), cursor.m_stack);
        bool fromHere = BlueprintInventoryGui.Source(gui) == _container!.GetInventory();
        BlueprintInventoryGui.ClearDrag(gui);
        if (fromHere && target == gui.m_playerGrid && target.GetInventory() == player.GetInventory() &&
            CanWithdraw(gui, player) && SlotAt(cursor.m_gridPos) is { } slot &&
            slot.Drop!.gameObject == cursor.m_dropPrefab && amount > 0)
            Withdraw(gui, player, slot.Cost, amount, pos);
        return true;
    }

    internal void TakeAllMaterials(InventoryGui gui, Player player)
    {
        if (!CanWithdraw(gui, player)) return;
        BlueprintInventoryGui.ClearDrag(gui);
        _materialCursor = null;
        // Preserve vanilla handling for an actual item left in the physical container.
        Inventory physical = _container!.GetInventory();
        if (physical.NrOfItems() > 0) player.GetInventory().MoveAll(physical);
        if (CanWithdraw(gui, player)) Withdraw(gui, player, null, int.MaxValue, null);
    }

    private void Withdraw(InventoryGui gui, Player player, ZoneBlueprintRequirement? selected, int requested, Vector2i? pos)
    {
        List<RefundMaterial> refunds = ReadRefundMaterials();
        if (refunds.Count == 0) return;
        var byName = new Dictionary<string, RefundMaterial>(StringComparer.Ordinal);
        foreach (var entry in refunds)
        {
            if (byName.ContainsKey(entry.ItemName)) return;
            byName.Add(entry.ItemName, entry);
        }
        var chest = _nview!.GetZDO();
        var bag = player.GetInventory();
        long total = 0;
        bool attempted = false;
        _withdrawing = true;
        try
        {
            foreach (var cost in _requirements)
            {
                if (selected != null && selected != cost) continue;
                int balance = GetDeposited(cost.ItemName);
                if (balance <= 0) continue;
                if (!byName.TryGetValue(cost.ItemName, out var refund)) continue;
                var prefab = FindPrefab(cost.PrefabName);
                if (refund.Amount != balance || refund.PrefabName != cost.PrefabName ||
                    !prefab || !prefab!.TryGetComponent(out ItemDrop drop) || drop.m_itemData.m_shared.m_name != cost.ItemName ||
                    drop.m_itemData.m_shared.m_questItem || drop.m_itemData.m_shared.m_maxStackSize < 1) continue;
                int limit = selected != null ? Math.Min(requested, drop.m_itemData.m_shared.m_maxStackSize) : requested;
                int take = Math.Min(balance, limit);
                attempted = true;
                if (pos == null)
                {
                    var prototype = drop.m_itemData;
                    long space = (long)Math.Max(0, bag.GetEmptySlots()) * prototype.m_shared.m_maxStackSize;
                    foreach (var stack in bag.GetAllItems())
                        if (stack.m_shared.m_name == cost.ItemName && stack.m_quality == prototype.m_quality &&
                            stack.m_worldLevel == prototype.m_worldLevel)
                            space += Math.Max(0, stack.m_shared.m_maxStackSize - stack.m_stack);
                    if (space == 0) continue;
                    take = (int)Math.Min(take, space);
                }

                // Reserve before inventory callbacks. Return unplaced units to BOTH records,
                // including a partial merge followed by false or a throwing mod callback.
                void SetBalance(int amount)
                {
                    refund.Amount = amount;
                    chest.Set(MaterialPrefix + cost.ItemName, amount);
                    chest.Set(RefundPayloadKey, EncodeRefund(refunds));
                }
                long Count()
                {
                    long count = 0;
                    foreach (var item in bag.GetAllItems())
                        if (item.m_shared.m_name == cost.ItemName) count += item.m_stack;
                    return count;
                }
                long before = Count();
                SetBalance(balance - take);
                try
                {
                    AddStacks(bag, drop, take, pos);
                }
                finally
                {
                    int received = (int)Math.Max(0L, Math.Min(take, Count() - before));
                    if (received != take) SetBalance(balance - received);
                    total += received;
                }
                if (selected != null || !_nview || !_nview.IsValid() || !_nview.IsOwner() ||
                    !_container || !_container!.IsInUse() || BlueprintInventoryGui.Current(gui) != _container) break;
            }
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning($"Blueprint material withdrawal interrupted: {ex.Message}");
        }
        finally { _withdrawing = false; }
        if (total > 0)
        {
            _lastReadySignature = null;
            Touch();
            BlueprintInventoryGui.Refresh(gui);
            player.Message(MessageHud.MessageType.TopLeft, HomesteadLocalization.Format("hs_blueprint_material_withdrawn", total));
        }
        else if (attempted) player.Message(MessageHud.MessageType.TopLeft, HomesteadLocalization.Text("hs_blueprint_material_no_space"));
    }

    // The public AddItem(item, pos) fills other stacks first. Use the exact overload
    // that vanilla calls for a grid drop, without giving it a real source stack to remove.
    private static readonly Func<Inventory, ItemDrop.ItemData, int, int, int, bool, bool> AddAt =
        AccessTools.MethodDelegate<Func<Inventory, ItemDrop.ItemData, int, int, int, bool, bool>>(
            AccessTools.Method(typeof(Inventory), "AddItem",
                new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(int), typeof(int), typeof(bool) }));

    private static void AddStacks(Inventory bag, ItemDrop drop, int remaining, Vector2i? pos)
    {
        int attempts = bag.GetWidth() * bag.GetHeight() + 1;
        while (remaining > 0 && attempts-- > 0)
        {
            var item = drop.m_itemData.Clone();
            item.m_dropPrefab = drop.gameObject;
            int amount = Math.Min(remaining, item.m_shared.m_maxStackSize);
            if (amount <= 0) return;
            item.m_stack = amount;
            if (pos is { } cell)
            {
                AddAt(bag, item, amount, cell.x, cell.y, false);
                return;
            }
            if (!bag.AddItem(item)) return;
            remaining -= amount;
        }
    }
}
