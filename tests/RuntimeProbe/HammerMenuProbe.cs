using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public sealed partial class Probe
{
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

        try
        {
            Check(placement.DefaultValue.ToString() == "DedicatedTab", "dedicated tab is the client default");
            SetPlacement("DedicatedTab");
            yield return null;
            ui.SelectPieceList(0);
            Check(top >= 0 && tabs[top].gameObject.activeSelf && !Row(), "default has a dedicated tab and no Homestead category");
            if (combined) Check(lists[0].GetType().FullName == "DataForge.HammerLayoutView", "DataForge hammer layout active");
            ui.SelectPieceList(top);
            Piece[] expected = Read(lists[top], -1);
            var kinds = expected.Select(p => p.GetComponent(marker)).ToArray();
            Check(kinds.Select(m => marker.GetField("Kind").GetValue(m).ToString()).Distinct().Count() == 6 &&
                kinds.Any(m => (string)marker.GetField("BlueprintName").GetValue(m) == "sample_001"),
                "five distinct tools and saved sample blueprint available");
            SetPlacement("CategoryFilter");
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
                var pieces = (List<BuildUiPieceButton>)AccessTools.Field(typeof(BuildUi), "m_pieceButtons").GetValue(ui);
                Check(pieces.Where(b => b.gameObject.activeInHierarchy && b.Piece && b.Piece.GetComponent(marker))
                    .Select(b => b.Piece).SequenceEqual(expected), "vanilla rendered buttons match the selected blueprints and tools");
            }
            Check((int)AccessTools.Field(typeof(BuildUi), "m_currentTagId").GetValue(ui) == id, "Homestead category actually selected");
            CheckTabAccess(ui, top, id);
            SetPlacement("DedicatedTab");
            yield return null;
            yield return null;
            Check(tabs[top].gameObject.activeSelf && !Row() &&
                (int)AccessTools.Field(typeof(BuildUi), "m_currentTagId").GetValue(ui) == -1,
                "live return to dedicated tab clears the selected category");
            CheckTabAccess(ui, top);
            SetPlacement("CategoryFilter");
            yield return null;
            Equip("Hoe");
            ui.OpenBuildMenu();
            Check(!Row() && !tabs[top].gameObject.activeSelf, "Hoe has neither Homestead surface");
        }
        finally { SetPlacement("DedicatedTab"); }
    }
}
