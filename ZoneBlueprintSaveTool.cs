using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Homestead;

internal sealed class ZoneBlueprintSaveTool : MonoBehaviour
{
    private const float MinSideLength = 2f;
    private const float SizeStep = 2f;
    private const float PreviewLift = 4f;
    private const int PreviewBuildBatchSize = 64;
    private const int SaveNameMaxLength = 64;
    private const float TargetOverlayRefreshInterval = 0.3f;
    private const float IconRenderIntervalSeconds = 1.25f;
    private const float IconRenderPlacementDelaySeconds = 1f;

    private static ManualLogSource? _logger;
    private static ZoneBlueprintSaveTool? _instance;
    private static float? _lastAreaYaw;

    private readonly List<ZDO> _nearbyTargetZdos = [];
    private readonly List<ZDO> _targetCandidateZdos = [];
    private readonly Queue<string> _iconRenderQueue = new();
    private readonly HashSet<string> _queuedIconRenders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ZoneBlueprintFile> _queuedIconBlueprints = new(StringComparer.OrdinalIgnoreCase);
    private ZoneAreaToolController? _areaTool;
    private GameObject? _selectionPreviewRoot;
    private SaveSelection? _selection;
    private Coroutine? _iconRenderCoroutine;
    private Coroutine? _previewBuildCoroutine;
    private GameObject? _savePanel;
    private InputField? _saveNameInput;
    private Button? _saveButton;
    private Text? _saveCountText;
    private Text? _saveStatusText;
    private string _saveName = "";
    private string _saveStatus = "";
    private bool _saveInputBlocked;
    private int? _previewStartedFrame;
    private bool _submitRequested;
    private bool _savePending;
    private int _accessGeneration;
    private float _selectionPreviewYawOffset;

    public static bool HasSelection => _instance?._selection != null;
    public static bool IsActive => _instance?._areaTool?.Active == true;

    private static float MaxSelectableSide => Mathf.Max(MinSideLength, BlueprintConfig.AreaSaveMaxSide);

    private ZoneAreaToolController AreaTool => _areaTool ??= new ZoneAreaToolController(
        this,
        new ZoneAreaToolController.Options
        {
            MinSide = MinSideLength,
            SizeStep = SizeStep,
            MaxSide = () => MaxSelectableSide,
            DefaultWidth = () => BlueprintConfig.AreaSaveDefaultWidth,
            DefaultDepth = () => BlueprintConfig.AreaSaveDefaultDepth,
            Color = () => BlueprintConfig.AreaSaveBoundaryColor,
            RangeLineName = "HomesteadBlueprintRadius",
            TargetOverlayRefreshInterval = TargetOverlayRefreshInterval,
            GetSavedYaw = () => _lastAreaYaw,
            SetSavedYaw = yaw => _lastAreaYaw = yaw,
            IsLocked = () => _selection != null,
            GetEffectiveYaw = yaw => _selection == null
                ? yaw
                : ZoneAreaSelection.NormalizeYaw(yaw + _selectionPreviewYawOffset),
            OnLockedScroll = scroll =>
            {
                float deltaYaw = scroll > 0f ? PlacementControlConfig.RotationStep : -PlacementControlConfig.RotationStep;
                _selectionPreviewYawOffset = ZoneAreaSelection.NormalizeYaw(_selectionPreviewYawOffset + deltaYaw);
            },
            OnFrame = _ => UpdateSelectionPreview(),
            ShouldBlockToolInput = () => _selection != null && !_previewStartedFrame.HasValue,
            FindCandidates = FindSaveBoundaryPreviewCandidates,
            OnClick = PickSelection
        });

    public static void Initialize(ManualLogSource logger)
    {
        _logger = logger;
        ZoneBlueprintSaveToolMenu.Initialize();
        EnsureInstance();
    }

    public static void Activate(Player player)
    {
        EnsureInstance();
        _instance?.ActivateInternal(player);
    }

    public static void Deactivate()
    {
        _instance?.DeactivateInternal();
    }

    public static void ResetForWorldSession()
    {
        if (_instance == null || !_instance)
        {
            return;
        }

        _instance.DeactivateInternal();
        _instance.ClearIconRenderQueue();
    }

    public static void QueueMenuRefresh(string blueprintName)
    {
        EnsureInstance();
        ZoneBlueprintSaveToolMenu.RequestHammerTableRefresh(blueprintName);
    }

    public static void QueueIconRender(string blueprintName, ZoneBlueprintFile? blueprint = null)
    {
        EnsureInstance();
        _instance?.QueueIconRenderInternal(blueprintName, blueprint);
    }

    public static bool TryGetSelectedBlueprint(
        string name,
        Player player,
        HashSet<(long Creator, int Index)> clanGrants,
        out ZoneBlueprintFile blueprint,
        out IReadOnlyCollection<ZDOID> selectedZdos,
        out string reason)
    {
        blueprint = null!;
        selectedZdos = Array.Empty<ZDOID>();
        reason = "";

        if (_instance?._selection == null)
        {
            reason = HomesteadLocalization.Format("hs_blueprint_no_preview_selected", "Wheel", ZoneAreaToolShared.FormatScaleInput(), ZoneAreaToolShared.FormatDepthInput(), ZoneAreaToolShared.FormatWidthInput());
            return false;
        }

        if (ZDOMan.instance == null)
        {
            reason = HomesteadLocalization.Text("hs_common_world_not_ready");
            return false;
        }

        SaveSelection selection = _instance._selection;
        List<ZDOID> allowedIds = [];
        List<ZDO> zdos = [];
        foreach (ZDOID id in selection.Zdos)
        {
            ZDO zdo = ZDOMan.instance.GetZDO(id);
            if (zdo != null && zdo.IsValid() && ZoneBlueprintSaveAccess.Allows(player, zdo, clanGrants))
            {
                zdos.Add(zdo);
                allowedIds.Add(id);
            }
        }

        if (zdos.Count == 0)
        {
            reason = HomesteadLocalization.Text("hs_blueprint_preview_invalid");
            return false;
        }

        selectedZdos = allowedIds;
        List<Vector3> snapPointPositions = ZoneBlueprintSnapPointTool.CollectWorldPositionsForSelection(allowedIds);
        blueprint = ZoneBlueprintCommands.CaptureBlueprintFromZdos(
            name,
            player,
            selection.Anchor,
            selection.AnchorRotation,
            zdos,
            selection.Radius,
            snapPointPositions);
        return true;
    }

    private static void EnsureInstance()
    {
        if (_instance != null && _instance)
        {
            return;
        }

        GameObject root = new("HomesteadBlueprintSaveTool");
        DontDestroyOnLoad(root);
        _instance = root.AddComponent<ZoneBlueprintSaveTool>();
    }

    private void ActivateInternal(Player player)
    {
        AreaTool.Activate();
    }

    private void DeactivateInternal()
    {
        _accessGeneration++;
        _savePending = false;
        ZoneBlueprintSaveAccess.CancelSelection();
        _areaTool?.Deactivate();
        _saveStatus = "";
        _selectionPreviewYawOffset = 0f;
        HideSavePanel();

        _selection = null;
        ClearPreviewLines();
    }

    private void ClearSelectionInternal()
    {
        _accessGeneration++;
        _savePending = false;
        ZoneBlueprintSaveAccess.CancelSelection();
        _selection = null;
        _saveStatus = "";
        _selectionPreviewYawOffset = 0f;
        _areaTool?.ResetOffsets();
        HideSavePanel();
        ClearPreviewLines();
        ZoneAreaToolStatusHud.Hide();
        Player.m_localPlayer?.Message(MessageHud.MessageType.TopLeft, HomesteadLocalization.Text("hs_blueprint_preview_cleared"));
    }

    private void Update()
    {
        if (_areaTool?.Active != true)
        {
            return;
        }

        if (!AreaTool.Tick()) DeactivateInternal();
    }

    private void LateUpdate()
    {
        // A held preview can be inspected while looking at the sky, without a placement hit.
        if (_selection == null) return;
        if (_previewStartedFrame is int started)
        {
            // Ignore the pick itself. Open after UI input so the click cannot press a panel button.
            if (Time.frameCount != started && Input.GetMouseButtonDown(0) && !ZoneAreaToolShared.ShouldBlockInput())
                ShowSavePanel();
            return;
        }
        if (!_savePanel || !_savePanel.activeSelf)
        {
            ShowSavePanel();
            return;
        }

        // Keep gameplay blocked through Menu.Update and Chat.Update on Escape and Enter.
        if (!_savePending && Input.GetKeyDown(KeyCode.Escape))
        {
            BeginPreview();
            return;
        }
        if (!_submitRequested) return;
        _submitRequested = false;
        if (_saveInputBlocked && _savePanel && _savePanel.activeInHierarchy)
            SaveSelectionFromUi();
    }

    private void OnDestroy()
    {
        _accessGeneration++;
        ZoneBlueprintSaveAccess.CancelSelection();
        HideSavePanel();
        DestroySavePanel();
        _areaTool?.Destroy();
        _areaTool = null;
        ClearPreviewLines();

        if (_instance == this)
        {
            _instance = null;
        }
    }

    private void PickSelection(Player player)
    {
        PickSelection(player, AreaTool.CurrentArea);
    }

    private void PickSelection(Player player, ZoneAreaSelection area)
    {
        if (!AreaTool.HasAimPoint)
        {
            return;
        }

        List<ZDO> zdos = ZoneBlueprintCommands.FindBlueprintWearNTearZdos(player, area);
        int generation = ++_accessGeneration;
        _savePending = false;
        if (!ZoneBlueprintSaveAccess.TryCheckSelection(player, zdos, grants =>
        {
            if (!this || generation != _accessGeneration || player != Player.m_localPlayer || _areaTool?.Active != true) return;
            zdos.RemoveAll(zdo => !zdo.IsValid() || !ZoneBlueprintSaveAccess.Allows(player, zdo, grants));
            CompleteSelection(player, area, zdos);
        })) Message(player, HomesteadLocalization.Text("hs_blueprint_too_many_creators"));
    }

    private void CompleteSelection(Player player, ZoneAreaSelection area, List<ZDO> zdos)
    {
        if (zdos.Count == 0)
        {
            _selection = null;
            HideSavePanel();
            ClearPreviewLines();
            Message(player, HomesteadLocalization.Format("hs_blueprint_no_targets_in_area", BlueprintConfig.AreaSaveEligibleTargetLabel, AreaTool.FormattedSize));
            return;
        }

        Quaternion anchorRotation = area.Rotation;
        _selection = new SaveSelection(
            area.Center,
            anchorRotation,
            area.HalfDiagonal,
            zdos.Select(zdo => zdo.m_uid).ToList());
        _selectionPreviewYawOffset = 0f;
        _saveName = GenerateDefaultBlueprintName();
        _saveStatus = "";
        BeginPreview();
        DrawSelectionPreview(zdos);
    }

    private void SaveSelectionFromUi()
    {
        Player player = Player.m_localPlayer;
        if (player == null || _selection == null || _previewStartedFrame.HasValue || _savePending || ZDOMan.instance == null)
        {
            return;
        }

        SaveSelection selection = _selection;
        int generation = _accessGeneration;
        string name = _saveName;
        List<ZDO> zdos = [];
        foreach (ZDOID id in selection.Zdos)
        {
            ZDO zdo = ZDOMan.instance.GetZDO(id);
            if (zdo != null && zdo.IsValid()) zdos.Add(zdo);
        }
        _savePending = true;
        _saveStatus = HomesteadLocalization.Text("hs_blueprint_checking_access");
        RefreshSavePanel();
        if (!ZoneBlueprintSaveAccess.TryCheckSelection(player, zdos, grants =>
        {
            if (!this || generation != _accessGeneration || _selection != selection || player != Player.m_localPlayer) return;
            _savePending = false;
            HomesteadCommandResult result;
            try { result = ZoneBlueprintCommands.SaveSelectedBlueprint(name, player, grants); }
            catch (Exception ex)
            {
                _logger?.LogWarning($"Area Save failed: {ex}");
                result = HomesteadCommandResult.Fail(HomesteadLocalization.Text("hs_blueprint_save_failed"));
            }
            CompleteSave(player, result);
        }))
        {
            _savePending = false;
            CompleteSave(player, HomesteadCommandResult.Fail(HomesteadLocalization.Text("hs_blueprint_too_many_creators")));
        }
    }

    private void CompleteSave(Player player, HomesteadCommandResult result)
    {
        _saveStatus = result.Success ? "Saved." : result.Message;
        Message(player, result.Message, result.Success ? MessageHud.MessageType.TopLeft : MessageHud.MessageType.Center);
        if (result.Success)
        {
            _selection = null;
            _selectionPreviewYawOffset = 0f;
            HideSavePanel();
            ClearPreviewLines();
        }
        else
        {
            ShowSavePanel();
        }
    }

    private IReadOnlyList<ZDO> FindSaveBoundaryPreviewCandidates(Player player, ZoneAreaSelection area)
    {
        _targetCandidateZdos.Clear();
        if (ZDOMan.instance == null || ZNetScene.instance == null || player == null)
        {
            return _targetCandidateZdos;
        }

        long playerId = player.GetPlayerID();
        if (playerId == 0L)
        {
            return _targetCandidateZdos;
        }

        ZoneAreaTargetOverlay.CollectNearbyZdos(area, _nearbyTargetZdos);
        foreach (ZDO zdo in _nearbyTargetZdos)
        {
            if (ZoneBlueprintCommands.IsHomesteadBlueprintChest(zdo))
            {
                continue;
            }

            if (!ZoneBlueprintCommands.TryReadSavableWearNTear(zdo, out _) ||
                !IsLoadedWearNTear(zdo))
            {
                continue;
            }

            _targetCandidateZdos.Add(zdo);
        }

        ZoneBlueprintSaveAccess.RefreshPreview(player, _targetCandidateZdos);
        _targetCandidateZdos.RemoveAll(zdo => !ZoneBlueprintSaveAccess.AllowsPreview(player, zdo));
        return _targetCandidateZdos;
    }

    private static bool IsLoadedWearNTear(ZDO zdo)
    {
        if (ZNetScene.instance == null)
        {
            return false;
        }

        ZNetView view = ZNetScene.instance.FindInstance(zdo);
        return view != null && view.GetComponent<WearNTear>() != null;
    }

    private void DrawSelectionPreview(IReadOnlyList<ZDO> zdos)
    {
        ClearPreviewLines();
        if (_selection == null)
        {
            return;
        }

        _selectionPreviewRoot = new GameObject("HomesteadBlueprintHeldPreview");
        _selectionPreviewRoot.transform.SetParent(transform, false);
        _selectionPreviewRoot.transform.position = AreaTool.AimPoint + Vector3.up * PreviewLift;
        _selectionPreviewRoot.transform.rotation = _selection.AnchorRotation;

        _previewBuildCoroutine = StartCoroutine(BuildSelectionPreview(zdos.ToList(), _selection, _selectionPreviewRoot));
    }

    private IEnumerator BuildSelectionPreview(IReadOnlyList<ZDO> zdos, SaveSelection selection, GameObject root)
    {
        Quaternion inverseAnchorRotation = Quaternion.Inverse(selection.AnchorRotation);

        int count = 0;
        foreach (ZDO zdo in zdos)
        {
            if (_selection != selection || _selectionPreviewRoot != root)
            {
                _previewBuildCoroutine = null;
                yield break;
            }

            if (!ZoneBlueprintCommands.TryReadSavableWearNTear(zdo, out GameObject prefab))
            {
                continue;
            }

            Vector3 scale = zdo.GetVec3(ZDOVars.s_scaleHash, prefab.transform.localScale);
            Vector3 localPosition = inverseAnchorRotation * (zdo.GetPosition() - selection.Anchor);
            Quaternion localRotation = inverseAnchorRotation * zdo.GetRotation();

            ZoneBlueprintPreviewBuilder.CreateVisualPreview(
                prefab,
                localPosition,
                localRotation,
                scale,
                count,
                root.transform);

            count++;
            if (count % PreviewBuildBatchSize == 0)
            {
                yield return null;
            }
        }

        _previewBuildCoroutine = null;
    }

    private void UpdateSelectionPreview()
    {
        if (_selectionPreviewRoot == null || _selection == null)
        {
            return;
        }

        _selectionPreviewRoot.transform.position = AreaTool.AimPoint + Vector3.up * PreviewLift;
        _selectionPreviewRoot.transform.rotation = _selection.AnchorRotation * Quaternion.Euler(0f, _selectionPreviewYawOffset, 0f);
    }

    private void EnsureSavePanel()
    {
        if (_savePanel != null && _savePanel)
        {
            return;
        }

        if (HomesteadUi.CustomGUIFront == null)
        {
            return;
        }

        HomesteadUi gui = HomesteadUi.Instance;
        _savePanel = gui.CreateWoodpanel(
            HomesteadUi.CustomGUIFront.transform,
            new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f),
            Vector2.zero,
            382f,
            214f,
            draggable: true);
        _savePanel.name = "HomesteadBlueprintSavePanel";

        Transform panel = _savePanel.transform;
        _ = gui.CreateText(
            HomesteadLocalization.Text("hs_blueprint_save_title"),
            panel,
            new Vector2(0.5f, 1f),
            new Vector2(0.5f, 1f),
            new Vector2(0f, -28f),
            gui.AveriaSerifBold,
            20,
            gui.ValheimOrange,
            outline: true,
            Color.black,
            320f,
            28f,
            addContentSizeFitter: false);

        _saveCountText = gui.CreateText(
            "",
            panel,
            new Vector2(0.5f, 1f),
            new Vector2(0.5f, 1f),
            new Vector2(0f, -62f),
            gui.AveriaSerif,
            15,
            gui.ValheimBeige,
            outline: true,
            Color.black,
            320f,
            24f,
            addContentSizeFitter: false).GetComponent<Text>();

        _ = gui.CreateText(
            HomesteadLocalization.Text("hs_blueprint_name_label"),
            panel,
            new Vector2(0.5f, 1f),
            new Vector2(0.5f, 1f),
            new Vector2(0f, -88f),
            gui.AveriaSerifBold,
            15,
            gui.ValheimOrange,
            outline: true,
            Color.black,
            320f,
            22f,
            addContentSizeFitter: false);

        GameObject inputObject = gui.CreateInputField(
            panel,
            new Vector2(0.5f, 1f),
            new Vector2(0.5f, 1f),
            new Vector2(0f, -122f),
            InputField.ContentType.Standard,
            HomesteadLocalization.Text("hs_blueprint_name_placeholder"),
            16,
            292f,
            34f);
        _saveNameInput = inputObject.GetComponent<InputField>();
        _saveNameInput.characterLimit = SaveNameMaxLength;
        _saveNameInput.onValueChanged.AddListener(value =>
        {
            // Escape makes Unity restore the original text. Keep the player's draft.
            if (!_saveNameInput.wasCanceled) _saveName = value;
        });
        _saveNameInput.onSubmit.AddListener(_ =>
        {
            if (!_savePending && string.IsNullOrEmpty(Input.compositionString)) _submitRequested = true;
        });

        Button ActionButton(string key, float x) => gui.CreateButton(
            HomesteadLocalization.Text(key), panel, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
            new Vector2(x, -166f), 132f, 34f).GetComponent<Button>();
        _saveButton = ActionButton("hs_common_save", -76f);
        _saveButton.onClick.AddListener(SaveSelectionFromUi);
        ActionButton("hs_blueprint_save_reset", 76f).onClick.AddListener(ClearSelectionInternal);

        _saveStatusText = gui.CreateText(
            "",
            panel,
            new Vector2(0.5f, 1f),
            new Vector2(0.5f, 1f),
            new Vector2(0f, -197f),
            gui.AveriaSerif,
            14,
            gui.ValheimYellow,
            outline: true,
            Color.black,
            320f,
            22f,
            addContentSizeFitter: false).GetComponent<Text>();
    }

    private void BeginPreview()
    {
        HideSavePanel();
        _previewStartedFrame = Time.frameCount;
    }

    private void ShowSavePanel()
    {
        _previewStartedFrame = null;
        EnsureSavePanel();
        if (!_savePanel)
        {
            SetSaveUiInputBlocked(false);
            return;
        }

        RefreshSavePanel();
        _savePanel.SetActive(true);
        SetSaveUiInputBlocked(true);
        // Unity activates on its next UI update and selects the existing name on focus.
        _saveNameInput!.ActivateInputField();
    }

    private void RefreshSavePanel()
    {
        if (_savePanel == null)
        {
            return;
        }

        if (_saveNameInput != null && _saveNameInput.text != _saveName)
        {
            _saveNameInput.text = _saveName;
        }

        if (_saveNameInput) _saveNameInput.readOnly = _savePending;
        if (_saveButton) _saveButton.interactable = !_savePending;

        if (_saveCountText != null)
        {
            _saveCountText.text = HomesteadLocalization.Format("hs_blueprint_selected_count", _selection?.Zdos.Count ?? 0);
        }

        if (_saveStatusText != null)
        {
            _saveStatusText.text = _saveStatus.Length > 0 ? _saveStatus : HomesteadLocalization.Text("hs_blueprint_save_back");
        }
    }

    private void HideSavePanel()
    {
        _submitRequested = false;
        _previewStartedFrame = null;
        if (_savePanel) _savePanel.SetActive(false);
        SetSaveUiInputBlocked(false);
    }

    private void DestroySavePanel()
    {
        if (_savePanel != null)
        {
            Destroy(_savePanel);
            _savePanel = null;
            _saveNameInput = null;
            _saveButton = null;
            _saveCountText = null;
            _saveStatusText = null;
        }
    }

    private void SetSaveUiInputBlocked(bool blocked)
    {
        if (_saveInputBlocked == blocked)
        {
            return;
        }

        HomesteadUi.BlockInput(blocked);
        _saveInputBlocked = blocked;
    }

    private static string GenerateDefaultBlueprintName()
    {
        HashSet<string> existing;
        try
        {
            existing = ZoneBlueprintCommands.GetBlueprintNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            existing = [];
        }

        for (int index = 1; index <= 9999; index++)
        {
            string candidate = $"blueprint_{index:D3}";
            if (!existing.Contains(candidate))
            {
                return candidate;
            }
        }

        return "blueprint_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture);
    }

    private void ClearPreviewLines()
    {
        if (_previewBuildCoroutine != null)
        {
            StopCoroutine(_previewBuildCoroutine);
            _previewBuildCoroutine = null;
        }

        if (_selectionPreviewRoot != null)
        {
            Destroy(_selectionPreviewRoot);
            _selectionPreviewRoot = null;
        }

    }

    private void QueueIconRenderInternal(string blueprintName, ZoneBlueprintFile? blueprint)
    {
        if (string.IsNullOrWhiteSpace(blueprintName))
        {
            return;
        }

        if (blueprint != null)
        {
            _queuedIconBlueprints[blueprintName] = blueprint;
        }

        if (!_queuedIconRenders.Add(blueprintName))
        {
            return;
        }

        _iconRenderQueue.Enqueue(blueprintName);
        _iconRenderCoroutine ??= StartCoroutine(RenderQueuedIcons());
    }

    private IEnumerator RenderQueuedIcons()
    {
        while (_iconRenderQueue.Count > 0)
        {
            if (ShouldDelayIconRenderForPlacement())
            {
                yield return new WaitForSecondsRealtime(IconRenderPlacementDelaySeconds);
                continue;
            }

            Stopwatch renderTimer = Stopwatch.StartNew();
            string blueprintName = _iconRenderQueue.Dequeue();
            _queuedIconRenders.Remove(blueprintName);

            if (!_queuedIconBlueprints.TryGetValue(blueprintName, out ZoneBlueprintFile blueprint) &&
                !ZoneBlueprintCommands.TryLoadBlueprint(blueprintName, out blueprint))
            {
                _queuedIconBlueprints.Remove(blueprintName);
                yield return null;
                continue;
            }

            _queuedIconBlueprints.Remove(blueprintName);

            Sprite? icon = null;
            bool renderFinished = false;
            try
            {
                _ = ZoneBlueprintVisuals.EnqueueRenderAndCacheIcon(blueprintName, blueprint, renderedIcon =>
                {
                    icon = renderedIcon;
                    renderFinished = true;
                });
            }
            catch (Exception ex)
            {
                _logger?.LogWarning($"Failed to render Homestead blueprint icon '{blueprintName}': {ex.Message}");
                renderFinished = true;
            }

            while (!renderFinished)
            {
                yield return null;
            }

            ZoneBlueprintSaveToolMenu.ApplyBlueprintIcon(blueprintName, icon);
            renderTimer.Stop();
            _logger?.LogDebug($"Homestead blueprint icon render completed for '{blueprintName}' in {renderTimer.Elapsed.TotalMilliseconds:0.0} ms; queued={_iconRenderQueue.Count}.");
            yield return new WaitForSecondsRealtime(IconRenderIntervalSeconds);
        }

        _iconRenderCoroutine = null;
    }

    private void ClearIconRenderQueue()
    {
        if (_iconRenderCoroutine != null)
        {
            StopCoroutine(_iconRenderCoroutine);
            _iconRenderCoroutine = null;
        }

        _iconRenderQueue.Clear();
        _queuedIconRenders.Clear();
        _queuedIconBlueprints.Clear();
    }

    private static bool ShouldDelayIconRenderForPlacement()
    {
        Player player = Player.m_localPlayer;
        return player != null &&
               player.InPlaceMode() &&
               !Hud.IsPieceSelectionVisible();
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

    private sealed class SaveSelection
    {
        public SaveSelection(Vector3 anchor, Quaternion anchorRotation, float radius, List<ZDOID> zdos)
        {
            Anchor = anchor;
            AnchorRotation = anchorRotation;
            Radius = radius;
            Zdos = zdos;
        }

        public Vector3 Anchor { get; }
        public Quaternion AnchorRotation { get; }
        public float Radius { get; }
        public List<ZDOID> Zdos { get; }
    }
}

internal static class ZoneBlueprintSaveToolMenu
{
    private const string CategoryLabelKey = "hs_hammer_category";
    private const float BlueprintListRefreshCooldownSeconds = 15f;
    private const float HammerRefreshDelaySeconds = 0.08f;
    private const float HammerRefreshBulkDelaySeconds = 0.75f;
    private const float HammerRefreshMinIntervalSeconds = 0.25f;
    private const int BlueprintPieceRegisterBudget = 64;

    private static readonly Dictionary<string, Piece> BlueprintPieces = new(StringComparer.OrdinalIgnoreCase);
    private static List<string> _menuNames = [];
    private static Dictionary<string, int>? _savedOrder;
    private static DateTime? _orderWriteTime;
    private static float _reloadOrderAt;
    private static int _orderReadRetries;
    private static readonly Queue<string> PendingBlueprintPieceNames = new();
    private static readonly HashSet<string> PendingBlueprintPieceNameSet = new(StringComparer.OrdinalIgnoreCase);
    private static Piece? _toolPiece;
    private static Piece? _dismantleToolPiece;
    private static Piece? _snapPointToolPiece;
    private static Piece? _storeToolPiece;
    private static Piece? _dataFolderToolPiece;
    private static bool _dataFolderSelectionHandled;
    private static bool _initialized;
    private static bool _blueprintListDirty = true;
    private static bool _blueprintRefreshRequested;
    private static float _nextBlueprintListRefreshAt;
    private static readonly ZoneHammerRefreshScheduler HammerRefreshScheduler = new(
        HammerRefreshDelaySeconds,
        HammerRefreshBulkDelaySeconds,
        HammerRefreshMinIntervalSeconds);
    private static bool _forceHammerRefreshOnNextTableUpdate;
    private static int _lastBlueprintPieceRegisterFrame = -1;
    private static int _blueprintPiecesRegisteredThisFrame;
    private static Piece.PieceCategory _homesteadCategory = Piece.PieceCategory.Max;

    public static void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        _ = HomesteadCategory;
        EnsureToolPiece();
        EnsureDismantleToolPiece();
        EnsureSnapPointToolPiece();
        EnsureStoreToolPiece();
        EnsureDataFolderToolPiece();
    }

    private static Piece.PieceCategory HomesteadCategory
    {
        get
        {
            if (_homesteadCategory == Piece.PieceCategory.Max)
            {
                _homesteadCategory = ZoneBlueprintHammerTable.AllocateCategory();
            }

            return _homesteadCategory;
        }
    }

    private static string CategoryLabel => HomesteadLocalization.Text(CategoryLabelKey);

    public static void Update()
    {
        ZoneBlueprintHammerTable.UpdateAccess();
        ZoneBlueprintDirectoryWatcher.Update(ProcessBlueprintDirectoryChange, QueueOrderReload);
        if (_reloadOrderAt > 0f && Time.realtimeSinceStartup >= _reloadOrderAt)
        {
            _reloadOrderAt = 0f;
            CheckBlueprintOrder(force: true);
        }
        ProcessPendingBlueprintPieceRefresh();
        ProcessPendingHammerRefresh();
    }

    public static void ResetForWorldSession()
    {
        ZoneBlueprintSaveTool.ResetForWorldSession();
        HudSetupBlueprintPieceInfoPatch.RestoreDescriptionLayout();
        ClearBlueprintPiecesForWorldSession();
        ZoneBlueprintVisuals.ResetForWorldSession();
        _menuNames.Clear();
        _savedOrder = null;
        _orderWriteTime = null;
        _reloadOrderAt = 0f;
        _orderReadRetries = 0;
        PendingBlueprintPieceNames.Clear();
        PendingBlueprintPieceNameSet.Clear();
        ZoneBlueprintDirectoryWatcher.Reset();
        _blueprintListDirty = true;
        _blueprintRefreshRequested = true;
        _nextBlueprintListRefreshAt = 0f;
        HammerRefreshScheduler.Reset();
        _lastBlueprintPieceRegisterFrame = -1;
        _blueprintPiecesRegisteredThisFrame = 0;
        _dataFolderSelectionHandled = false;
        _forceHammerRefreshOnNextTableUpdate = true;
    }

    public static void RefreshAfterBlueprintSaved(string name, ZoneBlueprintFile blueprint, bool iconReady)
    {
        if (!iconReady)
        {
            ZoneBlueprintVisuals.InvalidateIcon(name);
        }

        Piece? savedPiece = EnsureBlueprintPiece(name, blueprint, queueMissingIcon: false);
        MarkBlueprintListDirty();
        RefreshBlueprintPieces(forceScan: true, processNow: true);
        if (savedPiece != null && savedPiece)
        {
            ForceRefreshLocalHammerTableNow(name);
        }
        else
        {
            RequestHammerTableRefresh(name);
        }

        if (!iconReady)
        {
            ZoneBlueprintSaveTool.QueueIconRender(name, blueprint);
        }
    }

    public static void ApplyBlueprintIcon(string name, Sprite? icon)
    {
        if (icon == null || !BlueprintPieces.TryGetValue(name, out Piece piece) || piece == null || !piece)
        {
            return;
        }

        piece.m_icon = icon;
        // Background icon renders are picked up by the next normal hammer UI refresh.
        // Forcing a full HUD rebuild here scales with every hammer piece from every mod.
    }

    public static void RequestHammerTableRefresh(string? highlightName = null)
    {
        RequestHammerTableRefresh(highlightName, deferForBatch: false);
    }

    private static void ForceRefreshLocalHammerTableNow(string? highlightName)
    {
        HammerRefreshScheduler.ClearPending();
        if (RefreshLocalHammerTableNow(highlightName))
        {
            HammerRefreshScheduler.MarkCompleted();
        }
        else
        {
            RequestHammerTableRefresh(highlightName);
        }
    }

    private static void RequestHammerTableRefresh(string? highlightName, bool deferForBatch)
    {
        HammerRefreshScheduler.Request(highlightName, deferForBatch);
    }

    private static void ProcessPendingHammerRefresh()
    {
        if (!HammerRefreshScheduler.TryConsumeDue(out string highlightName))
        {
            return;
        }

        if (RefreshLocalHammerTableNow(highlightName))
        {
            HammerRefreshScheduler.MarkCompleted();
        }
    }

    private static bool RefreshLocalHammerTableNow(string? highlightName = null)
    {
        Player player = Player.m_localPlayer;
        if (player == null)
        {
            return false;
        }

        PieceTable table = player.m_buildPieces;
        if (table == null || !ZoneBlueprintHammerTable.LooksLike(table))
        {
            return false;
        }

        Stopwatch timer = Stopwatch.StartNew();
        EnsureToolPiece();
        EnsureDismantleToolPiece();
        EnsureSnapPointToolPiece();
        EnsureStoreToolPiece();
        EnsureDataFolderToolPiece();
        bool tableChanged = false;
        bool visibleSelectionChanged = false;
        if (_toolPiece != null && _toolPiece)
        {
            tableChanged |= ZoneBlueprintHammerTable.EnsurePiece(table, _toolPiece, HomesteadCategory, CategoryLabel);
        }

        if (_dismantleToolPiece != null && _dismantleToolPiece)
        {
            tableChanged |= ZoneBlueprintHammerTable.EnsurePiece(table, _dismantleToolPiece, HomesteadCategory, CategoryLabel);
        }

        if (_snapPointToolPiece != null && _snapPointToolPiece)
        {
            tableChanged |= ZoneBlueprintHammerTable.EnsurePiece(table, _snapPointToolPiece, HomesteadCategory, CategoryLabel);
        }

        if (_storeToolPiece != null && _storeToolPiece)
        {
            tableChanged |= ZoneBlueprintHammerTable.EnsurePiece(table, _storeToolPiece, HomesteadCategory, CategoryLabel);
        }

        if (_dataFolderToolPiece != null && _dataFolderToolPiece)
        {
            tableChanged |= ZoneBlueprintHammerTable.EnsurePiece(table, _dataFolderToolPiece, HomesteadCategory, CategoryLabel);
        }

        foreach (Piece piece in GetBlueprintPiecesInMenuOrder())
        {
            if (piece != null && piece)
            {
                tableChanged |= ZoneBlueprintHammerTable.EnsurePiece(table, piece, HomesteadCategory, CategoryLabel);
            }
        }

        bool pieceOrderChanged = SortHomesteadPiecesInPieceTable(table);
        if (tableChanged)
        {
            player.UpdateKnownRecipesList();
        }

        bool availableListRefreshNeeded = tableChanged || pieceOrderChanged || !string.IsNullOrWhiteSpace(highlightName);
        if (availableListRefreshNeeded)
        {
            player.UpdateAvailablePiecesList();
            EnsureBlueprintPiecesVisibleInHammerTable(table);
        }

        if (highlightName is { Length: > 0 } name &&
            BlueprintPieces.TryGetValue(name, out Piece savedPiece) &&
            savedPiece != null &&
            savedPiece)
        {
            ZoneBlueprintHammerTable.EnsureCategoryLabels(table, HomesteadCategory, CategoryLabel);
            int categoryListIndex = table.m_categories.IndexOf(savedPiece.m_category);
            if (categoryListIndex >= 0)
            {
                table.SetCategory(categoryListIndex);
                visibleSelectionChanged = true;
            }
        }

        availableListRefreshNeeded |= visibleSelectionChanged;
        if (availableListRefreshNeeded)
        {
            ZoneBlueprintHammerTable.RefreshVisibleSelection(player, HomesteadCategory, CategoryLabel);
        }

        timer.Stop();
        HomesteadPlugin.HomesteadLogger.LogDebug($"Homestead hammer table refresh completed in {timer.Elapsed.TotalMilliseconds:0.0} ms; blueprints={BlueprintPieces.Count}; tableChanged={tableChanged}; visibleSelectionChanged={visibleSelectionChanged}; availableListRefreshNeeded={availableListRefreshNeeded}.");
        return true;
    }

    public static bool IsStoreToolSelected(Player? player)
    {
        PieceTable? table = player?.m_buildPieces;
        return GetMarker(table?.GetSelectedPiece()) is { Kind: ZoneBlueprintToolKind.Store };
    }

    private static ZoneBlueprintSaveToolMarker? GetMarker(Piece? piece)
    {
        return piece == null ? null : piece.GetComponent<ZoneBlueprintSaveToolMarker>();
    }

    public static void RefreshBlueprintPieces(bool forceScan = false, bool processNow = true)
    {
        Initialize();
        if (ZNetScene.instance == null)
        {
            return;
        }

        if (forceScan)
        {
            MarkBlueprintListDirty();
        }

        if (!forceScan &&
            !_blueprintListDirty &&
            PendingBlueprintPieceNames.Count == 0 &&
            Time.realtimeSinceStartup < _nextBlueprintListRefreshAt)
        {
            return;
        }

        _blueprintRefreshRequested = true;
        if (processNow)
        {
            ProcessPendingBlueprintPieceRefresh();
        }
    }

    private static void MarkBlueprintListDirty()
    {
        _blueprintListDirty = true;
        _nextBlueprintListRefreshAt = 0f;
        _blueprintRefreshRequested = true;
    }

    private static void ProcessPendingBlueprintPieceRefresh()
    {
        if (ZNetScene.instance == null)
        {
            return;
        }

        if (!_blueprintRefreshRequested && PendingBlueprintPieceNames.Count == 0)
        {
            return;
        }

        if (_blueprintRefreshRequested)
        {
            TryRefreshBlueprintNameCache();
        }

        if (_lastBlueprintPieceRegisterFrame != Time.frameCount)
        {
            _lastBlueprintPieceRegisterFrame = Time.frameCount;
            _blueprintPiecesRegisteredThisFrame = 0;
        }

        int remainingBudget = BlueprintPieceRegisterBudget - _blueprintPiecesRegisteredThisFrame;
        bool registeredAny = false;
        string refreshHighlightName = "";
        while (remainingBudget > 0 && PendingBlueprintPieceNames.Count > 0)
        {
            string name = PendingBlueprintPieceNames.Dequeue();
            PendingBlueprintPieceNameSet.Remove(name);
            if (BlueprintPieces.TryGetValue(name, out Piece cached) && cached)
            {
                registeredAny = true;
                continue;
            }

            Stopwatch timer = Stopwatch.StartNew();
            Piece? piece = EnsureBlueprintPiece(name);
            timer.Stop();
            remainingBudget--;
            _blueprintPiecesRegisteredThisFrame++;
            if (piece != null && piece)
            {
                registeredAny = true;
                refreshHighlightName = name;
                HomesteadPlugin.HomesteadLogger.LogDebug($"Homestead blueprint piece registered '{name}' in {timer.Elapsed.TotalMilliseconds:0.0} ms; pending={PendingBlueprintPieceNames.Count}.");
            }
        }

        if (registeredAny)
        {
            RequestHammerTableRefresh(refreshHighlightName, deferForBatch: PendingBlueprintPieceNames.Count > 0);
        }
    }

    private static void TryRefreshBlueprintNameCache()
    {
        float now = Time.realtimeSinceStartup;
        if (!_blueprintListDirty && now < _nextBlueprintListRefreshAt)
        {
            return;
        }

        try
        {
            Stopwatch timer = Stopwatch.StartNew();
            List<string> names = ZoneBlueprintCommands.GetBlueprintNames();
            HashSet<string> currentNames = new(StringComparer.OrdinalIgnoreCase);
            names.RemoveAll(name => !currentNames.Add(name));
            int removed = RemoveMissingBlueprintPieces(currentNames);
            RemoveStalePendingBlueprintPieces(currentNames);
            // Keep pending entries in the order even when registration spans several frames.
            _savedOrder ??= ReadBlueprintOrder(force: true);
            _menuNames = _savedOrder.Count == 0 ? names : ApplyOrder(names, _savedOrder);
            int queued = 0;
            foreach (string name in _menuNames)
            {
                if (BlueprintPieces.TryGetValue(name, out Piece cached) && cached ||
                    !PendingBlueprintPieceNameSet.Add(name))
                {
                    continue;
                }

                PendingBlueprintPieceNames.Enqueue(name);
                queued++;
            }

            _blueprintListDirty = false;
            _blueprintRefreshRequested = false;
            _nextBlueprintListRefreshAt = now + BlueprintListRefreshCooldownSeconds;
            timer.Stop();
            if (removed > 0)
            {
                ZoneBlueprintHammerTable.SanitizeLocalPlayerTables(removeBlueprintPieces: true);
                RequestHammerTableRefresh();
            }

            HomesteadPlugin.HomesteadLogger.LogDebug($"Homestead blueprint file scan completed in {timer.Elapsed.TotalMilliseconds:0.0} ms; names={names.Count}, queued={queued}, removed={removed}.");
        }
        catch (Exception ex)
        {
            _blueprintRefreshRequested = false;
            _nextBlueprintListRefreshAt = now + BlueprintListRefreshCooldownSeconds;
            HomesteadPlugin.HomesteadLogger.LogDebug($"Could not refresh Homestead blueprint pieces yet: {ex.Message}");
        }
    }

    private static void ProcessBlueprintDirectoryChange(
        IReadOnlyList<string> blueprintChanges,
        IReadOnlyList<string> iconInvalidations)
    {
        HashSet<string> changedBlueprintNames = blueprintChanges.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string name in changedBlueprintNames)
        {
            ZoneBlueprintVisuals.InvalidateIcon(name);
            if (BlueprintPieces.TryGetValue(name, out Piece piece) &&
                piece != null &&
                piece &&
                ZoneBlueprintCommands.TryLoadBlueprint(name, out ZoneBlueprintFile blueprint))
            {
                UpdateBlueprintPiece(piece, name, blueprint, queueMissingIcon: false);
                ZoneBlueprintSaveTool.QueueIconRender(name, blueprint);
            }
        }

        foreach (string name in iconInvalidations)
        {
            if (changedBlueprintNames.Contains(name))
            {
                continue;
            }

            ZoneBlueprintVisuals.InvalidateIcon(name);
            if (BlueprintPieces.TryGetValue(name, out Piece piece) &&
                piece != null &&
                piece &&
                ZoneBlueprintCommands.TryLoadBlueprint(name, out ZoneBlueprintFile blueprint))
            {
                UpdateBlueprintPiece(piece, name, blueprint, queueMissingIcon: true);
            }
        }

        MarkBlueprintListDirty();
        RequestHammerTableRefresh();
    }

    private static int RemoveMissingBlueprintPieces(HashSet<string> currentNames)
    {
        List<string> missing = BlueprintPieces.Keys
            .Where(name => !currentNames.Contains(name))
            .ToList();
        foreach (string name in missing)
        {
            if (BlueprintPieces.TryGetValue(name, out Piece piece))
            {
                BlueprintPieces.Remove(name);
                if (piece != null && piece && piece.gameObject != null && piece.gameObject)
                {
                    Object.Destroy(piece.gameObject);
                }
            }

            ZoneBlueprintVisuals.InvalidateIcon(name);
        }

        return missing.Count;
    }

    private static void RemoveStalePendingBlueprintPieces(HashSet<string> currentNames)
    {
        if (PendingBlueprintPieceNames.Count == 0)
        {
            return;
        }

        List<string> retained = [];
        PendingBlueprintPieceNameSet.Clear();
        while (PendingBlueprintPieceNames.Count > 0)
        {
            string name = PendingBlueprintPieceNames.Dequeue();
            if (currentNames.Contains(name) && PendingBlueprintPieceNameSet.Add(name))
            {
                retained.Add(name);
            }
        }

        foreach (string name in retained)
        {
            PendingBlueprintPieceNames.Enqueue(name);
        }
    }

    private static void ClearBlueprintPiecesForWorldSession()
    {
        ZoneBlueprintHammerTable.SanitizeLocalPlayerTables(removeBlueprintPieces: true);
        foreach (Piece piece in BlueprintPieces.Values)
        {
            if (piece != null && piece && piece.gameObject)
            {
                Object.Destroy(piece.gameObject);
            }
        }

        BlueprintPieces.Clear();
    }

    private static void EnsureBlueprintPiecesInHammerTable(PieceTable table)
    {
        if (table == null || !ZoneBlueprintHammerTable.LooksLike(table))
        {
            return;
        }

        ZoneBlueprintHammerTable.Sanitize(table, removeBlueprintPieces: false);
        RefreshBlueprintPieces(processNow: true);
        EnsureToolPiece();
        EnsureDismantleToolPiece();
        EnsureSnapPointToolPiece();
        EnsureStoreToolPiece();
        EnsureDataFolderToolPiece();

        if (_toolPiece != null && _toolPiece)
        {
            ZoneBlueprintHammerTable.EnsurePiece(table, _toolPiece, HomesteadCategory, CategoryLabel);
        }

        if (_dismantleToolPiece != null && _dismantleToolPiece)
        {
            ZoneBlueprintHammerTable.EnsurePiece(table, _dismantleToolPiece, HomesteadCategory, CategoryLabel);
        }

        if (_snapPointToolPiece != null && _snapPointToolPiece)
        {
            ZoneBlueprintHammerTable.EnsurePiece(table, _snapPointToolPiece, HomesteadCategory, CategoryLabel);
        }

        if (_storeToolPiece != null && _storeToolPiece)
        {
            ZoneBlueprintHammerTable.EnsurePiece(table, _storeToolPiece, HomesteadCategory, CategoryLabel);
        }

        if (_dataFolderToolPiece != null && _dataFolderToolPiece)
        {
            ZoneBlueprintHammerTable.EnsurePiece(table, _dataFolderToolPiece, HomesteadCategory, CategoryLabel);
        }

        foreach (Piece piece in GetBlueprintPiecesInMenuOrder())
        {
            if (piece != null && piece)
            {
                ZoneBlueprintHammerTable.EnsurePiece(table, piece, HomesteadCategory, CategoryLabel);
            }
        }

        SortHomesteadPiecesInPieceTable(table);
    }

    private static void EnsureBlueprintPiecesVisibleInHammerTable(PieceTable table)
    {
        if (table == null || !ZoneBlueprintHammerTable.LooksLike(table))
        {
            return;
        }

        ZoneBlueprintHammerTable.EnsureCategoryLabels(table, HomesteadCategory, CategoryLabel);
        ZoneBlueprintHammerTable.EnsureAvailableCategorySlots(table);
        if (_toolPiece != null && _toolPiece)
        {
            ZoneBlueprintHammerTable.EnsurePieceVisible(table, _toolPiece, HomesteadCategory, CategoryLabel);
        }

        if (_dismantleToolPiece != null && _dismantleToolPiece)
        {
            ZoneBlueprintHammerTable.EnsurePieceVisible(table, _dismantleToolPiece, HomesteadCategory, CategoryLabel);
        }

        if (_snapPointToolPiece != null && _snapPointToolPiece)
        {
            ZoneBlueprintHammerTable.EnsurePieceVisible(table, _snapPointToolPiece, HomesteadCategory, CategoryLabel);
        }

        if (_storeToolPiece != null && _storeToolPiece)
        {
            ZoneBlueprintHammerTable.EnsurePieceVisible(table, _storeToolPiece, HomesteadCategory, CategoryLabel);
        }

        if (_dataFolderToolPiece != null && _dataFolderToolPiece)
        {
            ZoneBlueprintHammerTable.EnsurePieceVisible(table, _dataFolderToolPiece, HomesteadCategory, CategoryLabel);
        }

        foreach (Piece piece in GetBlueprintPiecesInMenuOrder())
        {
            if (piece != null && piece)
            {
                ZoneBlueprintHammerTable.EnsurePieceVisible(table, piece, HomesteadCategory, CategoryLabel);
            }
        }

        SortHomesteadAvailablePiecesInHammerTable(table);
    }

    private static void QueueOrderReload()
    {
        // Editors often save via a temporary file and a burst of rename/change events.
        _reloadOrderAt = Time.realtimeSinceStartup + .15f;
        _orderReadRetries = 0;
    }

    internal static void CheckBlueprintOrder(bool force = false)
    {
        if (_savedOrder == null) return;
        var order = ReadBlueprintOrder(force);
        if (ReferenceEquals(order, _savedOrder)) return;
        _savedOrder = order;
        var names = ApplyOrder(_menuNames, order);
        if (_menuNames.SequenceEqual(names)) return;

        _menuNames = names;
        var table = Player.m_localPlayer ? Player.m_localPlayer.GetBuildTool() : null;
        if (!table || !ZoneBlueprintHammerTable.LooksLike(table)) return;
        SortHomesteadPiecesInPieceTable(table);
        SortHomesteadAvailablePiecesInHammerTable(table);
        ZoneBlueprintHammerTable.RefreshOpenBlueprintList();
    }

    private static List<string> ApplyOrder(List<string> names, Dictionary<string, int> order) =>
        names.OrderBy(name => order.TryGetValue(name, out int rank) ? rank : int.MaxValue)
            .ThenBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();

    private static Dictionary<string, int> ReadBlueprintOrder(bool force)
    {
        try
        {
            var file = new FileInfo(HomesteadPlugin.BlueprintOrderPath);
            var modified = file.Exists ? file.LastWriteTimeUtc : DateTime.MinValue;
            if (!force && _savedOrder != null && modified == _orderWriteTime) return _savedOrder;

            Dictionary<string, int> order = new(StringComparer.OrdinalIgnoreCase);
            if (file.Exists)
            {
                using var stream = file.OpenRead();
                order = IndexOrder((string[])new DataContractJsonSerializer(typeof(string[])).ReadObject(stream));
            }
            _orderWriteTime = modified;
            _orderReadRetries = 0;
            return order;
        }
        catch (Exception ex)
        {
            if (ex is IOException && _orderReadRetries++ < 3)
                _reloadOrderAt = Time.realtimeSinceStartup + .5f;
            else
                HomesteadPlugin.HomesteadLogger.LogWarning($"Could not read blueprint order, keeping current order: {ex.Message}");
            return _savedOrder ?? new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static Dictionary<string, int> IndexOrder(IEnumerable<string> names) =>
        names.Select((name, index) => (name, index))
            .ToDictionary(entry => entry.name, entry => entry.index, StringComparer.OrdinalIgnoreCase);

    internal static bool MoveBlueprint(PieceTable table, string source, string target, bool after)
    {
        int from = _menuNames.FindIndex(n => StringComparer.OrdinalIgnoreCase.Equals(n, source));
        int to = _menuNames.FindIndex(n => StringComparer.OrdinalIgnoreCase.Equals(n, target));
        if (from < 0 || to < 0 || from == to) return false;
        if (after) to++;
        if (from < to) to--;
        if (from == to) return false;

        List<string> names = new(_menuNames);
        names.RemoveAt(from);
        names.Insert(to, _menuNames[from]);
        string path = HomesteadPlugin.BlueprintOrderPath;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var order = IndexOrder(names);
            using (var stream = File.Create(temp))
                new DataContractJsonSerializer(typeof(string[])).WriteObject(stream, names.ToArray());
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
            _savedOrder = order;
            _menuNames = names;
            _orderWriteTime = null;
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning($"Could not save blueprint order: {ex.Message}");
            Player.m_localPlayer?.Message(MessageHud.MessageType.Center, HomesteadLocalization.Text("hs_blueprint_order_failed"));
            return false;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        SortHomesteadPiecesInPieceTable(table);
        SortHomesteadAvailablePiecesInHammerTable(table);
        return true;
    }

    private static IEnumerable<Piece> GetBlueprintPiecesInMenuOrder()
    {
        foreach (string name in _menuNames)
            if (BlueprintPieces.TryGetValue(name, out Piece piece) && IsValidMenuPiece(piece))
                yield return piece;
    }

    private static List<Piece> GetHomesteadPiecesInMenuOrder()
    {
        List<Piece> pieces = [];
        AddMenuPiece(pieces, _toolPiece);
        AddMenuPiece(pieces, _dismantleToolPiece);
        AddMenuPiece(pieces, _snapPointToolPiece);
        AddMenuPiece(pieces, _storeToolPiece);
        AddMenuPiece(pieces, _dataFolderToolPiece);
        foreach (Piece piece in GetBlueprintPiecesInMenuOrder())
        {
            AddMenuPiece(pieces, piece);
        }

        return pieces;
    }

    private static void AddMenuPiece(List<Piece> pieces, Piece? piece)
    {
        if (!IsValidMenuPiece(piece))
        {
            return;
        }

        Piece validPiece = piece!;
        if (!pieces.Contains(validPiece))
        {
            pieces.Add(validPiece);
        }
    }

    private static bool SortHomesteadPiecesInPieceTable(PieceTable table)
    {
        if (table == null || table.m_pieces == null)
        {
            return false;
        }

        List<Piece> orderedPieces = GetHomesteadPiecesInMenuOrder();
        if (orderedPieces.Count == 0)
        {
            return false;
        }

        List<GameObject> sorted = new(table.m_pieces.Count + orderedPieces.Count);
        List<GameObject> orderedObjects = [];
        int insertIndex = -1;
        for (int i = 0; i < table.m_pieces.Count; i++)
        {
            GameObject pieceObject = table.m_pieces[i];
            if (IsHomesteadPieceObject(pieceObject))
            {
                if (insertIndex < 0)
                {
                    insertIndex = sorted.Count;
                }

                continue;
            }

            sorted.Add(pieceObject);
        }

        foreach (Piece piece in orderedPieces)
        {
            if (IsValidMenuPiece(piece) && !orderedObjects.Contains(piece.gameObject))
            {
                orderedObjects.Add(piece.gameObject);
            }
        }

        if (orderedObjects.Count == 0)
        {
            return false;
        }

        if (insertIndex < 0)
        {
            insertIndex = sorted.Count;
        }

        sorted.InsertRange(Mathf.Clamp(insertIndex, 0, sorted.Count), orderedObjects);
        return ReplacePieceObjectsIfChanged(table.m_pieces, sorted);
    }

    private static bool SortHomesteadAvailablePiecesInHammerTable(PieceTable table)
    {
        if (table == null || HomesteadGameAccess.AvailableByCategory(table) == null)
        {
            return false;
        }

        int availableIndex = (int)HomesteadCategory;
        if (availableIndex < 0 || availableIndex >= HomesteadGameAccess.AvailableByCategory(table).Count)
        {
            return false;
        }

        List<Piece> availablePieces = HomesteadGameAccess.AvailableByCategory(table)[availableIndex];
        Piece? selectedPiece = GetMarker(table.GetSelectedPiece()) != null ? table.GetSelectedPiece() : null;
        List<Piece> sorted = new(availablePieces.Count + BlueprintPieces.Count + 5);
        foreach (Piece piece in availablePieces)
        {
            if (IsRepairPiece(piece))
            {
                AddMenuPiece(sorted, piece);
            }
        }

        foreach (Piece piece in GetHomesteadPiecesInMenuOrder())
        {
            AddMenuPiece(sorted, piece);
        }

        foreach (Piece piece in availablePieces)
        {
            if (!IsRepairPiece(piece) && !IsHomesteadPiece(piece) && IsValidMenuPiece(piece))
            {
                sorted.Add(piece);
            }
        }

        bool changed = ReplacePiecesIfChanged(availablePieces, sorted);
        if (selectedPiece != null && selectedPiece)
        {
            int selectedIndex = availablePieces.IndexOf(selectedPiece);
            if (selectedIndex >= 0)
            {
                table.SetSelected(new Vector2Int(selectedIndex % 15, selectedIndex / 15));
            }
        }

        return changed;
    }

    private static bool ReplacePieceObjectsIfChanged(List<GameObject> target, List<GameObject> sorted)
    {
        if (target.Count == sorted.Count)
        {
            bool same = true;
            for (int i = 0; i < target.Count; i++)
            {
                if (target[i] != sorted[i])
                {
                    same = false;
                    break;
                }
            }

            if (same)
            {
                return false;
            }
        }

        target.Clear();
        target.AddRange(sorted);
        return true;
    }

    private static bool ReplacePiecesIfChanged(List<Piece> target, List<Piece> sorted)
    {
        if (target.Count == sorted.Count)
        {
            bool same = true;
            for (int i = 0; i < target.Count; i++)
            {
                if (target[i] != sorted[i])
                {
                    same = false;
                    break;
                }
            }

            if (same)
            {
                return false;
            }
        }

        target.Clear();
        target.AddRange(sorted);
        return true;
    }

    private static bool IsHomesteadPieceObject(GameObject? pieceObject)
    {
        return pieceObject != null &&
               pieceObject &&
               pieceObject.GetComponent<ZoneBlueprintSaveToolMarker>() != null;
    }

    private static bool IsHomesteadPiece(Piece? piece)
    {
        return GetMarker(piece) != null;
    }

    private static bool IsRepairPiece(Piece? piece)
    {
        return IsValidMenuPiece(piece) &&
               string.Equals(Utils.GetPrefabName(piece!.gameObject), "piece_repair", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsValidMenuPiece(Piece? piece)
    {
        return piece != null &&
               piece &&
               piece.gameObject != null &&
               piece.gameObject;
    }

    private static void EnsureToolPiece()
    {
        if (_toolPiece != null && _toolPiece)
        {
            ZoneBlueprintToolPieceFactory.RefreshAreaSave(_toolPiece);
            return;
        }

        _toolPiece = ZoneBlueprintToolPieceFactory.CreateAreaSave(HomesteadCategory);
    }

    private static void EnsureDismantleToolPiece()
    {
        if (_dismantleToolPiece != null && _dismantleToolPiece)
        {
            ZoneBlueprintToolPieceFactory.RefreshAreaDismantle(_dismantleToolPiece);
            return;
        }

        _dismantleToolPiece = ZoneBlueprintToolPieceFactory.CreateAreaDismantle(HomesteadCategory);
    }

    private static void EnsureSnapPointToolPiece()
    {
        if (_snapPointToolPiece != null && _snapPointToolPiece)
        {
            ZoneBlueprintToolPieceFactory.RefreshBlueprintSnapPoint(_snapPointToolPiece);
            return;
        }

        _snapPointToolPiece = ZoneBlueprintToolPieceFactory.CreateBlueprintSnapPoint(HomesteadCategory);
    }

    private static void EnsureStoreToolPiece()
    {
        if (_storeToolPiece != null && _storeToolPiece)
        {
            ZoneBlueprintToolPieceFactory.RefreshStore(_storeToolPiece);
            return;
        }

        _storeToolPiece = ZoneBlueprintToolPieceFactory.CreateStore(HomesteadCategory);
    }

    private static void EnsureDataFolderToolPiece()
    {
        if (_dataFolderToolPiece != null && _dataFolderToolPiece)
        {
            ZoneBlueprintToolPieceFactory.RefreshDataFolder(_dataFolderToolPiece);
            return;
        }

        _dataFolderToolPiece = ZoneBlueprintToolPieceFactory.CreateDataFolder(HomesteadCategory);
    }

    private static Piece? EnsureBlueprintPiece(string name, ZoneBlueprintFile? loadedBlueprint = null, bool queueMissingIcon = true)
    {
        if (BlueprintPieces.TryGetValue(name, out Piece cached) && cached)
        {
            if (loadedBlueprint != null)
            {
                UpdateBlueprintPiece(cached, name, loadedBlueprint, queueMissingIcon);
            }

            return cached;
        }

        ZoneBlueprintFile blueprint;
        if (loadedBlueprint != null)
        {
            blueprint = loadedBlueprint;
        }
        else if (!ZoneBlueprintCommands.TryLoadBlueprint(name, out blueprint))
        {
            return null;
        }

        Piece piece = ZoneBlueprintToolPieceFactory.CreateBlueprint(name, blueprint, HomesteadCategory, queueMissingIcon);
        BlueprintPieces[name] = piece;
        return piece;
    }

    private static void UpdateBlueprintPiece(Piece piece, string name, ZoneBlueprintFile blueprint, bool queueMissingIcon = true)
    {
        ZoneBlueprintToolPieceFactory.UpdateBlueprint(piece, name, blueprint, HomesteadCategory, queueMissingIcon);
    }

    [HarmonyPatch(typeof(PieceTable), nameof(PieceTable.UpdateAvailable))]
    private static class PieceTableUpdateAvailablePatch
    {
        [HarmonyPriority(Priority.High)]
        private static void Prefix(PieceTable __instance)
        {
            if (__instance != null && ZoneBlueprintHammerTable.LooksLike(__instance))
            {
                EnsureBlueprintPiecesInHammerTable(__instance);
                ZoneBlueprintHammerTable.EnsureAvailableCategorySlots(__instance);
                if (_forceHammerRefreshOnNextTableUpdate)
                {
                    _forceHammerRefreshOnNextTableUpdate = false;
                    RequestHammerTableRefresh();
                }
            }
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(PieceTable __instance)
        {
            if (__instance != null && ZoneBlueprintHammerTable.LooksLike(__instance))
            {
                EnsureBlueprintPiecesVisibleInHammerTable(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(Hud), nameof(Hud.UpdateBuild))]
    private static class HudUpdateBuildCategoryLabelPatch
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix()
        {
            Player? player = Player.m_localPlayer;
            PieceTable? table = player != null ? player.m_buildPieces : null;
            if (table != null && ZoneBlueprintHammerTable.LooksLike(table))
            {
                ZoneBlueprintHammerTable.EnsureCategoryLabels(table, HomesteadCategory, CategoryLabel);
            }
        }

    }

    [HarmonyPatch(typeof(Player), nameof(Player.UpdateKnownRecipesList))]
    private static class PlayerUpdateKnownRecipesListCleanupPatch
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Player __instance)
        {
            if (__instance == Player.m_localPlayer)
            {
                ZoneBlueprintHammerTable.SanitizeLocalPlayerTables(removeBlueprintPieces: true);
            }
        }
    }

    private static void DeactivateNormalBlueprintTools()
    {
        ZoneBlueprintSaveTool.Deactivate();
        ZoneAreaDismantleTool.Deactivate();
        ZoneBlueprintSnapPointTool.Deactivate();
        ZoneBlueprintPlacementTool.Deactivate();
    }

    private static void ActivateToolForMarker(Player player, ZoneBlueprintSaveToolMarker marker)
    {
        if (!GeneralConfig.CanUseTab) return;
        if (marker.Kind == ZoneBlueprintToolKind.AreaSave)
        {
            ZoneAreaDismantleTool.Deactivate();
            ZoneBlueprintSnapPointTool.Deactivate();
            ZoneBlueprintPlacementTool.Deactivate();
            ZoneBlueprintSaveTool.Activate(player);
        }
        else if (marker.Kind == ZoneBlueprintToolKind.AreaDismantle)
        {
            ZoneBlueprintSaveTool.Deactivate();
            ZoneBlueprintSnapPointTool.Deactivate();
            ZoneBlueprintPlacementTool.Deactivate();
            ZoneAreaDismantleTool.Activate(player);
        }
        else if (marker.Kind == ZoneBlueprintToolKind.BlueprintSnapPoint)
        {
            ZoneBlueprintSaveTool.Deactivate();
            ZoneAreaDismantleTool.Deactivate();
            ZoneBlueprintPlacementTool.Deactivate();
            ZoneBlueprintSnapPointTool.Activate(player);
        }
        else if (marker.Kind == ZoneBlueprintToolKind.Store)
        {
            ZoneBlueprintSaveTool.Deactivate();
            ZoneAreaDismantleTool.Deactivate();
            ZoneBlueprintSnapPointTool.Deactivate();
            ZoneBlueprintPlacementTool.Deactivate();
            ZoneBlueprintStore.Open();
        }
        else if (marker.Kind == ZoneBlueprintToolKind.Blueprint)
        {
            ZoneBlueprintSaveTool.Deactivate();
            ZoneAreaDismantleTool.Deactivate();
            ZoneBlueprintSnapPointTool.Deactivate();
            ZoneBlueprintPlacementTool.Activate(player, marker.BlueprintName);
        }
        else
        {
            DeactivateNormalBlueprintTools();
        }
    }

    private static bool TryHandleDataFolderIntent(ZoneBlueprintSaveToolMarker marker, bool oncePerSelection)
    {
        if (marker.Kind != ZoneBlueprintToolKind.DataFolder)
        {
            _dataFolderSelectionHandled = false;
            return false;
        }

        Player? player = Player.m_localPlayer;
        if (player != null && player.m_placementGhost != null)
        {
            Object.Destroy(player.m_placementGhost);
            player.m_placementGhost = null;
        }

        ZoneBlueprintStorePreviewTool.DeactivateActive();
        DeactivateNormalBlueprintTools();

        bool shouldOpen = !oncePerSelection ||
                          (!_dataFolderSelectionHandled && IsDataFolderNavigationInputDown());
        if (!shouldOpen)
        {
            return true;
        }

        _dataFolderSelectionHandled = true;
        Hud.HidePieceSelection();
        OpenBlueprintFolder();
        return true;
    }

    private static bool IsDataFolderNavigationInputDown()
    {
        return ZInput.GetButtonDown("JoyLStickLeft") ||
               ZInput.GetButtonDown("JoyLStickRight") ||
               ZInput.GetButtonDown("JoyLStickUp") ||
               ZInput.GetButtonDown("JoyLStickDown") ||
               ZInput.GetButtonDown("JoyDPadLeft") ||
               ZInput.GetButtonDown("JoyDPadRight") ||
               ZInput.GetButtonDown("JoyDPadUp") ||
               ZInput.GetButtonDown("JoyDPadDown");
    }

    private static void OpenBlueprintFolder()
    {
        string path = HomesteadPlugin.BlueprintStorageFullPath;
        try
        {
            path = Path.GetFullPath(path);
            Directory.CreateDirectory(path);

            if (Application.platform is RuntimePlatform.WindowsPlayer or RuntimePlatform.WindowsEditor)
            {
                Process? process = Process.Start(new ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true
                });
                process?.Dispose();
            }
            else
            {
                string pathWithSeparator = path.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                    ? path
                    : path + Path.DirectorySeparatorChar;
                Application.OpenURL(new Uri(pathWithSeparator).AbsoluteUri);
            }
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning($"Could not open blueprint folder '{path}': {ex}");
            Player.m_localPlayer?.Message(
                MessageHud.MessageType.Center,
                HomesteadLocalization.Text("hs_data_folder_open_failed"));
        }
    }

    private static bool IsPrimaryClickDownOrHeld()
    {
        return Input.GetMouseButtonDown(0) || Input.GetMouseButton(0) || ZInput.GetButton("Attack");
    }

    private static bool IsAnyBlueprintMenuModifierHeld()
    {
        return Input.GetKey(KeyCode.LeftAlt) ||
               Input.GetKey(KeyCode.RightAlt) ||
               Input.GetKey(KeyCode.LeftControl) ||
               Input.GetKey(KeyCode.RightControl) ||
               Input.GetKey(KeyCode.LeftShift) ||
               Input.GetKey(KeyCode.RightShift);
    }

    [HarmonyPatch(typeof(Hud), nameof(Hud.SetupPieceInfo))]
    private static class HudSetupBlueprintPieceInfoPatch
    {
        private static RectTransform? _expandedDescription;
        private static Vector2 _originalDescriptionOffsetMin;

        private static void Postfix(Hud __instance, Piece piece)
        {
            if (__instance == null)
            {
                return;
            }

            ZoneBlueprintSaveToolMarker? marker = GetMarker(piece);
            UpdateAreaDescriptionLayout(__instance, marker?.Kind);
        }

        private static void UpdateAreaDescriptionLayout(Hud hud, ZoneBlueprintToolKind? kind)
        {
            RectTransform? description = hud.m_pieceDescription != null ? hud.m_pieceDescription.rectTransform : null;
            bool expand = kind is ZoneBlueprintToolKind.AreaSave or ZoneBlueprintToolKind.AreaDismantle;
            if (expand && description != null && _expandedDescription == description)
            {
                return;
            }

            RestoreDescriptionLayout();
            if (!expand || description == null || description.parent is not RectTransform parent ||
                hud.m_requirementItems.Length == 0 || hud.m_requirementItems[0] == null ||
                hud.m_requirementItems[0].transform.parent is not RectTransform requirements)
            {
                return;
            }

            // These tools have no requirements. Use that row's lower edge while
            // keeping the description clear of the title and piece icon above it.
            Vector3 bottom = parent.InverseTransformPoint(
                requirements.TransformPoint(new Vector3(0f, requirements.rect.yMin, 0f)));
            float anchorBottom = parent.rect.yMin + parent.rect.height * description.anchorMin.y;
            _expandedDescription = description;
            _originalDescriptionOffsetMin = description.offsetMin;
            description.offsetMin = new Vector2(
                _originalDescriptionOffsetMin.x,
                Mathf.Min(_originalDescriptionOffsetMin.y, bottom.y - anchorBottom));
        }

        public static void RestoreDescriptionLayout()
        {
            if (_expandedDescription != null)
            {
                _expandedDescription.offsetMin = _originalDescriptionOffsetMin;
            }

            _expandedDescription = null;
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.SetSelectedPiece), new Type[] { typeof(Vector2Int) })]
    private static class PlayerSetSelectedPiecePatch
    {
        private static bool Prefix(Player __instance, Vector2Int p)
        {
            PieceTable table = __instance.m_buildPieces;
            if (table == null)
            {
                return true;
            }

            Piece piece = table.GetPiece(p);
            ZoneBlueprintSaveToolMarker? marker = GetMarker(piece);
            if (marker == null)
            {
                _dataFolderSelectionHandled = false;
                ZoneBlueprintStorePreviewTool.DeactivateActive();
                return true;
            }

            if (!GeneralConfig.CanUseTab) return false;

            if (TryHandleDataFolderIntent(marker, oncePerSelection: false))
            {
                return false;
            }

            if (marker.Kind == ZoneBlueprintToolKind.Blueprint && IsPrimaryClickDownOrHeld() && IsAnyBlueprintMenuModifierHeld())
            {
                return false;
            }

            ZoneBlueprintStorePreviewTool.DeactivateActive();
            table.SetSelected(p);
            __instance.m_placePressedTime = -9998f;
            ActivateToolForMarker(__instance, marker);

            Hud.HidePieceSelection();
            return false;
        }
    }

    [HarmonyPatch(typeof(Player), "SetupPlacementGhost")]
    private static class PlayerSetupPlacementGhostPatch
    {
        private static bool Prefix(Player __instance)
        {
            // Use the construction source before a ghost exists. ZenRedecorate's
            // GetSelectedPiece returns the moving ghost, which is not created yet.
            GameObject? prefab = __instance.m_buildPieces?.GetSelectedPrefab();
            ZoneBlueprintSaveToolMarker? marker = GetMarker(prefab ? prefab.GetComponent<Piece>() : null);
            if (marker == null)
            {
                _dataFolderSelectionHandled = false;
                ZoneBlueprintStorePreviewTool.DeactivateActive();
                ZoneBlueprintSaveTool.Deactivate();
                ZoneAreaDismantleTool.Deactivate();
                ZoneBlueprintSnapPointTool.Deactivate();
                ZoneBlueprintPlacementTool.Deactivate();
                return true;
            }

            if (!GeneralConfig.CanUseTab) return false;

            if (TryHandleDataFolderIntent(marker, oncePerSelection: true))
            {
                return false;
            }

            ZoneBlueprintStorePreviewTool.DeactivateActive();
            if (__instance.m_placementGhost != null)
            {
                Object.Destroy(__instance.m_placementGhost);
                __instance.m_placementGhost = null;
            }

            ActivateToolForMarker(__instance, marker);

            return false;
        }
    }
}
