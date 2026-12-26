using System;
using System.Collections.Generic;
using BepInEx.Logging;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Homestead;

internal sealed class ZoneBlueprintPlacementTool : MonoBehaviour
{
    private const float MaxPlacementDistance = 128f;

    private static ManualLogSource? _logger;
    private static ZoneBlueprintPlacementTool? _instance;

    private readonly ZoneBlueprintSnapResolver _snapResolver = new();
    private string _blueprintName = "";
    private ZoneBlueprintFile? _blueprint;
    private GameObject? _previewRoot;
    private GameObject? _chestPreviewRoot;
    private List<Vector3>? _chestPoints;
    private (ZNetScene? Scene, ObjectDB? Db, int Prefabs, int Items) _chestSources;
    private Quaternion _cachedAnchorRotation;
    private Quaternion _cachedChestRotation;
    private Vector3? _chestOffset;
    private bool _active;
    private int _suppressInputFrames;
    private Vector3 _anchor;
    private Quaternion _anchorRotation = Quaternion.identity;
    private Quaternion _chestRotation = Quaternion.identity;
    private float _placementYaw;
    private float _heightOffset;
    private Vector3 _horizontalOffset;

    public static void Initialize(ManualLogSource logger)
    {
        _logger = logger;
        EnsureInstance();
    }

    public static void Activate(Player player, string blueprintName)
    {
        ZoneBlueprintStorePreviewTool.DeactivateActive();
        EnsureInstance();
        _instance?.ActivateInternal(player, blueprintName);
    }

    public static void Deactivate()
    {
        _instance?.DeactivateInternal();
    }

    public static bool IsActive => _instance?._active == true;

    private static void EnsureInstance()
    {
        if (_instance != null && _instance)
        {
            return;
        }

        GameObject root = new("HomesteadBlueprintPlacementTool");
        DontDestroyOnLoad(root);
        _instance = root.AddComponent<ZoneBlueprintPlacementTool>();
    }

    private void ActivateInternal(Player player, string blueprintName)
    {
        if (_active && string.Equals(_blueprintName, blueprintName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        ClearPreview();
        _active = true;
        _blueprintName = blueprintName;
        _suppressInputFrames = 2;
        _placementYaw = 0f;
        _chestRotation = GetAimYawRotation(player);
        _heightOffset = 0f;
        _horizontalOffset = Vector3.zero;
        _snapResolver.Reset();

        if (!ZoneBlueprintCommands.TryLoadBlueprint(blueprintName, out ZoneBlueprintFile blueprint))
        {
            Message(player, HomesteadLocalization.Format("hs_blueprint_load_failed_plain", blueprintName));
            DeactivateInternal();
            return;
        }

        _blueprint = blueprint;
        _previewRoot = ZoneBlueprintPlanPreview.CreatePlacementPreview(blueprint, $"HomesteadBlueprintPreview_{blueprintName}");
        _previewRoot.transform.SetParent(transform, false);
        _chestPreviewRoot = ZoneBlueprintPlanChestPrefab.CreatePreview();
        _chestPreviewRoot?.transform.SetParent(transform, false);
    }

    private void DeactivateInternal()
    {
        _active = false;
        _blueprintName = "";
        _blueprint = null;
        _heightOffset = 0f;
        _horizontalOffset = Vector3.zero;
        _snapResolver.Reset();
        ZoneAreaToolStatusHud.Hide();
        ClearPreview();
    }

    private void Update()
    {
        if (!_active)
        {
            return;
        }

        Player player = Player.m_localPlayer;
        if (player == null || !ZonePlacementInput.IsHoldingBuildTool(player))
        {
            DeactivateInternal();
            return;
        }

        if (!TryGetAimPoint(player, out Vector3 aimPoint, out Piece? targetPiece, out Vector3 rawHitPoint))
        {
            SetPreviewVisible(false);
            ZoneAreaToolStatusHud.Hide();
            return;
        }

        _chestRotation = GetAimYawRotation(player);

        if (ShouldBlockInput())
        {
            _suppressInputFrames = Math.Max(_suppressInputFrames, 2);
            UpdateAnchor(player, aimPoint, targetPiece, rawHitPoint);
            UpdatePreviewTransform();
            UpdateStatusHud();
            return;
        }

        if (_suppressInputFrames > 0)
        {
            _suppressInputFrames--;
            UpdateAnchor(player, aimPoint, targetPiece, rawHitPoint);
            UpdatePreviewTransform();
            UpdateStatusHud();
            return;
        }

        if (Input.GetKeyDown(KeyCode.Escape))
        {
            ResetOffsets();
        }

        ZonePlacementInput.ApplyYawScroll(ref _placementYaw);
        ZonePlacementInput.ApplyOffset(ref _horizontalOffset, ref _heightOffset);

        UpdateAnchor(player, aimPoint, targetPiece, rawHitPoint);
        UpdatePreviewTransform();
        UpdateStatusHud();

        if (Input.GetMouseButtonDown(0))
        {
            Place(player);
        }
    }

    private void UpdateAnchor(Player player, Vector3 aimPoint, Piece? targetPiece, Vector3 rawHitPoint)
    {
        _anchorRotation = Quaternion.Euler(0f, _placementYaw, 0f);
        _anchor = GetAdjustedAnchor(aimPoint, _anchorRotation);
        TryApplyNativeSnap(player, targetPiece, rawHitPoint);
    }

    private void UpdateStatusHud()
    {
        ZoneAreaToolStatusHud.ShowBlueprint(_placementYaw, _horizontalOffset, _heightOffset);
    }

    private void OnDestroy()
    {
        ClearPreview();
        if (_instance == this)
        {
            _instance = null;
        }
    }

    private void Place(Player player)
    {
        if (_blueprint == null || string.IsNullOrWhiteSpace(_blueprintName))
        {
            return;
        }

        HomesteadCommandResult result = ZoneBlueprintCommands.PlaceBlueprintPlanAt(_blueprintName, player, _anchor, _anchorRotation, _chestRotation);
        Message(player, result.Message, result.Success ? MessageHud.MessageType.TopLeft : MessageHud.MessageType.Center);
    }

    private void UpdatePreviewTransform()
    {
        if (_previewRoot == null)
        {
            return;
        }

        _previewRoot.SetActive(true);
        _previewRoot.transform.position = _anchor;
        _previewRoot.transform.rotation = _anchorRotation;

        if (_blueprint != null)
        {
            if (_chestPreviewRoot == null)
            {
                _chestPreviewRoot = ZoneBlueprintPlanChestPrefab.CreatePreview();
                _chestPreviewRoot?.transform.SetParent(transform, false);
            }

            if (_chestPreviewRoot != null)
            {
                _chestPreviewRoot.SetActive(true);
                _chestPreviewRoot.transform.position = GetPreviewChestPosition(_blueprint);
                _chestPreviewRoot.transform.rotation = _chestRotation;
            }
        }
    }

    private Vector3 GetPreviewChestPosition(ZoneBlueprintFile blueprint)
    {
        // Cache only the held selection. Placement and the server still validate every entry independently.
        var scene = ZNetScene.instance;
        var db = ObjectDB.instance;
        var sources = (scene, db, HomesteadPrefabs.RegisteredCount(scene), db?.m_items?.Count ?? 0);
        bool rebuild = _chestPoints == null || !_chestSources.Equals(sources);
        if (rebuild)
        {
            _chestPoints = ZoneBlueprintCommands.GetPreviewChestPoints(blueprint);
            _chestSources = sources;
        }
        if (rebuild || !_anchorRotation.Equals(_cachedAnchorRotation) || !_chestRotation.Equals(_cachedChestRotation))
        {
            _chestOffset = ZoneBlueprintCommands.GetPlanChestOffset(blueprint, _anchorRotation, _chestRotation, _chestPoints);
            _cachedAnchorRotation = _anchorRotation;
            _cachedChestRotation = _chestRotation;
        }
        // Terrain can change even when the anchor and both rotations stay fixed.
        return ZoneBlueprintCommands.ResolvePlanChestPosition(_anchor, _chestOffset);
    }

    private void SetPreviewVisible(bool visible)
    {
        if (_previewRoot != null)
        {
            _previewRoot.SetActive(visible);
        }

        if (_chestPreviewRoot != null)
        {
            _chestPreviewRoot.SetActive(visible);
        }
    }

    private void ClearPreview()
    {
        _chestPoints = null;
        _chestSources = default;
        _chestOffset = null;
        if (_previewRoot != null)
        {
            Object.Destroy(_previewRoot);
            _previewRoot = null;
        }

        if (_chestPreviewRoot != null)
        {
            Object.Destroy(_chestPreviewRoot);
            _chestPreviewRoot = null;
        }
    }

    private static bool TryGetAimPoint(Player player, out Vector3 point, out Piece? targetPiece, out Vector3 rawHitPoint)
    {
        Camera camera = Utils.GetMainCamera();
        if (camera != null)
        {
            Ray ray = camera.ScreenPointToRay(new Vector3(Screen.width * 0.5f, Screen.height * 0.5f));
            if (Physics.Raycast(ray, out RaycastHit hit, MaxPlacementDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                rawHitPoint = hit.point;
                targetPiece = hit.collider != null ? hit.collider.GetComponentInParent<Piece>() : null;
                point = rawHitPoint;
                point.y = HomesteadTerrainSupport.SampleGroundY(point.x, point.z, point.y);
                return true;
            }
        }

        point = player.transform.position + player.transform.forward * 8f;
        point.y = HomesteadTerrainSupport.SampleGroundY(point.x, point.z, player.transform.position.y);
        rawHitPoint = point;
        targetPiece = null;
        return true;
    }

    private void TryApplyNativeSnap(Player player, Piece? targetPiece, Vector3 rawHitPoint)
    {
        if (_blueprint != null &&
            _snapResolver.TryResolve(player, _blueprint, _anchorRotation, _anchor, targetPiece, rawHitPoint, out Vector3 snappedAnchor))
        {
            // Native piece snapping is deliberately the final placement step.
            // Reapplying the grid here would move the saved snap point away from
            // the target piece's exact snap point.
            _anchor = snappedAnchor;
        }
    }

    private Vector3 GetAdjustedAnchor(Vector3 aimPoint, Quaternion rotation)
    {
        Vector3 adjusted = aimPoint + ZonePlacementOffset.ToWorldOffset(rotation, _horizontalOffset, _heightOffset);
        return ZoneGridSnap.SnapPosition(adjusted);
    }

    private void ResetOffsets()
    {
        _heightOffset = 0f;
        _horizontalOffset = Vector3.zero;
    }

    private static Quaternion GetYawRotation(Quaternion rotation)
    {
        return Quaternion.Euler(0f, rotation.eulerAngles.y, 0f);
    }

    private static Quaternion GetAimYawRotation(Player player)
    {
        Camera camera = Utils.GetMainCamera();
        if (camera != null)
        {
            Vector3 forward = camera.transform.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude > 0.0001f)
            {
                return Quaternion.LookRotation(forward.normalized, Vector3.up);
            }
        }

        return GetYawRotation(player.transform.rotation);
    }

    private static bool ShouldBlockInput()
    {
        return ZoneAreaToolShared.ShouldBlockInput();
    }

    private static void Message(Player player, string message)
    {
        Message(player, message, MessageHud.MessageType.TopLeft);
    }

    private static void Message(Player player, string message, MessageHud.MessageType type)
    {
        _logger?.LogInfo(message);
        player.Message(type, message);
    }
}
