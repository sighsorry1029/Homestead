using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Homestead;

internal static class ZoneBlueprintHammerTable
{
    private static readonly List<PieceTable> TempPieceTables = [];
    private static bool? _lastAccess;
    private static bool _lastUseCategory;
    // Native usage IDs are array indices. Keep the virtual row outside those and the built-in -1/-10 actions.
    private const int HomesteadTagId = -0x48534D;
    private static BuildUi? _buildUi;
    private static Func<bool>? _seneaLBuildMenuActive;
    private static readonly AccessTools.FieldRef<Player, GameObject> PlacementGhost = AccessTools.FieldRefAccess<Player, GameObject>("m_placementGhost");

    // Bind after plugin startup, once per BuildUi. SeneaL checks this same live flag in its BuildUi patches.
    private static void BindSeneaLBuildMenu()
    {
        _seneaLBuildMenuActive = null;
        if (!Chainloader.PluginInfos.TryGetValue("seneaL.valheim.ui", out var plugin) || !plugin?.Instance) return;
        try
        {
            var prefs = plugin.Instance.GetType().Assembly.GetType("SeneaLUI.Core.Prefs");
            var menu = prefs?.GetField("BuildMenu", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            var getter = menu?.GetType().GetProperty("Active", BindingFlags.Public | BindingFlags.Instance)?.GetMethod;
            if (getter == null || getter.ReturnType != typeof(bool) || getter.GetParameters().Length != 0)
                throw new MissingMemberException("SeneaLUI.Core.Prefs.BuildMenu.Active");
            _seneaLBuildMenuActive = (Func<bool>)getter.CreateDelegate(typeof(Func<bool>), menu);
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning($"Cannot detect SeneaL build menu. Using Hammer Menu Placement. {ex.Message}");
        }
    }

    private static bool UseHammerCategory
    {
        get
        {
            if (ClientConfig.PreferHammerCategory) return true;
            try { return _seneaLBuildMenuActive?.Invoke() == true; }
            catch (Exception ex)
            {
                _seneaLBuildMenuActive = null;
                HomesteadPlugin.HomesteadLogger.LogWarning($"SeneaL build menu check failed. Using Hammer Menu Placement. {ex.Message}");
                return false;
            }
        }
    }

    internal static void UpdateAccess()
    {
        bool allowed = GeneralConfig.CanUseTab;
        bool useCategory = UseHammerCategory;
        if (_lastAccess == allowed && _lastUseCategory == useCategory) return;
        _lastUseCategory = useCategory;
        _lastAccess = allowed;
        if (!allowed)
        {
            ZoneBlueprintSaveTool.Deactivate();
            ZoneAreaDismantleTool.Deactivate();
            ZoneBlueprintSnapPointTool.Deactivate();
            ZoneBlueprintPlacementTool.Deactivate();
            ZoneBlueprintStorePreviewTool.DeactivateActive();
            Player? player = Player.m_localPlayer;
            PieceTable? table = player?.GetBuildTool();
            if (player != null && table?.GetSelectedPiece()?.GetComponent<ZoneBlueprintSaveToolMarker>() != null)
            {
                table.SetCategory(Piece.PieceCategory.Misc);
                table.SetSelected(Vector2Int.zero);
                if (PlacementGhost(player)) UnityEngine.Object.Destroy(PlacementGhost(player));
                PlacementGhost(player) = null!;
            }
        }
        if (_buildUi) BuildUiPatch.RefreshAccess(_buildUi, refreshCategories: true);
    }

    internal static Piece.PieceCategory AllocateCategory()
    {
        int next = (int)Piece.PieceCategory.Max + 1;
        // One discovery at registration, not a per-frame Resources scan.
        foreach (PieceTable table in Resources.FindObjectsOfTypeAll<PieceTable>())
        {
            foreach (Piece.PieceCategory category in table.m_categories) next = Math.Max(next, (int)category + 1);
            foreach (GameObject go in table.m_pieces)
                if (go && go.TryGetComponent<Piece>(out var piece)) next = Math.Max(next, (int)piece.m_category + 1);
        }
        if (next > 512) throw new InvalidOperationException("Unexpected build category range.");
        return (Piece.PieceCategory)next;
    }

    private sealed class HomesteadPieceList : IPieceList
    {
        public string DisplayName => "Homestead";
        // BuildUi also uses this flag to retain its special repair button.
        public bool ShowTags => true;
        public bool CanCustomizeTags => false;
        public int TagCount => 0;
        public int TagSeparatorIndex => -1;
        public string GetTagDisplayName(int index) => "";
        public int GetTagIdByIndex(int index) => -1;
        public void UpdateAvailableTags(PieceTable pieceTable) { }
        public void GetAvailablePiecesWithTag(int tagId, PieceTable table, IList<Piece> result)
        {
            if (!UseHammerCategory) AddHomesteadPieces(table, result);
        }
    }

    private static void AddHomesteadPieces(PieceTable table, IList<Piece> result)
    {
        if (!GeneralConfig.CanUseTab || !table || !LooksLike(table)) return;
        // The table owns the menu order, including tools before saved blueprints.
        foreach (GameObject go in table.m_pieces)
            if (go && go.TryGetComponent<Piece>(out var piece) && table.m_availablePieces.Contains(piece) &&
                (piece.GetComponent<ZoneBlueprintSaveToolMarker>() || piece.m_repairPiece)) result.Add(piece);
    }

    [HarmonyPatch(typeof(ByUsagePieceList))]
    private static class CategoryFilterPatch
    {
        [HarmonyPostfix, HarmonyPatch(nameof(ByUsagePieceList.UpdateAvailableTags)), HarmonyAfter("com.jotunn.jotunn")]
        private static void AddRow(PieceTable pieceTable, List<int> ___m_availableTags)
        {
            if (UseHammerCategory && GeneralConfig.CanUseTab && pieceTable && LooksLike(pieceTable) &&
                !___m_availableTags.Contains(HomesteadTagId))
                ___m_availableTags.Add(HomesteadTagId);
        }

        [HarmonyPrefix, HarmonyPatch(nameof(ByUsagePieceList.GetTagDisplayName))]
        private static bool GetRowName(int index, List<int> ___m_availableTags, ref string __result)
        {
            if ((uint)index >= (uint)___m_availableTags.Count || ___m_availableTags[index] != HomesteadTagId) return true;
            __result = "$hs_hammer_category";
            return false;
        }

        [HarmonyPrefix, HarmonyPatch(nameof(ByUsagePieceList.GetTagById))]
        private static bool GetUsage(int id, ref Piece.UsageTagFlags __result)
        {
            if (id != HomesteadTagId) return true;
            __result = 0;
            return false;
        }

        [HarmonyPrefix, HarmonyPatch(nameof(ByUsagePieceList.GetAvailablePiecesWithTag))]
        private static bool GetRowPieces(int tagId, PieceTable pieceTable, IList<Piece> resultOut)
        {
            if (tagId != HomesteadTagId) return true;
            if (UseHammerCategory) AddHomesteadPieces(pieceTable, resultOut);
            return false;
        }
    }

    [HarmonyPatch]
    private static class NativePieceListFilterPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ByUsagePieceList), nameof(ByUsagePieceList.GetAvailablePiecesWithTag));
            yield return AccessTools.Method(typeof(ByMaterialPieceList), nameof(ByMaterialPieceList.GetAvailablePiecesWithTag));
            yield return AccessTools.Method(typeof(RecentPieceList), nameof(RecentPieceList.GetAvailablePiecesWithTag));
            yield return AccessTools.Method(typeof(FavoritePieceList), nameof(FavoritePieceList.GetAvailablePiecesWithTag));
        }

        [HarmonyAfter("com.jotunn.jotunn")]
        private static void Postfix(IPieceList __instance, int __0, IList<Piece> resultOut)
        {
            if (__instance is ByUsagePieceList && __0 == HomesteadTagId) return;
            for (int i = resultOut.Count - 1; i >= 0; i--)
            {
                ZoneBlueprintSaveToolMarker? marker = resultOut[i]
                    ? resultOut[i].GetComponent<ZoneBlueprintSaveToolMarker>()
                    : null;
                if (marker != null)
                {
                    resultOut.RemoveAt(i);
                }
            }
        }
    }

    private static PieceTable? _sellingWith;
    private static int _sellList, _sellTag;
    private static GameObject? _sellHint;

    internal static void StartSelling()
    {
        Player? player = Player.m_localPlayer;
        PieceTable? tool = player ? player.GetBuildTool() : null;
        BuildUi? ui = Hud.instance ? Hud.instance.m_buildUi : null;
        if (!GeneralConfig.CanUseTab || !player || !player.InPlaceMode() || !tool || !LooksLike(tool) || !ui ||
            !HomesteadUi.CustomGUIFront) return;

        ZoneBlueprintStoreUi.Close();
        ui.OpenBuildMenu();
        if (!BuildUiPatch.SelectHomestead(ui))
        {
            Hud.CloseBuildUi();
            ZoneBlueprintStore.Open();
            ZoneBlueprintStoreVisuals.Message(HomesteadLocalization.Text("hs_store_grid_unavailable"), MessageHud.MessageType.Center);
            return;
        }

        _sellingWith = tool;
        HomesteadUi gui = HomesteadUi.Instance;
        _sellHint = gui.CreateText(HomesteadLocalization.Text("hs_store_select_to_sell"),
            HomesteadUi.CustomGUIFront.transform, new Vector2(.5f, 1f), new Vector2(.5f, 1f),
            new Vector2(-64f, -25f), gui.AveriaSerifBold, 20, gui.ValheimYellow, true, Color.black, 454f, 40f, false);
        var label = _sellHint.GetComponent<Text>();
        label.alignment = TextAnchor.MiddleCenter;
        label.resizeTextForBestFit = true;
        label.resizeTextMaxSize = 20;
        label.resizeTextMinSize = 13;
        gui.CreateButton(HomesteadLocalization.Text("hs_store_cancel"), _sellHint.transform, new Vector2(1, .5f),
            new Vector2(1, .5f), new Vector2(58, 0), 106, 32).GetComponent<Button>().onClick.AddListener(CancelSelling);
    }

    private static void CancelSelling()
    {
        if (!_sellingWith) return;
        StopSelling();
        if (Hud.instance && Hud.instance.m_buildUi && Hud.instance.m_buildUi.gameObject.activeSelf) Hud.CloseBuildUi();
        if (GeneralConfig.CanUseTab) ZoneBlueprintStore.Open();
    }

    internal static void StopSelling()
    {
        _sellingWith = null;
        if (_sellHint) UnityEngine.Object.Destroy(_sellHint);
        _sellHint = null;
    }

    internal static void UpdateSelling()
    {
        if (ReferenceEquals(_sellingWith, null)) return;
        Player? player = Player.m_localPlayer;
        if (!_sellingWith || !GeneralConfig.CanUseTab || !player || !player.InPlaceMode() ||
            player.GetBuildTool() != _sellingWith || !Hud.instance)
        {
            StopSelling();
            return;
        }

        BuildUi ui = Hud.instance.m_buildUi;
        if (!ui || !ui.gameObject.activeSelf || Input.GetKeyDown(KeyCode.Escape) || BlueprintConfig.IsStoreBackHotkeyDown())
            CancelSelling();
        else if (!BuildUiPatch.InSellingCategory(ui)) StopSelling();
    }

    internal static void RefreshOpenBlueprintList()
    {
        if (_buildUi && BuildUiPatch.ShowingBlueprints(_buildUi, out int list))
            _buildUi.SelectPieceList(list, refreshOnly: true);
    }

    [HarmonyPatch(typeof(BuildUi))]
    internal static class BuildUiPatch
    {
        private static readonly AccessTools.FieldRef<BuildUi, List<IPieceList>> Lists = AccessTools.FieldRefAccess<BuildUi, List<IPieceList>>("m_pieceLists");
        private static readonly AccessTools.FieldRef<BuildUi, List<Button>> Buttons = AccessTools.FieldRefAccess<BuildUi, List<Button>>("m_tabButtons");
        private static readonly AccessTools.FieldRef<BuildUi, TabHandler> Tabs = AccessTools.FieldRefAccess<BuildUi, TabHandler>("m_tabHandler");
        private static readonly AccessTools.FieldRef<BuildUi, int> CurrentList = AccessTools.FieldRefAccess<BuildUi, int>("m_currentPieceList");
        private static readonly AccessTools.FieldRef<BuildUi, int> CurrentTag = AccessTools.FieldRefAccess<BuildUi, int>("m_currentTagId");
        private static readonly AccessTools.FieldRef<BuildUi, List<BuildUiTagButton>> Rows = AccessTools.FieldRefAccess<BuildUi, List<BuildUiTagButton>>("m_tagButtons");
        private static readonly AccessTools.FieldRef<BuildUi, TMP_InputField> Search = AccessTools.FieldRefAccess<BuildUi, TMP_InputField>("m_searchField");

        internal static bool CanReorder(BuildUi ui, out int list) =>
            ShowingBlueprints(ui, out list) && !_sellingWith && string.IsNullOrEmpty(Search(ui).text);

        internal static bool ShowingBlueprints(BuildUi ui, out int list)
        {
            list = CurrentList(ui);
            if (!GeneralConfig.CanUseTab || !ui.isActiveAndEnabled || (uint)list >= (uint)Lists(ui).Count) return false;
            if (!UseHammerCategory) return Lists(ui)[list] is HomesteadPieceList;
            // DataForge assigns its own row IDs, including the Homestead category.
            if (list != 0) return false;
            foreach (var row in Rows(ui))
                if (row && row.m_tagId == CurrentTag(ui)) return row.m_displayName == "$hs_hammer_category";
            return false;
        }

        internal static bool SelectHomestead(BuildUi ui)
        {
            if (!string.IsNullOrEmpty(Search(ui).text)) Search(ui).text = "";
            _sellList = UseHammerCategory ? 0 : Lists(ui).FindIndex(list => list is HomesteadPieceList);
            if (_sellList < 0) return false;
            ui.SelectPieceList(_sellList);
            if (UseHammerCategory)
            {
                // Use the actual row: a layout mod may remap the tag ID.
                BuildUiTagButton row = Rows(ui).FirstOrDefault(r => r && r.m_displayName == "$hs_hammer_category");
                if (!row) return false;
                _sellTag = row.m_tagId;
                row.GetComponent<Button>().onClick.Invoke();
            }
            return InSellingCategory(ui);
        }

        internal static bool InSellingCategory(BuildUi ui) =>
            CurrentList(ui) == _sellList && (UseHammerCategory
                ? _sellList == 0 && CurrentTag(ui) == _sellTag
                : Lists(ui)[_sellList] is HomesteadPieceList);

        // Both vanilla and SeneaL commit a selection here. Focus changes must never sell a piece.
        [HarmonyPrefix, HarmonyPatch(nameof(BuildUi.OnSelectPiece), typeof(Piece))]
        private static bool SelectForSale(BuildUi __instance, Piece __0)
        {
            if (ReferenceEquals(_sellingWith, null)) return true;
            if (!InSellingCategory(__instance))
            {
                StopSelling();
                return true;
            }

            var marker = __0 ? __0.GetComponent<ZoneBlueprintSaveToolMarker>() : null;
            if (!marker || marker.Kind != ZoneBlueprintToolKind.Blueprint) return false;
            bool valid = GeneralConfig.CanUseTab && _sellingWith && Player.m_localPlayer &&
                         Player.m_localPlayer.GetBuildTool() == _sellingWith && __instance.gameObject.activeSelf;
            StopSelling();
            Hud.CloseBuildUi();
            if (valid) ZoneBlueprintStorePriceInputUi.OpenPublish(marker.BlueprintName);
            return false;
        }

        [HarmonyPostfix, HarmonyPatch("Awake")]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(BuildUi __instance)
        {
            _buildUi = __instance;
            BindSeneaLBuildMenu();
            List<IPieceList> lists = Lists(__instance);
            if (lists.Any(list => list is HomesteadPieceList)) return;
            List<Button> buttons = Buttons(__instance);
            if (buttons.Count == 0) return;
            int index = lists.Count;
            Button button = UnityEngine.Object.Instantiate(buttons[0], buttons[0].transform.parent);
            button.name = "HomesteadTab";
            button.onClick = new Button.ButtonClickedEvent();
            foreach (TMP_Text text in button.GetComponentsInChildren<TMP_Text>(true)) text.text = "Homestead";
            void Select() { if (button.gameObject.activeSelf) __instance.SelectPieceList(index); }
            button.onClick.AddListener(Select);
            lists.Add(new HomesteadPieceList());
            buttons.Add(button);
            UnityEvent select = new();
            select.AddListener(Select);
            Tabs(__instance).m_tabs.Add(new TabHandler.Tab { m_button = button, m_onClick = select });
            RefreshAccess(__instance);
        }

        [HarmonyPostfix, HarmonyPatch(nameof(BuildUi.OpenBuildMenu))]
        private static void AfterOpen(BuildUi __instance)
        {
            RefreshAccess(__instance);
            ZoneBlueprintSaveToolMenu.CheckBlueprintOrder();
        }

        internal static void RefreshAccess(BuildUi __instance, bool refreshCategories = false)
        {
            PieceTable? table = Player.m_localPlayer?.GetBuildTool();
            bool showTab = GeneralConfig.CanUseTab && !UseHammerCategory && table && LooksLike(table);
            int index = Lists(__instance).FindIndex(list => list is HomesteadPieceList);
            if (index < 0) return;
            Button button = Buttons(__instance)[index];
            button.gameObject.SetActive(showTab);
            // TabHandler cycles by button reference even when the GameObject is hidden.
            Tabs(__instance).m_tabs[index].m_button = showTab ? button : null!;
            if (!table || !__instance.gameObject.activeInHierarchy) return;
            int current = CurrentList(__instance);
            if (!showTab && current == index)
                __instance.SelectPieceList(0);
            else if (refreshCategories && current == 0)
                __instance.SelectPieceList(0, refreshOnly: true);
        }
    }

    public static bool LooksLike(PieceTable table)
    {
        if (table.name.IndexOf("hammer", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return true;
        }

        foreach (GameObject piece in table.m_pieces)
        {
            if (piece && Utils.GetPrefabName(piece).Equals("piece_repair", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static void SanitizeLocalPlayerTables(bool removeBlueprintPieces)
    {
        Player? player = Player.m_localPlayer;
        if (player == null)
        {
            return;
        }

        if (player.m_buildPieces != null && LooksLike(player.m_buildPieces))
        {
            Sanitize(player.m_buildPieces, removeBlueprintPieces);
        }

        TempPieceTables.Clear();
        player.m_inventory?.GetAllPieceTables(TempPieceTables);
        foreach (PieceTable table in TempPieceTables)
        {
            if (table != null && LooksLike(table))
            {
                Sanitize(table, removeBlueprintPieces);
            }
        }

        TempPieceTables.Clear();
    }

    public static void Sanitize(PieceTable table, bool removeBlueprintPieces)
    {
        if (table == null)
        {
            return;
        }

        table.m_pieces.RemoveAll(pieceObject => ShouldRemovePieceObject(pieceObject, removeBlueprintPieces));
        table.m_availablePieces.RemoveWhere(piece => ShouldRemoveAvailablePiece(piece, removeBlueprintPieces));
        table.m_enabledPieces.RemoveWhere(piece => ShouldRemoveAvailablePiece(piece, removeBlueprintPieces));
        foreach (List<Piece> availablePieces in HomesteadGameAccess.AvailableByCategory(table))
        {
            availablePieces.RemoveAll(piece => ShouldRemoveAvailablePiece(piece, removeBlueprintPieces));
        }
    }

    public static bool EnsurePiece(PieceTable table, Piece piece, Piece.PieceCategory homesteadCategory, string homesteadLabel)
    {
        if (piece == null || !piece || !piece.gameObject)
        {
            return false;
        }

        bool changed = false;
        if (!table.m_categories.Contains(piece.m_category))
        {
            table.m_categories.Add(piece.m_category);
            changed = true;
        }

        changed |= EnsureCategoryLabels(table, homesteadCategory, homesteadLabel);

        if (!table.m_pieces.Contains(piece.gameObject))
        {
            table.m_pieces.Add(piece.gameObject);
            changed = true;
        }

        return changed;
    }

    public static bool EnsureCategoryLabels(PieceTable table, Piece.PieceCategory homesteadCategory, string homesteadLabel)
    {
        bool changed = false;
        while (table.m_categoryLabels.Count < table.m_categories.Count)
        {
            int labelIndex = table.m_categoryLabels.Count;
            Piece.PieceCategory category = table.m_categories[labelIndex];
            table.m_categoryLabels.Add(category == homesteadCategory ? homesteadLabel : category.ToString());
            changed = true;
        }

        int homesteadIndex = table.m_categories.IndexOf(homesteadCategory);
        if (homesteadIndex >= 0 && homesteadIndex < table.m_categoryLabels.Count)
        {
            if (!string.Equals(table.m_categoryLabels[homesteadIndex], homesteadLabel, StringComparison.Ordinal))
            {
                table.m_categoryLabels[homesteadIndex] = homesteadLabel;
                changed = true;
            }

            changed |= MoveHomesteadCategoryToEnd(table, homesteadIndex, homesteadLabel);
        }

        return changed;
    }

    public static void EnsureAvailableCategorySlots(PieceTable table)
    {
        int requiredSlots = table.m_categories.Count;
        foreach (Piece.PieceCategory category in table.m_categories)
        {
            requiredSlots = Mathf.Max(requiredSlots, (int)category + 1);
        }

        while (HomesteadGameAccess.AvailableByCategory(table).Count < requiredSlots)
        {
            HomesteadGameAccess.AvailableByCategory(table).Add([]);
        }

        if (table.m_selectedPiece.Length < requiredSlots)
        {
            Array.Resize(ref table.m_selectedPiece, requiredSlots);
        }

        if (table.m_lastSelectedPiece.Length < requiredSlots)
        {
            Array.Resize(ref table.m_lastSelectedPiece, requiredSlots);
        }
    }

    public static void EnsurePieceVisible(PieceTable table, Piece piece, Piece.PieceCategory homesteadCategory, string homesteadLabel)
    {
        int categoryListIndex = table.m_categories.IndexOf(piece.m_category);
        if (categoryListIndex < 0)
        {
            if (EnsurePiece(table, piece, homesteadCategory, homesteadLabel))
            {
                EnsureAvailableCategorySlots(table);
            }

            categoryListIndex = table.m_categories.IndexOf(piece.m_category);
            if (categoryListIndex < 0)
            {
                return;
            }
        }

        EnsureAvailableCategorySlots(table);
        table.m_enabledPieces.Add(piece);
        table.m_availablePieces.Add(piece);
        int availableIndex = (int)piece.m_category;
        if (availableIndex < 0 || availableIndex >= HomesteadGameAccess.AvailableByCategory(table).Count)
        {
            return;
        }

        List<Piece> availablePieces = HomesteadGameAccess.AvailableByCategory(table)[availableIndex];
        if (!availablePieces.Contains(piece))
        {
            availablePieces.Add(piece);
        }
    }

    public static void RefreshVisibleSelection(Player player, Piece.PieceCategory homesteadCategory, string homesteadLabel)
    {
        Hud hud = Hud.instance;
        if (hud == null || !hud.m_buildHud.activeSelf)
        {
            return;
        }

        PieceTable table = player.m_buildPieces;
        if (table != null && LooksLike(table))
        {
            EnsureCategoryLabels(table, homesteadCategory, homesteadLabel);
        }

        hud.m_lastPieceCategory = Piece.PieceCategory.Max;
        hud.UpdateBuild(player, forceUpdateAllBuildStatuses: true);
    }

    private static bool ShouldRemovePieceObject(GameObject? pieceObject, bool removeBlueprintPieces)
    {
        if (pieceObject == null || !pieceObject)
        {
            return true;
        }

        Piece? piece;
        try
        {
            piece = pieceObject.GetComponent<Piece>();
        }
        catch
        {
            return true;
        }

        return ShouldRemoveAvailablePiece(piece, removeBlueprintPieces);
    }

    private static bool ShouldRemoveAvailablePiece(Piece? piece, bool removeBlueprintPieces)
    {
        if (piece == null || !piece || piece.gameObject == null || !piece.gameObject)
        {
            return true;
        }

        return removeBlueprintPieces &&
               piece.GetComponent<ZoneBlueprintSaveToolMarker>() is { Kind: ZoneBlueprintToolKind.Blueprint };
    }

    private static bool MoveHomesteadCategoryToEnd(PieceTable table, int homesteadIndex, string homesteadLabel)
    {
        int lastIndex = table.m_categories.Count - 1;
        if (homesteadIndex < 0 || homesteadIndex >= lastIndex)
        {
            return false;
        }

        Piece.PieceCategory category = table.m_categories[homesteadIndex];
        table.m_categories.RemoveAt(homesteadIndex);
        table.m_categories.Add(category);

        if (homesteadIndex < table.m_categoryLabels.Count)
        {
            string label = table.m_categoryLabels[homesteadIndex];
            table.m_categoryLabels.RemoveAt(homesteadIndex);
            table.m_categoryLabels.Add(label);
        }

        int finalIndex = table.m_categories.Count - 1;
        if (finalIndex >= 0 && finalIndex < table.m_categoryLabels.Count)
        {
            table.m_categoryLabels[finalIndex] = homesteadLabel;
        }

        return true;
    }
}
