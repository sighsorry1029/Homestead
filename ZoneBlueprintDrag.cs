using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Homestead;

// BuildUi reuses the same buttons across pieces, tools and tabs, even without disabling them.
[HarmonyPatch(typeof(BuildUiPieceButton), nameof(BuildUiPieceButton.Setup))]
internal sealed class ZoneBlueprintDrag : MonoBehaviour, IInitializePotentialDragHandler,
    IBeginDragHandler, IDragHandler, IEndDragHandler
{
    private BuildUi _ui = null!;
    private Piece _piece = null!;
    private string _name = "";
    private int? _pointerId;
    private Image? _ghost;
    private Image? _line;

    private static void Postfix(BuildUiPieceButton __instance, Piece __0, BuildUi __1)
    {
        var drag = __instance.GetComponent<ZoneBlueprintDrag>();
        if (!__0 || !__0.TryGetComponent<ZoneBlueprintSaveToolMarker>(out var marker) ||
            marker.Kind != ZoneBlueprintToolKind.Blueprint)
        {
            if (drag) drag.enabled = false;
            return;
        }

        if (!drag) drag = __instance.gameObject.AddComponent<ZoneBlueprintDrag>();
        drag.Cancel();
        drag._ui = __1;
        drag._piece = __0;
        drag._name = marker.BlueprintName;
        drag.enabled = true;
    }

    public void OnInitializePotentialDrag(PointerEventData data)
    {
        if (data.button == PointerEventData.InputButton.Left && !ZInput.IsTouchActive() &&
            ZoneBlueprintHammerTable.BuildUiPatch.CanReorder(_ui, out _))
        {
            _pointerId = data.pointerId;
            return;
        }

        // Give the scroll view its original drag sequence during search, sale and touch input.
        data.pointerDrag = ExecuteEvents.GetEventHandler<IDragHandler>(transform.parent.gameObject);
        if (data.pointerDrag) ExecuteEvents.Execute(data.pointerDrag, data, ExecuteEvents.initializePotentialDrag);
    }

    public void OnBeginDrag(PointerEventData data)
    {
        // Unity can deliver a click before EndDrag if the pointer returns to the pressed button.
        data.eligibleForClick = false;
        if (data.pointerId != _pointerId || !_piece || !ZoneBlueprintHammerTable.BuildUiPatch.CanReorder(_ui, out _)) return;

        var canvas = GetComponentInParent<Canvas>().rootCanvas;
        _ghost = CreateImage("HomesteadDragIcon", canvas.transform);
        _ghost.sprite = _piece.m_icon;
        _ghost.preserveAspect = true;
        _ghost.color = new Color(1, 1, 1, .75f);
        _ghost.rectTransform.sizeDelta = ((RectTransform)transform).rect.size * .85f;
        _line = CreateImage("HomesteadInsertion", canvas.transform);
        _line.color = new Color(1f, .78f, .15f);
        OnDrag(data);
    }

    private static Image CreateImage(string name, Transform parent)
    {
        var image = new GameObject(name, typeof(RectTransform), typeof(Image)).GetComponent<Image>();
        image.raycastTarget = false;
        image.rectTransform.SetParent(parent, false);
        return image;
    }

    public void OnDrag(PointerEventData data)
    {
        if (!_ghost || !_line || data.pointerId != _pointerId) return;
        var root = (RectTransform)_ghost.transform.parent;
        if (RectTransformUtility.ScreenPointToWorldPointInRectangle(root, data.position, data.pressEventCamera, out var point))
            _ghost.rectTransform.position = point;

        var target = Target(data, out bool after);
        _line.enabled = target;
        if (!target) return;
        var line = _line.rectTransform;
        float x = after ? 1f : 0f;
        if (line.parent == target.transform && line.anchorMin.x == x) return;
        line.SetParent(target.transform, false);
        line.anchorMin = new Vector2(x, 0);
        line.anchorMax = new Vector2(x, 1);
        line.anchoredPosition = Vector2.zero;
        line.sizeDelta = new Vector2(3, 0);
    }

    private ZoneBlueprintDrag? Target(PointerEventData data, out bool after)
    {
        after = false;
        GameObject hit = data.pointerCurrentRaycast.gameObject;
        var target = hit ? hit.GetComponentInParent<ZoneBlueprintDrag>() : null;
        if (!target && (!hit || transform.parent.IsChildOf(hit.transform) || hit.transform.parent == transform.parent.parent))
            target = InGap(data);
        if (!target || target == this || !target.isActiveAndEnabled || target._ui != _ui ||
            !target._piece || target.transform.parent != transform.parent) return null;
        var rect = (RectTransform)target.transform;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, data.position, data.pressEventCamera, out var local))
            return null;
        after = local.x >= rect.rect.center.x;
        return target;
    }

    // A gap can hit the grid, its viewport or a sibling background (DataForge's panel move surface).
    private ZoneBlueprintDrag? InGap(PointerEventData data)
    {
        var grid = (RectTransform)transform.parent;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(grid, data.position, data.pressEventCamera, out var p) ||
            !grid.rect.Contains(p)) return null;

        var scroll = grid.GetComponentInParent<ScrollRect>();
        if (scroll && scroll.viewport &&
            !RectTransformUtility.RectangleContainsScreenPoint(scroll.viewport, data.position, data.pressEventCamera)) return null;
        RectTransform? left = null;
        for (int i = 0; i < grid.childCount; ++i)
        {
            if (grid.GetChild(i) is not RectTransform cell || !cell.gameObject.activeSelf) continue;
            Vector2 local = p - (Vector2)cell.localPosition;
            var bounds = cell.rect;
            if (local.y < bounds.yMin || local.y > bounds.yMax) continue;
            if (local.x >= bounds.xMax) { left = cell; continue; }
            if (!left || local.x > bounds.xMin) return null;
            var before = left.GetComponent<ZoneBlueprintDrag>();
            var next = cell.GetComponent<ZoneBlueprintDrag>();
            if (before && before.enabled && before != this) return before;
            return next;
        }
        return null;
    }

    public void OnEndDrag(PointerEventData data)
    {
        if (data.pointerId != _pointerId) return;
        bool dragging = _ghost;
        Cancel();
        if (!dragging || !_piece || !_ui || !Player.m_localPlayer ||
            !ZoneBlueprintHammerTable.BuildUiPatch.CanReorder(_ui, out int list)) return;
        var target = Target(data, out bool after);
        PieceTable table = Player.m_localPlayer.GetBuildTool();
        if (target && table && table.m_availablePieces.Contains(_piece) && table.m_availablePieces.Contains(target._piece) &&
            ZoneBlueprintSaveToolMenu.MoveBlueprint(table, _name, target._name, after))
            _ui.SelectPieceList(list, refreshOnly: true);
    }

    private void OnDisable() => Cancel();

    private void Cancel()
    {
        _pointerId = null;
        if (_ghost) Destroy(_ghost.gameObject);
        if (_line) Destroy(_line.gameObject);
        _ghost = _line = null;
    }
}
