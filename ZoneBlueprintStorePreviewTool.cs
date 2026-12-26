using UnityEngine;

namespace Homestead;

// The store preview is local and carries no inventory or placement action.
internal sealed class ZoneBlueprintStorePreviewTool : MonoBehaviour
{
    private const float MaxPreviewDistance = 128f;
    private static ZoneBlueprintStorePreviewTool? _instance;
    internal static bool IsActive => _instance && _instance!._previewRoot;

    private readonly ZoneBlueprintSnapResolver _snapResolver = new();
    private ZoneBlueprintFile? _blueprint;
    private GameObject? _previewRoot;
    private float _yaw, _heightOffset;
    private Vector3 _horizontalOffset;

    public static void Activate(string name, ZoneBlueprintFile blueprint)
    {
        ZoneBlueprintPlacementTool.Deactivate();
        DeactivateActive();
        if (!_instance)
        {
            GameObject root = new("HomesteadBlueprintStorePreviewTool");
            DontDestroyOnLoad(root);
            _instance = root.AddComponent<ZoneBlueprintStorePreviewTool>();
        }
        _instance!._blueprint = blueprint;
        _instance._previewRoot = ZoneBlueprintPlanPreview.CreateStorePreview(blueprint, $"HomesteadStorePreview_{name}");
        _instance._previewRoot.transform.SetParent(_instance.transform, false);
    }

    public static void DeactivateActive()
    {
        ZoneBlueprintStore.CancelPendingPreview();
        if (_instance) _instance!.ClearPreview();
    }

    public static void ResetForWorldSession() => DeactivateActive();

    private void Update()
    {
        if (!_previewRoot || _blueprint == null) return;
        Player player = Player.m_localPlayer;
        if (!player || !GeneralConfig.CanUseTab || !ZonePlacementInput.IsHoldingBuildTool(player) || Hud.IsPieceSelectionVisible())
        {
            ClearPreview();
            return;
        }
        if (Input.GetKeyDown(KeyCode.Escape) || BlueprintConfig.IsStoreBackHotkeyDown())
        {
            ClearPreview();
            ZoneBlueprintStoreTradeUi.ReturnFromPreview();
            return;
        }

        if (!ZoneAreaToolShared.ShouldBlockInput())
        {
            ZonePlacementInput.ApplyYawScroll(ref _yaw);
            ZonePlacementInput.ApplyOffset(ref _horizontalOffset, ref _heightOffset);
        }
        TryGetAimPoint(player, out Vector3 point, out Piece? targetPiece, out Vector3 rawHitPoint);
        Quaternion rotation = Quaternion.Euler(0f, _yaw, 0f);
        Vector3 anchor = ZoneGridSnap.SnapPosition(point + ZonePlacementOffset.ToWorldOffset(rotation, _horizontalOffset, _heightOffset));
        if (_snapResolver.TryResolve(player, _blueprint, rotation, anchor, targetPiece, rawHitPoint, out Vector3 snapped))
            anchor = snapped;
        _previewRoot!.transform.SetPositionAndRotation(anchor, rotation);
        ZoneAreaToolStatusHud.ShowBlueprint(_yaw, _horizontalOffset, _heightOffset);
    }

    private void OnDestroy()
    {
        ClearPreview();
        if (_instance == this) _instance = null;
    }

    private void ClearPreview()
    {
        if (_blueprint == null && !_previewRoot) return;
        if (_previewRoot) Destroy(_previewRoot);
        _previewRoot = null;
        _blueprint = null;
        _yaw = _heightOffset = 0f;
        _horizontalOffset = Vector3.zero;
        _snapResolver.Reset();
        ZoneAreaToolStatusHud.Hide();
    }

    private static bool TryGetAimPoint(Player player, out Vector3 point, out Piece? targetPiece, out Vector3 rawHitPoint)
    {
        Camera camera = Utils.GetMainCamera();
        if (camera != null)
        {
            Ray ray = camera.ScreenPointToRay(new Vector3(Screen.width * 0.5f, Screen.height * 0.5f));
            if (Physics.Raycast(ray, out RaycastHit hit, MaxPreviewDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                rawHitPoint = hit.point;
                targetPiece = hit.collider != null ? hit.collider.GetComponentInParent<Piece>() : null;
                point = rawHitPoint;
                point.y = HomesteadTerrainSupport.SampleGroundY(point.x, point.z, point.y);

                return true;
            }
        }

        point = player.transform.position + player.transform.forward * 8f;
        rawHitPoint = point;
        targetPiece = null;
        return true;
    }

}
