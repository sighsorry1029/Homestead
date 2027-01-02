using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public sealed partial class Probe
{
    private void DragBlueprint(BuildUi ui, Piece source, Piece target, bool after, bool allowed = true, Piece gapEnd = null)
    {
        Canvas.ForceUpdateCanvases();
        var buttons = (List<BuildUiPieceButton>)AccessTools.Field(typeof(BuildUi), "m_pieceButtons").GetValue(ui);
        var start = buttons.Single(b => b.Piece == source).gameObject;
        var data = new PointerEventData(EventSystem.current) { eligibleForClick = true, button = PointerEventData.InputButton.Left };
        void Point(GameObject button, float offset, Piece adjacent = null)
        {
            var rect = (RectTransform)button.transform;
            var canvas = rect.GetComponentInParent<Canvas>().rootCanvas;
            var pos = rect.TransformPoint(rect.rect.center + Vector2.right * (offset * rect.rect.width));
            if (adjacent)
            {
                var right = (RectTransform)buttons.Single(b => b.Piece == adjacent).transform;
                pos = (rect.TransformPoint(rect.rect.center) + right.TransformPoint(right.rect.center)) * .5f;
            }
            data.position = RectTransformUtility.WorldToScreenPoint(canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera, pos);
            var hits = new List<RaycastResult>();
            EventSystem.current.RaycastAll(data, hits);
            data.pointerCurrentRaycast = hits.FirstOrDefault();
            var hit = data.pointerCurrentRaycast.gameObject;
            if (!adjacent && (!hit || hit.GetComponentInParent<BuildUiPieceButton>()?.gameObject != button))
                throw new Exception($"Expected {button.name} at {data.position}, got {hit}");
        }
        Point(start, 0);
        data.pointerPressRaycast = data.pointerCurrentRaycast;
        data.pressPosition = data.position;
        data.pointerDrag = ExecuteEvents.GetEventHandler<IDragHandler>(start);
        ExecuteEvents.Execute(data.pointerDrag, data, ExecuteEvents.initializePotentialDrag);
        if (!allowed)
        {
            Check(data.pointerDrag != start, "filtered or sale grid leaves drag to its parent");
            return;
        }
        Check(data.pointerDrag == start, "blueprint handles mouse drag");
        if (target) Point(buttons.Single(b => b.Piece == target).gameObject, after ? .3f : -.3f, gapEnd);
        else
        {
            data.position = new Vector2(-10, -10);
            data.pointerCurrentRaycast = default;
        }
        ExecuteEvents.Execute(start, data, ExecuteEvents.beginDragHandler);
        data.dragging = true;
        ExecuteEvents.Execute(start, data, ExecuteEvents.dragHandler);
        Check(!data.eligibleForClick && GameObject.Find("HomesteadDragIcon"), "drag displays icon and suppresses selection");
        if (gapEnd)
        {
            var line = ui.GetComponentsInChildren<Image>().SingleOrDefault(i => i.name == "HomesteadInsertion" && i.enabled);
            Check(line && line.GetComponentInParent<BuildUiPieceButton>(), $"insertion line on gap hit {data.pointerCurrentRaycast.gameObject}");
        }
        ExecuteEvents.Execute(start, data, ExecuteEvents.endDragHandler);
    }

    private IEnumerator CheckHammerMenu()
    {
        bool combined = Environment.GetCommandLineArgs().Contains("-homestead-expect-seneal-dataforge");
        PreparePlacementPlayer();
        Player player = Player.m_localPlayer;
        player.SetGodMode(true);
        Piece wall = ZNetScene.instance.GetPrefab("woodwall").GetComponent<Piece>();
        AccessTools.Method(typeof(Player), "AddKnownPiece").Invoke(player, new object[] { wall });
        void Equip(string name)
        {
            var prefab = ObjectDB.instance.GetItemPrefab(name);
            var item = prefab.GetComponent<ItemDrop>().m_itemData.Clone();
            item.m_dropPrefab = prefab;
            item.m_durability = item.GetMaxDurability();
            AccessTools.Field(typeof(Character), "m_swimTimer").SetValue(player, 1f);
            Check(player.GetInventory().AddItem(item) && player.EquipItem(item) && player.GetBuildTool(), "equip " + name);
            AccessTools.Method(typeof(Player), "UpdateAvailablePiecesList").Invoke(player, null);
        }
        Equip("Hammer");
        yield return null;
        BuildUi ui = Hud.instance.m_buildUi;
        ui.OpenBuildMenu();
        var table = player.GetBuildTool();
        var lists = (List<IPieceList>)AccessTools.Field(typeof(BuildUi), "m_pieceLists").GetValue(ui);
        var tabs = (List<Button>)AccessTools.Field(typeof(BuildUi), "m_tabButtons").GetValue(ui);
        var handler = (TabHandler)AccessTools.Field(typeof(BuildUi), "m_tabHandler").GetValue(ui);
        var rows = (List<BuildUiTagButton>)AccessTools.Field(typeof(BuildUi), "m_tagButtons").GetValue(ui);
        var marker = mod.GetType("Homestead.ZoneBlueprintSaveToolMarker", true);
        var placement = (ConfigEntryBase)mod.GetType("Homestead.ClientConfig").GetField("_hammerMenuPlacement", Any).GetValue(null);
        var select = AccessTools.Method(typeof(BuildUi), "OnSelectTag");
        int top = lists.FindIndex(list => list.DisplayName == "Homestead");
        BuildUiTagButton Row() => rows.SingleOrDefault(r => r.m_displayName == "$hs_hammer_category");
        Piece[] Read(IPieceList list, int tag)
        {
            var pieces = new List<Piece>();
            list.GetAvailablePiecesWithTag(tag, table, pieces);
            return pieces.Where(p => p && p.GetComponent(marker)).ToArray();
        }
        void SetPlacement(string name) => placement.BoxedValue = Enum.Parse(placement.SettingType, name);

        var seneaLMenu = combined
            ? (ConfigEntry<bool>)BepInEx.Bootstrap.Chainloader.PluginInfos["seneaL.valheim.ui"].Instance.Config["Elements", "BuildMenu"]
            : null;
        bool originalMenu = seneaLMenu?.Value ?? false;
        var body = player.GetComponent<Rigidbody>();
        var originalConstraints = body.constraints;
        try
        {
            // Keep the elevated fixture out of the water for the entire menu sequence.
            body.constraints |= RigidbodyConstraints.FreezePosition;
            Check(placement.DefaultValue.ToString() == "DedicatedTab", "dedicated tab is the client default");
            SetPlacement("DedicatedTab");
            if (combined)
            {
                ui.SelectPieceList(0);
                Check(originalMenu && !tabs[top].gameObject.activeSelf && Row() && placement.BoxedValue.ToString() == "DedicatedTab",
                    "SeneaL uses Categories on first open without overwriting DedicatedTab");
                seneaLMenu.Value = false;
            }
            yield return null;
            yield return null;
            ui.SelectPieceList(0);
            Check(top >= 0 && tabs[top].gameObject.activeSelf && !Row(), "default has a dedicated tab and no Homestead category");
            if (combined || Environment.GetCommandLineArgs().Contains("-homestead-expect-dataforge"))
                Check(lists[0].GetType().FullName == "DataForge.HammerLayoutView", "DataForge hammer layout active");
            ui.SelectPieceList(top);
            Piece[] expected = Read(lists[top], -1);
            var kinds = expected.Select(p => p.GetComponent(marker)).ToArray();
            Check(expected.Length >= 8 && kinds.Select(m => marker.GetField("Kind").GetValue(m).ToString()).Distinct().Count() == 6 &&
                kinds.Any(m => (string)marker.GetField("BlueprintName").GetValue(m) == "sample_001"),
                "five distinct tools and saved sample blueprint available");
            string folder = Path.Combine(ProbePaths.Save, "Homestead", "Blueprints");
            string order = Path.Combine(folder, "BlueprintOrder.json");
            string previous = Path.Combine(ProbePaths.Save, "Homestead", "BlueprintOrder.json");
            Piece[] original = expected.ToArray();
            var pieces = (List<BuildUiPieceButton>)AccessTools.Field(typeof(BuildUi), "m_pieceButtons").GetValue(ui);
            bool Rendered(Piece[] sequence) => ui.gameObject.activeInHierarchy &&
                pieces.Where(b => b.gameObject.activeInHierarchy).Select(b => b.Piece).SequenceEqual(sequence);
            WaitUntil WaitForGrid(Piece[] sequence)
            {
                float timeout = Time.realtimeSinceStartup + 5f;
                return new WaitUntil(() => Rendered(sequence) || Time.realtimeSinceStartup >= timeout);
            }
            if (!combined)
            {
                yield return null;
                var filter = (TMP_InputField)AccessTools.Field(typeof(BuildUi), "m_searchField").GetValue(ui);
                filter.text = "sample";
                yield return null;
                DragBlueprint(ui, original[5], null, false, allowed: false);
                filter.text = "";
                yield return null;
                DragBlueprint(ui, original[7], null, false);
                yield return null;
                DragBlueprint(ui, original[7], original[4], false);
                yield return null;
                Check(!File.Exists(order) && Read(lists[top], -1).SequenceEqual(original), "outside and tool drops ignored, no order file");
                // Use only the isolated client's files. No explicit UI refresh or cache reset here.
                File.WriteAllText(previous, "[\"sample_002\"]");
                Call("HomesteadPlugin", "MoveBlueprintOrderIfNeeded");
                var moved = original.ToArray();
                (moved[5], moved[6]) = (moved[6], moved[5]);
                yield return WaitForGrid(moved);
                Check(Rendered(moved) && !File.Exists(previous) && File.Exists(order),
                    "old order migrates into Blueprints and appears on the open tab");
                File.WriteAllText(previous, "[\"sample_003\"]");
                Call("HomesteadPlugin", "MoveBlueprintOrderIfNeeded");
                Check(File.ReadAllText(previous + ".bak") == "[\"sample_003\"]" && File.ReadAllText(order) == "[\"sample_002\"]",
                    "new order wins and the conflicting old order is backed up");
                File.Delete(order);
                yield return WaitForGrid(original);
                Check(Rendered(original) && !File.Exists(order), "deleting order restores filename order on the open tab");
                Check(table.GetPieceIndex(original[7], out var index, out var category), "movable blueprint has a selection index");
                table.SetCategory(category);
                table.SetSelected(index);
                DragBlueprint(ui, original[7], original[5], true, gapEnd: original[6]);
                Check(Read(lists[top], -1)[6] == original[7], "drop between two buttons inserts into the gap");
                Check(table.GetSelectedPiece() == original[7], "moving the selected blueprint preserves selection");
                yield return null;
                DragBlueprint(ui, original[7], original[5], false);
                expected = original.Take(5).Concat(new[] { original[7], original[5], original[6] }).Concat(original.Skip(8)).ToArray();
                Check(ui.gameObject.activeSelf && table.GetSelectedPiece() == original[7] && Read(lists[top], -1).SequenceEqual(expected),
                    "dedicated drag inserts before target without selecting or closing");
                Check(File.Exists(order) && !File.Exists(previous), "drag after reset saves order inside Blueprints");
                // Discard the in-memory order and import another file that would normally sort first.
                var menu = mod.GetType("Homestead.ZoneBlueprintSaveToolMenu", true);
                menu.GetField("_savedOrder", Any).SetValue(null, null);
                File.Copy(Path.Combine(folder, "sample_001.blueprint"), Path.Combine(folder, "000_new.blueprint"));
                Call("ZoneBlueprintSaveToolMenu", "RefreshBlueprintPieces", true, true);
                AccessTools.Method(typeof(Player), "UpdateAvailablePiecesList").Invoke(player, null);
                var imported = Read(lists[top], -1);
                Check(imported.Take(expected.Length).SequenceEqual(expected) && imported.Last().m_name == "000_new",
                    "rescan reloads saved order and appends a new file");
                expected = imported;
                original = original.Concat(new[] { imported.Last() }).ToArray();
                yield return null;
                Check(!GameObject.Find("HomesteadDragIcon") && !GameObject.Find("HomesteadInsertion"), "drag visuals removed");
            }
            if (combined) seneaLMenu.Value = true;
            else SetPlacement("CategoryFilter");
            for (int i = 0; i < 25; i++) yield return null;
            Check(!tabs[top].gameObject.activeSelf && !handler.m_tabs[top].m_button && Row(),
                "live switch from dedicated tab to Categories creates one row and removes tab from navigation");
            int id = Row().m_tagId;
            Check(Read(lists[0], id).SequenceEqual(expected), "category preserves the exact dedicated tab contents and order");
            for (int i = 0; i < lists.Count; ++i)
                Check(Read(lists[i], -1).Length == 0, "no Homestead pieces in Show All: " + lists[i].DisplayName);
            bool sawWall = false;
            foreach (var other in rows.Where(r => r.m_tagId != id))
            {
                var ordinary = new List<Piece>();
                lists[0].GetAvailablePiecesWithTag(other.m_tagId, table, ordinary);
                sawWall |= ordinary.Contains(wall);
                Check(ordinary.All(p => !p.GetComponent(marker)), "no Homestead pieces in " + other.m_displayName);
            }
            Check(sawWall, "regular wood wall remains in its own category");
            if (combined)
            {
                Check(placement.BoxedValue.ToString() == "DedicatedTab", "SeneaL live override keeps the saved hammer preference");
                Type type = AccessTools.TypeByName("SeneaLUI.Hud.BuildMenuView");
                object view = type.GetField("_instance", Any).GetValue(null);
                object Field(object obj, string name) => obj.GetType().GetField(name, Any).GetValue(obj);
                var chips = ((IEnumerable)Field(view, "_chips")).Cast<object>();
                object chip = chips.Single(c => ((RectTransform)Field(c, "Root")).gameObject.activeInHierarchy &&
                    ((TMP_Text)Field(c, "Text")).text == Localization.instance.Localize("$hs_hammer_category"));
                Check(((CanvasGroup)Field(view, "_group")).alpha > 0 && (int)Field(chip, "TagId") == id,
                    "SeneaL build panel displays one Homestead chip with the DataForge row ID");
                var click = ((RectTransform)Field(chip, "Root")).GetComponent<UIInputHandler>();
                click.m_onLeftClick.Invoke(click);
                for (int i = 0; i < 25; i++) yield return null;
                Check(((List<Piece>)Field(view, "_visible")).SequenceEqual(expected), "clicking SeneaL chip shows all tools and blueprints");
                var cells = ((IEnumerable)Field(view, "_cells")).Cast<object>().Where(c =>
                    ((RectTransform)Field(Field(c, "Slot"), "Root")).gameObject.activeInHierarchy);
                Check(cells.Select(c => (Piece)Field(c, "Piece")).SequenceEqual(expected), "SeneaL rendered grid cells match the selected blueprints and tools");
            }
            else
            {
                select.Invoke(ui, new object[] { id });
                Check(pieces.Where(b => b.gameObject.activeInHierarchy && b.Piece && b.Piece.GetComponent(marker))
                    .Select(b => b.Piece).SequenceEqual(expected), "vanilla rendered buttons match the selected blueprints and tools");
                yield return null;
                DragBlueprint(ui, original[7], original[6], true);
                Check(Read(lists[0], id).SequenceEqual(original) && pieces.Select(b => b.Piece).SequenceEqual(original),
                    "category drag inserts after target and refreshes rendered buttons");
                var custom = File.ReadAllText(order);
                var alphabetical = original.Take(5).Concat(original.Skip(5).OrderBy(p => p.m_name, StringComparer.OrdinalIgnoreCase)).ToArray();
                var selected = table.GetSelectedPiece();
                File.WriteAllText(order, "[]");
                yield return WaitForGrid(alphabetical);
                Check(Rendered(alphabetical) && table.GetSelectedPiece() == selected,
                    "editing order updates the open category without changing selection");
                File.WriteAllText(order + ".tmp", custom);
                File.Replace(order + ".tmp", order, null);
                yield return WaitForGrid(original);
                Check(Rendered(original), "editor-style replacement restores custom order in place");
                File.Move(order, order + ".off");
                yield return WaitForGrid(alphabetical);
                Check(Rendered(alphabetical), "renaming order away resets the category");
                File.Move(order + ".off", order);
                yield return WaitForGrid(original);
                Check(Rendered(original), "renaming order back restores the category");
            }
            Check((int)AccessTools.Field(typeof(BuildUi), "m_currentTagId").GetValue(ui) == id, "Homestead category actually selected");
            if (!combined)
            {
                ui.OnSelectPiece(original[0]);
                yield return null;
                var save = CheckAreaSavePanel(player, wall);
                while (save.MoveNext()) yield return save.Current;
                ui.OpenBuildMenu();
                ui.SelectPieceList(0);
                select.Invoke(ui, new object[] { id });
            }
            Piece sample = expected.First(p => (string)marker.GetField("BlueprintName").GetValue(p.GetComponent(marker)) == "sample_001");
            Piece store = expected.First(p => marker.GetField("Kind").GetValue(p.GetComponent(marker)).ToString() == "Store");
            Type form = mod.GetType("Homestead.ZoneBlueprintStorePriceInputUi", true);
            Type main = mod.GetType("Homestead.ZoneBlueprintStoreUi", true);
            GameObject StorePanel() => (GameObject)main.GetField("_panel", Any).GetValue(null);
            void Sell()
            {
                string caption = (string)Call("HomesteadLocalization", "Text", "hs_store_sell");
                StorePanel().GetComponentsInChildren<Button>().Single(b => b.GetComponentInChildren<Text>()?.text == caption).onClick.Invoke();
            }
            ui.OnSelectPiece(store);
            yield return null;
            Check(StorePanel().activeInHierarchy, "hammer Store opens main panel");
            Sell();
            for (int i = 0; i < 20; i++) yield return null;
            Check(ui.gameObject.activeSelf && (int)AccessTools.Field(typeof(BuildUi), "m_currentTagId").GetValue(ui) == id,
                "Sell restores the actual category");
            if (!combined) DragBlueprint(ui, sample, null, false, allowed: false);
            if (combined)
            {
                var type = AccessTools.TypeByName("SeneaLUI.Hud.BuildMenuView");
                var view = type.GetField("_instance", Any).GetValue(null);
                Check(((List<Piece>)type.GetField("_visible", Any).GetValue(view)).Contains(sample), "Sell shows sample in SeneaL");
            }
            var banner = (GameObject)mod.GetType("Homestead.ZoneBlueprintHammerTable").GetField("_sellHint", Any).GetValue(null);
            Check(banner && banner.activeInHierarchy && banner.GetComponent<Text>().text.Length > 0, "fixed sale prompt visible");
            banner.GetComponentInChildren<Button>().onClick.Invoke();
            yield return null;
            yield return null;
            Check(StorePanel().activeInHierarchy && !banner, "cancel button removes sale prompt and returns to store");
            Sell();
            for (int i = 0; i < 10; i++) yield return null;
            Check(player.GetBuildTool() == table && ui.gameObject.activeInHierarchy &&
                (GameObject)mod.GetType("Homestead.ZoneBlueprintHammerTable").GetField("_sellHint", Any).GetValue(null),
                "second sale has a live hammer, menu and selection prompt");
            if (combined)
            {
                object Field(object obj, string name) => obj.GetType().GetField(name, Any).GetValue(obj);
                var view = AccessTools.TypeByName("SeneaLUI.Hud.BuildMenuView").GetField("_instance", Any).GetValue(null);
                var cell = ((IEnumerable)Field(view, "_cells")).Cast<object>().Single(c => (Piece)Field(c, "Piece") == sample &&
                    ((RectTransform)Field(Field(c, "Slot"), "Root")).gameObject.activeInHierarchy);
                var click = ((RectTransform)Field(Field(cell, "Slot"), "Root")).GetComponent<UIInputHandler>();
                click.m_onLeftClick.Invoke(click);
            }
            else ui.OnSelectPiece(sample);
            yield return null;
            var panel = (GameObject)form.GetField("_panel", Any).GetValue(null);
            Check(panel && panel.activeInHierarchy && !ui.gameObject.activeSelf &&
                form.GetField("_mode", Any).GetValue(null).ToString() == "Publish", "Sell selects sample directly into price form");
            var line = ((IList)form.GetField("Rows", Any).GetValue(null))[0];
            ((InputField)line.GetType().GetProperty("ItemInput").GetValue(line)).text = "Wood";
            ((InputField)line.GetType().GetProperty("AmountInput").GetValue(line)).text = "3";
            ((Button)form.GetField("_submitButton", Any).GetValue(null)).onClick.Invoke();
            yield return null;
            Check(StorePanel().activeInHierarchy && !panel.activeSelf && ((IList)main.GetField("_listings", Any).GetValue(null)).Count > 0,
                "direct Publish stores listing and returns to Store");
            var listed = ((IList)main.GetField("_listings", Any).GetValue(null))[0];
            object Property(string name) => listed.GetType().GetProperty(name).GetValue(listed);
            Call("ZoneBlueprintStoreUi", "Close");
            const string checkout = "ZoneBlueprintStoreTradeUi";
            Call(checkout, "OpenPurchase", Property("ListingId"), "", Property("Name"), Property("PriceItems"));
            var buy = (GameObject)mod.GetType("Homestead." + checkout).GetField("_panel", Any).GetValue(null);
            ((Button)mod.GetType("Homestead." + checkout).GetField("_preview", Any).GetValue(null)).onClick.Invoke();
            yield return null;
            Check(!buy.activeSelf && (bool)mod.GetType("Homestead.ZoneBlueprintStorePreviewTool").GetProperty("IsActive", Any).GetValue(null),
                "preview opens independently of purchase");
            Call("ZoneBlueprintStorePreviewTool", "DeactivateActive");
            Call(checkout, "ReturnFromPreview");
            Check(buy.activeInHierarchy, "preview returns to checkout");
            Call(checkout, "Close");
            ui.OpenBuildMenu();
            ui.SelectPieceList(0);
            select.Invoke(ui, new object[] { Row().m_tagId });
            CheckTabAccess(ui, top, id);
            if (combined) seneaLMenu.Value = false;
            else SetPlacement("DedicatedTab");
            yield return null;
            yield return null;
            Check(tabs[top].gameObject.activeSelf && !Row() &&
                (int)AccessTools.Field(typeof(BuildUi), "m_currentTagId").GetValue(ui) == -1,
                "live return to dedicated tab clears the selected category");
            if (!combined)
            {
                ui.OnSelectPiece(store);
                Sell();
                yield return null;
                Check((int)AccessTools.Field(typeof(BuildUi), "m_currentPieceList").GetValue(ui) == top, "Sell restores dedicated tab");
                ui.SelectPieceList(0);
                yield return null;
                Check(mod.GetType("Homestead.ZoneBlueprintHammerTable").GetField("_sellingWith", Any).GetValue(null) == null,
                    "switching tab exits Sell");
            }
            CheckTabAccess(ui, top);
            SetPlacement("CategoryFilter");
            yield return null;
            Equip("Hoe");
            ui.OpenBuildMenu();
            Check(!Row() && !tabs[top].gameObject.activeSelf, "Hoe has neither Homestead surface");
        }
        finally
        {
            if (body) body.constraints = originalConstraints;
            if (combined) seneaLMenu.Value = originalMenu;
            SetPlacement("DedicatedTab");
        }
    }
}
