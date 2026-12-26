using System;
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Homestead;

internal sealed partial class ZoneBlueprintPlanAnchor
{
    private static MaterialHover? _materialHover;

    internal static void ResetMaterialHover()
    {
        if (_materialHover)
        {
            _materialHover!.gameObject.SetActive(false);
            Destroy(_materialHover.gameObject);
        }
        _materialHover = null;
    }

    // GetHoverText also runs outside the HUD. Only present the chest actually under the crosshair.
    [HarmonyPatch(typeof(Hud), "UpdateCrosshair", typeof(Player), typeof(float))]
    private static class MaterialHoverPatch
    {
        private static void Postfix(Hud __instance, Player player)
        {
            int rows = BlueprintConfig.MaterialIconRows;
            if (rows == 0 || ActiveAnchors.Count == 0 || !player) return;
            var target = player.GetHoverObject();
            if (!target || target.GetComponentInParent<Hoverable>() is not Container container ||
                !container.TryGetComponent(out ZoneBlueprintPlanAnchor anchor) ||
                anchor._plan == null || anchor._planMismatch || !anchor._nview || !anchor._nview!.IsValid()) return;

            // Hud.Update can run before InventoryGui.Update. Avoid reactivating the HUD between preview frames.
            if (anchor._inventoryPreviewFrame >= Time.frameCount - 1) return;

            var label = __instance.m_hoverName;
            if (!label || !label.isActiveAndEnabled || string.IsNullOrEmpty(label.text) ||
                !__instance.m_crosshair || !__instance.m_crosshair.gameObject.activeInHierarchy ||
                !__instance.IsVisible() || Hud.IsUserHidden() || player.IsDead() || player.IsTeleporting() ||
                player.InCutscene() || HomesteadUi.InputBlocked || HomesteadInputBlockers.IsCommonGameplayInputBlocked() ||
                StoreGui.IsVisible() || (TextViewer.instance && TextViewer.instance.IsVisible())) return;

            if (!_materialHover || _materialHover!.Label != label)
            {
                ResetMaterialHover();
                var root = new GameObject("HomesteadBlueprintMaterials", typeof(RectTransform));
                root.layer = label.gameObject.layer;
                root.transform.SetParent(label.rectTransform, false);
                _materialHover = root.AddComponent<MaterialHover>();
                _materialHover.Label = label;
            }
            _materialHover!.Show(anchor, rows);
        }
    }

    private sealed class MaterialHover : MonoBehaviour
    {
        private const int Columns = 5;
        private const float Width = 86f, Height = 88f, IconSize = 60f;
        private readonly List<(ZoneBlueprintRequirement Cost, int Stored)> _missing = [];
        private readonly List<(Image Icon, TextMeshProUGUI Amount)> _cells = [];
        private List<ZoneBlueprintRequirement>? _requirements;
        private uint _revision;
        private string _language = "";
        private int _rows, _frame = -1;
        private Vector2 _size;
        internal TextMeshProUGUI Label = null!;

        internal void Show(ZoneBlueprintPlanAnchor anchor, int rows)
        {
            // Each anchor replaces its requirements on progress. Deposits and withdrawals
            // change the ZDO revision even when the cumulative total stays the same.
            var chest = anchor._nview!.GetZDO();
            if (_requirements != anchor._requirements || _revision != chest.DataRevision ||
                _rows != rows || _language != HomesteadLocalization.CurrentLanguage)
            {
                Refresh(anchor, rows * Columns);
                _requirements = anchor._requirements;
                _revision = chest.DataRevision;
                _rows = rows;
                _language = HomesteadLocalization.CurrentLanguage;
            }
            if (_missing.Count == 0) return;
            _frame = Time.frameCount;
            if (!gameObject.activeSelf) gameObject.SetActive(true);
        }

        private void Refresh(ZoneBlueprintPlanAnchor anchor, int limit)
        {
            // The compact HUD only lists shortages. The chest also shows funded materials.
            _missing.Clear();
            foreach (var cost in anchor._requirements)
            {
                int stored = Math.Max(0, anchor.GetDeposited(cost.ItemName));
                if (stored < cost.Amount) _missing.Add((cost, stored));
            }
            _missing.Sort(static (a, b) => CompareMaterials(a.Cost, a.Stored, b.Cost, b.Stored));

            int count = Math.Min(limit, _missing.Count);
            for (int i = 0; i < count; i++)
            {
                if (i == _cells.Count) CreateCell(i);
                var (icon, amount) = _cells[i];
                var (cost, stored) = _missing[i];
                var prefab = FindPrefab(cost.PrefabName);
                var drop = prefab ? prefab!.GetComponent<ItemDrop>() : null;
                var sprite = drop && drop!.m_itemData?.m_shared?.m_icons is { Length: > 0 }
                    ? drop.m_itemData.GetIcon() : null;
                icon.gameObject.SetActive(true);
                icon.sprite = sprite;
                icon.enabled = sprite;
                amount.rectTransform.anchoredPosition = new Vector2(0, sprite ? -IconSize : -IconSize / 2f);
                string color = stored == 0 ? "#FF8170" : "#FFDA62";
                string ratio = $"<color={color}>{stored}</color>/{cost.Amount}";
                amount.text = sprite ? ratio : Localization.instance.Localize(cost.DisplayName) + "\n" + ratio;
            }
            for (int i = count; i < _cells.Count; i++) _cells[i].Icon.gameObject.SetActive(false);

            int lines = (count + Columns - 1) / Columns;
            _size = new Vector2(Math.Min(Columns, count) * Width, lines * Height);
        }

        private void CreateCell(int index)
        {
            var icon = new GameObject("Material" + index, typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            icon.gameObject.layer = gameObject.layer;
            icon.raycastTarget = false;
            icon.preserveAspect = true;
            var rect = icon.rectTransform;
            rect.SetParent(transform, false);
            rect.pivot = new Vector2(.5f, 1f);
            rect.sizeDelta = new Vector2(IconSize, IconSize);
            rect.localPosition = new Vector3((index % Columns + .5f) * Width, -(index / Columns) * Height, 0);

            // Assign the HUD font before TMP wakes up and looks for its default font.
            var amount = new GameObject("Amount", typeof(RectTransform));
            amount.SetActive(false);
            amount.layer = gameObject.layer;
            var label = (RectTransform)amount.transform;
            label.SetParent(rect, false);
            label.anchorMin = label.anchorMax = label.pivot = new Vector2(.5f, 1f);
            label.sizeDelta = new Vector2(Width - 4f, 24f);
            var text = amount.AddComponent<TextMeshProUGUI>();
            text.font = Label.font;
            text.fontSharedMaterial = Label.fontSharedMaterial;
            text.alignment = TextAlignmentOptions.Center;
            text.raycastTarget = false;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.enableAutoSizing = true;
            text.fontSizeMin = 8;
            text.fontSizeMax = 18;
            amount.SetActive(true);
            _cells.Add((icon, text));
        }

        private void LateUpdate()
        {
            if (_frame != Time.frameCount || !Label || !Label.canvas || string.IsNullOrEmpty(Label.text))
            {
                gameObject.SetActive(false);
                return;
            }
            // The last line can move with language, key hints, wrapping or other HUD mods.
            if (Label.havePropertiesChanged) Label.ForceMeshUpdate();
            var origin = Label.textBounds.min;
            origin.y -= 8f;
            origin.z = 0;
            var canvas = (RectTransform)Label.canvas.rootCanvas.transform;
            var corner = Label.rectTransform.InverseTransformPoint(canvas.TransformPoint(
                new Vector3(canvas.rect.xMax, canvas.rect.yMin, 0)));
            float scale = Mathf.Min(BlueprintConfig.MaterialIconScale,
                Mathf.Min((corner.x - origin.x - 6f) / _size.x, (origin.y - corner.y - 6f) / _size.y));
            if (!(scale > 0) || float.IsInfinity(scale))
            {
                gameObject.SetActive(false);
                return;
            }
            transform.localPosition = origin;
            transform.localScale = Vector3.one * scale;
        }
    }
}
