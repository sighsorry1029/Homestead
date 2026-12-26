using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace Homestead;

internal sealed partial class ZoneBlueprintPlanAnchor : MonoBehaviour
{
    internal const string BlueprintNameKey = "hs_blueprint_name";
    private const string AnchorXKey = "hs_anchor_x";
    private const string AnchorYKey = "hs_anchor_y";
    private const string AnchorZKey = "hs_anchor_z";
    private const string AnchorRotXKey = "hs_anchor_rot_x";
    private const string AnchorRotYKey = "hs_anchor_rot_y";
    private const string AnchorRotZKey = "hs_anchor_rot_z";
    private const string AnchorRotWKey = "hs_anchor_rot_w";
    private const string ConfirmedKey = "hs_plan_confirmed";
    private const string MaterialPrefix = "hs_plan_material_";
    private const string RefundPayloadKey = "hs_plan_refund_payload";
    private const int RefundPayloadVersion = 1;
    private static readonly int BoardReady = Shader.PropertyToID("_Ready");
    private bool _boardLit;
    private float _nextDepositEffect;
    private bool _depositedDuringVisit;
    private const float CleanupCheckInterval = 30f;
    private const float FailedPlanReloadRetryInterval = 5f;
    private const float FailedPlanWarningInterval = 60f;
    private static int _lastConfirmInputFrame = -1;
    private static readonly HashSet<ZoneBlueprintPlanAnchor> ActiveAnchors = [];

    private ZNetView? _nview;
    private Container? _container;
    private WearNTear? _wearNTear;
    private ZoneBlueprintFile? _blueprint;
    private ZoneBlueprintCommands.BlueprintLoadPlan? _plan;
    private readonly HashSet<int> _built = [];
    private string _progressSnapshot = "";
    private string? _planIdentity;
    private bool _planMismatch;
    private List<ZoneBlueprintRequirement> _requirements = [];
    private int _totalMaterials;
    private List<ZoneBlueprintCraftingStationRequirement> _stationRequirements = [];
    private string _loadedBlueprintName = "";
    private readonly ZoneBlueprintGhostOwner _previewGhost = new();
    private readonly ZoneBlueprintGhostOwner _stationGhost = new();
    private readonly Dictionary<int, GameObject> _stationVisuals = new();
    private ZoneBlueprintPlanPreview? _planVisual;
    private bool _absorbing;
    private bool _refundStarted;
    private bool _confirmInProgress;
    private ZoneBlueprintConfirmation.Permit? _confirmationPermit;
    private bool _confirmationCommitted;
    private static readonly Func<Container, bool> LoadContainer = AccessTools.MethodDelegate<Func<Container, bool>>(
        AccessTools.Method(typeof(Container), "Load", Type.EmptyTypes));
    private bool _confirmationCanceled;
    private string? _lastReadySignature;
    private string _failedBlueprintName = "";
    private string _lastPlanLoadFailure = "";
    private string _requestedServerPreviewName = "";
    private int? _lastInventorySignatureHash;
    private float _nextCleanupCheck;
    private float _nextFailedPlanReloadAt;
    private float _nextFailedPlanWarningAt;

    internal static void NoteConfirmInputFrame()
    {
        _lastConfirmInputFrame = Time.frameCount;
    }

    internal static void RefreshCachedPlan(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        ActiveAnchors.RemoveWhere(static anchor => !anchor);
        foreach (ZoneBlueprintPlanAnchor anchor in ActiveAnchors.ToArray())
        {
            if (!string.Equals(anchor.GetBlueprintName(), name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            anchor.ClearLoadedPlan();
            anchor.ClearPlanLoadFailure();
            anchor.ClearPreview();
            if (anchor.ReloadPlan(force: true))
            {
                anchor.UpdatePreview();
            }
        }
    }

    private void Awake()
    {
        ActiveAnchors.Add(this);
        _nview = GetComponent<ZNetView>();
        _container = GetComponent<Container>();
        ZoneBlueprintChestLifecycle.RegisterTouchRpc(_nview, _container);
        _wearNTear = GetComponent<WearNTear>();
        if (_wearNTear != null)
        {
            _wearNTear.m_onDestroyed += OnDestroyed;
        }

        ZoneBlueprintChestZdoRegistry.Refresh(_nview != null && _nview.IsValid() ? _nview.GetZDO() : null);
        InvokeRepeating(nameof(Tick), 0.5f, 0.5f);
    }

    private void OnDestroy()
    {
        _confirmationCanceled = true;
        CraftFromCompat.Cancel(this);
        ActiveAnchors.Remove(this);
        ReleaseAzuCraftyBoxesContainer("PlanChest.OnDestroy");
        TryRefundDepositedMaterials("Unity.OnDestroy");
        ClearPreview();
    }

    public void SetPlan(string blueprintName, Vector3 anchor, Quaternion anchorRotation)
    {
        if (_nview == null || !_nview.IsValid())
        {
            return;
        }

        ZDO zdo = _nview.GetZDO();
        zdo.Set(BlueprintNameKey, blueprintName);
        zdo.Set(AnchorXKey, anchor.x);
        zdo.Set(AnchorYKey, anchor.y);
        zdo.Set(AnchorZKey, anchor.z);
        zdo.Set(AnchorRotXKey, anchorRotation.x);
        zdo.Set(AnchorRotYKey, anchorRotation.y);
        zdo.Set(AnchorRotZKey, anchorRotation.z);
        zdo.Set(AnchorRotWKey, anchorRotation.w);
        zdo.Set(ConfirmedKey, false);
        ZoneBlueprintChestLifecycle.Initialize(zdo);
        ReloadPlan(force: true);
        RebuildPreview();
    }

    public string GetPlanHoverText()
    {
        string name = GetBlueprintName();
        if (!ReloadPlan())
        {
            return HomesteadLocalization.MaybeLocalize(HomesteadLocalization.Text(
                _planMismatch ? "hs_blueprint_progress_mismatch" : "hs_blueprint_chest_data_missing"));
        }

        int missing = GetRequiredTotal() - GetDepositedTotal();
        bool staged = CanBuildInStages(_nview?.GetZDO(), BlueprintBuildCostPolicy.Capture(Player.m_localPlayer));
        bool finish = staged && missing == 0;
        string action = !staged ? "hs_blueprint_confirm_build" :
            finish ? "hs_blueprint_finish_remaining" : "hs_blueprint_progress_confirm";
        string text = HomesteadLocalization.Format("hs_blueprint_chest_header", name, _totalMaterials - missing, _totalMaterials);
        text += HomesteadLocalization.Format("hs_blueprint_progress_pieces", _built.Count, _plan!.Entries.Count);
        text += HomesteadLocalization.Format("hs_hover_action", "$KEY_Use", HomesteadLocalization.Text("hs_blueprint_open_materials")) + "\n";
        text += HomesteadLocalization.Format("hs_hover_action", FormatShortcut(BlueprintConfig.ChestConfirmHotkey),
            HomesteadLocalization.Text(action)) + "\n";
        if (finish)
            text += HomesteadLocalization.Text("hs_blueprint_finish_warning") + "\n";

        return Localization.instance.Localize(text);
    }

    public bool TryConfirm(Player player)
    {
        if (CraftFromCompat.IsBlocked(this) && !CraftFromCompat.IsAvailable) return true;
        if (_nview == null || !_nview.IsValid())
        {
            return true;
        }

        ZDO? zdo = _nview.GetZDO();
        if (zdo == null || zdo.GetBool(ConfirmedKey, false))
        {
            return true;
        }

        if (player.GetPlayerID() == 0L)
        {
            return true;
        }

        if (Busy || CraftFromCompat.IsBusy(this) || (_container && _container!.IsInUse()))
        {
            Message(player, HomesteadLocalization.Text("hs_blueprint_confirmation_in_progress"), MessageHud.MessageType.Center);
            return true;
        }

        StartConfirmation(player, zdo, automatic: false);
        return true;
    }

    internal void BeginMaterialVisit()
    {
        _materialCursor = null;
        _depositedDuringVisit = false;
    }

    internal void EndMaterialVisit()
    {
        _materialCursor = null;
        Player player = Player.m_localPlayer;
        if (Busy || !CanBuildAutomatically(player)) return;
        ZDO chest = _nview!.GetZDO();
        if (chest.GetBool(ConfirmedKey) || !CanBuildInStages(chest, BlueprintBuildCostPolicy.Capture(player))) return;
        if (!_depositedDuringVisit && _container!.GetInventory().NrOfItems() == 0) return;
        if (!ReloadPlan() || !TryGetAnchorTransform(out _, out _)) return;

        // A normal inventory transfer can close before the next absorption tick.
        AbsorbContainerMaterials();
        if (!_depositedDuringVisit) return;
        _depositedDuringVisit = false;
        if (_container!.GetInventory().NrOfItems() != 0) return;
        StartConfirmation(player, chest, automatic: true);
    }

    private bool CanBuildAutomatically(Player player, CraftingStation? placedStation = null) =>
        player && player == Player.m_localPlayer && player.GetPlayerID() != 0 && !player.IsDead() &&
        !player.IsTeleporting() && !player.InCutscene() && (player.transform.position - transform.position).sqrMagnitude <= 100f &&
        _nview && _nview!.IsValid() && _nview.IsOwner() && _container && !_container!.IsInUse() &&
        !CraftFromCompat.IsBusy(this) && !CraftFromCompat.IsBlocked(this) &&
        (placedStation is null || CanUsePlacedStation(player, placedStation));

    private void StartConfirmation(Player player, ZDO zdo, bool automatic, CraftingStation? placedStation = null)
    {
        _confirmationCanceled = false;
        _confirmationCommitted = false;
        _confirmInProgress = true;
        HomesteadPlugin.Instance.StartCoroutine(ConfirmWithPermit(player, zdo, automatic, placedStation));
    }

    private IEnumerator ConfirmWithPermit(Player player, ZDO zdo, bool automatic, CraftingStation? placedStation)
    {
        string requestedName = zdo.GetString(BlueprintNameKey, "");
        var originalPlan = _plan;
        var ownerRevision = zdo.OwnerRevision;
        try
        {
            // A pull on confirm must not turn a partial-build prompt into an unchecked finish.
            bool finishRequested = !automatic && CanBuildInStages(zdo, BlueprintBuildCostPolicy.Capture(player)) &&
                ReloadPlan() && GetDepositedTotal() == GetRequiredTotal();
            _confirmationPermit = ZoneBlueprintConfirmation.Begin(zdo);
            if (_confirmationPermit == null)
            {
                Message(player, HomesteadLocalization.Text("hs_blueprint_confirmation_in_progress"), MessageHud.MessageType.Center);
                yield break;
            }
            float deadline = Time.realtimeSinceStartup + 10f;
            while (!_confirmationPermit.Answered && !_confirmationCanceled && Time.realtimeSinceStartup < deadline)
                yield return null;
            if (_confirmationCanceled || !_confirmationPermit.IsValid || !_nview || !_nview.IsValid())
            {
                Message(player, HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete"), MessageHud.MessageType.Center);
                yield break;
            }
            if (automatic)
            {
                // Automatic builds spend only the existing ledger. Never acquire ownership, pull
                // more items or fall back to an all-at-once confirmation on this path.
                if (!CanBuildAutomatically(player, placedStation) || _plan != originalPlan || zdo.OwnerRevision != ownerRevision ||
                    !TryGetAnchorTransform(out var position, out var orientation)) yield break;
                var closePolicy = BlueprintBuildCostPolicy.Capture(player);
                if (CanBuildInStages(zdo, closePolicy) && RefreshProgress())
                    yield return ConfirmStages(player, zdo, requestedName, position, orientation, closePolicy, automatic: true, placedStation);
                yield break;
            }
            if (CraftFromCompat.IsAvailable)
            {
                bool? pulled = null;
                if (!BeginCraftFromPull(player, success => pulled = success))
                {
                    Message(player, HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete"), MessageHud.MessageType.Center);
                    yield break;
                }
                while (!pulled.HasValue && this && player && !_confirmationCanceled && CraftFromCompat.IsBusy(this))
                    yield return null;
                if (pulled != true || _confirmationCanceled || !_confirmationPermit.IsValid)
                    yield break;
            }
            else if (!_nview.IsOwner()) _nview.ClaimOwnership();
            if (player == null || this == null || _nview == null || !_nview.IsValid() || GetBlueprintName() != requestedName) yield break;
            if (!_nview.IsOwner())
            {
                Message(player, HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete"), MessageHud.MessageType.Center);
                yield break;
            }
            if (_container != null) LoadContainer(_container);
            Touch();
            string name = GetBlueprintName();
            if (!ReloadPlan() || _blueprint == null || !TryGetAnchorTransform(out Vector3 anchor, out Quaternion rotation))
            {
                Message(player, HomesteadLocalization.Format("hs_blueprint_not_available", name), MessageHud.MessageType.Center);
                yield break;
            }
            AbsorbContainerMaterials();
            if (_container != null && _container.GetInventory().NrOfItems() != 0)
            {
                Message(player, HomesteadLocalization.Text("hs_blueprint_clear_chest_before_confirm"), MessageHud.MessageType.Center);
                yield break;
            }
            // An installed but unavailable CraftFrom must not fall back to a second provider.
            if (!CraftFromCompat.IsInstalled) PullMaterialsOnConfirm(player);
            if (!CanContinueConfirmation(name, anchor, rotation) || !RefreshProgress())
            {
                Message(player, HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete"), MessageHud.MessageType.Center);
                yield break;
            }
            var policy = BlueprintBuildCostPolicy.Capture(player);
            if (CanBuildInStages(zdo, policy))
                yield return ConfirmStages(player, zdo, name, anchor, rotation, policy, finishRequested: finishRequested);
            else
                yield return ConfirmAsync(player, name, _blueprint, anchor, rotation, GetDepositedMaterials());
        }
        finally
        {
            if (!automatic) CraftFromCompat.Cancel(this);
            if (_confirmationPermit != null) ZoneBlueprintConfirmation.End(_confirmationPermit, _confirmationCommitted);
            _confirmationPermit = null;
            _confirmInProgress = false;
        }
    }

    private IEnumerator ConfirmAsync(
        Player player,
        string name,
        ZoneBlueprintFile blueprint,
        Vector3 anchorPosition,
        Quaternion anchorRotation,
        Dictionary<string, int> deposited)
    {
        HomesteadCommandResult result = HomesteadCommandResult.Fail(HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete"));
        if (_built.Count > 0)
        {
            // Keep the original file and all ordinals intact for every other chest.
            blueprint = new ZoneBlueprintFile
            {
                Name = blueprint.Name, TerrainContacts = blueprint.TerrainContacts, SnapPoints = blueprint.SnapPoints,
                Entries = _plan!.Entries.Where((_, i) => !_built.Contains(i)).Select(e => e.Entry).ToList()
            };
        }
        yield return ZoneBlueprintCommands.FinalizeBlueprintPlanAsync(
                name,
                blueprint,
                player,
                anchorPosition,
                anchorRotation,
                transform.position,
                deposited,
                BlueprintBuildCostPolicy.Capture(player),
                _confirmationPermit!.Creator,
                string.IsNullOrEmpty(_confirmationPermit.CreatorName) && _confirmationPermit.Creator == player.GetPlayerID()
                    ? player.GetPlayerName() : _confirmationPermit.CreatorName,
                _confirmationPermit.CreatorPlatformIndex,
                () => CanContinueConfirmation(name, anchorPosition, anchorRotation),
                () => TryCommitConfirmation(name, anchorPosition, anchorRotation),
                value => result = value);

        if (!result.Success)
        {
            Message(player, result.Message, MessageHud.MessageType.Center);
            yield break;
        }

        CompleteCommittedConfirmation();
        Message(player, result.Message, MessageHud.MessageType.TopLeft);
    }

    private void Tick()
    {
        if (CraftFromCompat.IsBusy(this) || CraftFromCompat.IsBlocked(this)) return;
        if (_nview == null || !_nview.IsValid())
        {
            return;
        }

        if (_nview.GetZDO()?.GetBool(ConfirmedKey, false) == true)
        {
            if (_nview.IsOwner())
            {
                _nview.Destroy();
            }

            return;
        }

        if (_confirmInProgress) return;
        if (!ReloadPlan())
        {
            return;
        }

        if (_nview.IsOwner() && !_confirmInProgress)
        {
            AbsorbContainerMaterials();
            TouchWhenInventoryChanged();
            CheckAutoCleanup();
        }

        UpdatePreview();
    }

    public void Touch()
    {
        ZoneBlueprintChestLifecycle.Touch(_nview);
    }

    private void TouchWhenInventoryChanged()
    {
        if (ZoneBlueprintChestLifecycle.ObserveInventoryChange(_container?.m_inventory, ref _lastInventorySignatureHash))
        {
            Touch();
        }
    }

    private void CheckAutoCleanup()
    {
        if (Time.time < _nextCleanupCheck)
        {
            return;
        }

        _nextCleanupCheck = Time.time + CleanupCheckInterval;
        ZDO? zdo = _nview?.GetZDO();
        if (!ZoneBlueprintChestLifecycle.IsExpired(zdo, BlueprintConfig.ChestTimeoutMinutes) ||
            HasRetainedMaterials())
        {
            return;
        }

        _nview?.Destroy();
    }

    private bool HasRetainedMaterials()
    {
        if (_nview?.GetZDO()?.GetInt(RevisionKey) > 0 || _nview?.GetZDO()?.GetInt(BuiltCountKey) > 0 || _confirmInProgress) return true;
        if ((_container?.m_inventory?.NrOfItems() ?? 0) > 0)
        {
            return true;
        }

        if (GetDepositedTotal() > 0)
        {
            return true;
        }

        return ReadRefundMaterials().Any(material => material.Amount > 0);
    }

    private bool ReloadPlan(bool force = false)
    {
        string name = GetBlueprintName();
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        if (!force && _plan != null && string.Equals(_loadedBlueprintName, name, StringComparison.OrdinalIgnoreCase))
        {
            return RefreshProgress();
        }

        if (ShouldSkipFailedPlanReload(name, force))
        {
            return false;
        }

        if (!TryGetAnchorTransform(out Vector3 anchorPosition, out Quaternion anchorRotation))
        {
            ClearLoadedPlan();
            ClearPreview();
            return false;
        }

        if (ZNet.instance != null &&
            !ZNet.instance.IsServer() &&
            !string.Equals(_requestedServerPreviewName, name, StringComparison.OrdinalIgnoreCase))
        {
            _requestedServerPreviewName = name;
            ZoneBlueprintPlanRpc.RequestPreview(name, refreshCached: true);
        }

        try
        {
            ZoneBlueprintFile blueprint = ZoneBlueprintCommands.LoadBlueprintForPlan(name);
            ZoneBlueprintCommands.BlueprintLoadPlan plan = ZoneBlueprintCommands.CreateLoadPlanForBlueprint(blueprint, anchorPosition, anchorRotation);
            ApplyLoadedPlan(name, blueprint, plan);
            return !_planMismatch;
        }
        catch (Exception localEx) when (ZoneBlueprintPlanRpc.TryGetCachedPreview(name, out ZoneBlueprintFile serverPreview))
        {
            try
            {
                ZoneBlueprintCommands.BlueprintLoadPlan plan = ZoneBlueprintCommands.CreateLoadPlanForBlueprint(serverPreview, anchorPosition, anchorRotation);
                ApplyLoadedPlan(name, serverPreview, plan);
                return !_planMismatch;
            }
            catch (Exception previewEx)
            {
                RecordPlanLoadFailure(name, $"Failed to load Homestead server blueprint preview '{name}': {previewEx.Message} (local: {localEx.Message})", logWarning: true);
            }

            ClearLoadedPlan();
            ClearPreview();
            return false;
        }
        catch (Exception ex)
        {
            ZoneBlueprintPlanRpc.RequestPreview(name);
            RecordPlanLoadFailure(name, $"Failed to load Homestead blueprint plan '{name}': {ex.Message}", logWarning: !ZoneBlueprintPlanRpc.IsPreviewPending(name));

            ClearLoadedPlan();
            ClearPreview();
            return false;
        }
    }

    private void ApplyLoadedPlan(
        string name,
        ZoneBlueprintFile blueprint,
        ZoneBlueprintCommands.BlueprintLoadPlan plan)
    {
        ClearPreview();
        _blueprint = blueprint;
        _plan = plan;
        _planIdentity = null;
        RefreshProgress(force: true);
        // Hover counts include spent materials. The inventory only exposes the remaining balance.
        _totalMaterials = _built.Count == 0 ? GetRequiredTotal() :
            ZoneBlueprintCommands.CollectRequirements(plan).Sum(cost => cost.Amount);
        _loadedBlueprintName = name;
        _lastReadySignature = null;
        ClearPlanLoadFailure();
    }

    private void ClearLoadedPlan()
    {
        SetBoardLit(false);
        _blueprint = null;
        _plan = null;
        _requirements = [];
        _totalMaterials = 0;
        _stationRequirements = [];
        _loadedBlueprintName = "";
        _lastReadySignature = null;
    }

    private bool ShouldSkipFailedPlanReload(string name, bool force)
    {
        if (force || _plan != null || !string.Equals(_failedBlueprintName, name, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return Time.realtimeSinceStartup < _nextFailedPlanReloadAt;
    }

    private void RecordPlanLoadFailure(string name, string message, bool logWarning)
    {
        float now = Time.realtimeSinceStartup;
        bool messageChanged = !string.Equals(_lastPlanLoadFailure, message, StringComparison.Ordinal);
        _failedBlueprintName = name;
        _lastPlanLoadFailure = message;
        _nextFailedPlanReloadAt = now + FailedPlanReloadRetryInterval;

        if (!logWarning || (!messageChanged && now < _nextFailedPlanWarningAt))
        {
            return;
        }

        HomesteadPlugin.HomesteadLogger.LogWarning(message);
        _nextFailedPlanWarningAt = now + FailedPlanWarningInterval;
    }

    private void ClearPlanLoadFailure()
    {
        _failedBlueprintName = "";
        _lastPlanLoadFailure = "";
        _nextFailedPlanReloadAt = 0f;
        _nextFailedPlanWarningAt = 0f;
    }

    private void AbsorbContainerMaterials()
    {
        if (_container?.m_inventory == null || _absorbing || CraftFromCompat.IsBusy(this) || CraftFromCompat.IsBlocked(this))
        {
            return;
        }

        if (_container.m_inventory.GetAllItems().Count == 0)
        {
            return;
        }

        _absorbing = true;
        ZoneMaterialEscrow.AbsorbResult result;
        try
        {
            result = CreateMaterialSession().AbsorbUnexpectedInventoryItems(_container.m_inventory, transform.position, preferInventory: false,
                skip: CraftFromCompat.IsAvailable ? item => !CraftFromCompat.IsPlainItem(item) : null,
                exactPrefabs: CraftFromCompat.IsAvailable);
        }
        finally
        {
            _absorbing = false;
        }

        if (result.Changed)
        {
            _container.Save();
            _lastReadySignature = null;
            Touch();
            OnMaterialsDeposited(result.Accepted);
        }
    }

    public bool TryAcceptMaterialFromInventory(Inventory sourceInventory, ItemDrop.ItemData item, int requestedAmount, bool message)
    {
        if (Busy || !ReloadPlan()) return false;
        if (_nview == null || !_nview.IsValid() || !_nview.IsOwner() || CraftFromCompat.IsBusy(this) || CraftFromCompat.IsBlocked(this)) return false;
        int accepted = AcceptMaterialFromInventory(sourceInventory, item, requestedAmount);
        if (accepted > 0)
        {
            _container?.Save();
            _lastReadySignature = null;
            Touch();
            OnMaterialsDeposited(accepted);
            if (message && Player.m_localPlayer != null && accepted < requestedAmount)
            {
                Player.m_localPlayer.Message(MessageHud.MessageType.Center, HomesteadLocalization.Format("hs_blueprint_accepted_excess_inventory", accepted));
            }

            return true;
        }

        if (message && Player.m_localPlayer != null)
        {
            Player.m_localPlayer.Message(MessageHud.MessageType.Center, HomesteadLocalization.Text("hs_blueprint_material_not_needed"));
        }

        return false;
    }

    public bool TryAcceptAllFromPlayer(Player player)
    {
        if (Busy || !ReloadPlan()) return false;
        if (player == null || _nview == null || !_nview.IsValid() || !_nview.IsOwner() || CraftFromCompat.IsBusy(this) || CraftFromCompat.IsBlocked(this))
        {
            return false;
        }

        int accepted = AcceptAllFromPlayerInventory(player);

        if (accepted > 0)
        {
            _container?.Save();
            _lastReadySignature = null;
            Touch();
            OnMaterialsDeposited(accepted);
            player.Message(MessageHud.MessageType.Center, HomesteadLocalization.Format("hs_blueprint_accepted_materials", accepted));
            return true;
        }

        player.Message(MessageHud.MessageType.Center, HomesteadLocalization.Text("hs_blueprint_no_matching_materials"));
        return false;
    }

    private void PullMaterialsOnConfirm(Player player)
    {
        if (!player || !_nview || !_nview.IsValid() || !_nview.IsOwner() || !ReloadPlan()) return;

        int playerAccepted = AcceptAllFromPlayerInventory(player);
        int containerAccepted = PullFromAzuCraftyBoxes();
        int total = ZoneMaterialEscrow.AddAmountsSaturating(playerAccepted, containerAccepted);
        if (total == 0) return;

        _container?.Save();
        _lastReadySignature = null;
        Touch();
        OnMaterialsDeposited(total);
        player.Message(MessageHud.MessageType.TopLeft,
            HomesteadLocalization.Format("hs_blueprint_pulled_materials", total, playerAccepted, containerAccepted));
    }

    private bool BeginCraftFromPull(Player player, Action<bool> completed)
    {
        if (!player || !_nview || !_nview.IsValid() || !_container || !ReloadPlan() || _confirmationCanceled) return false;
        string name = GetBlueprintName();
        return CraftFromCompat.Begin(this, player,
            () => CreateMaterialSession().GetMissingAfterInventory(_container.GetInventory(), CraftFromCompat.IsPlainItem),
            () => !_confirmationCanceled && _confirmationPermit?.IsValid == true && GetBlueprintName() == name,
            amounts =>
            {
                ZoneMaterialEscrow.Session session = CreateMaterialSession();
                session.AcceptAllNeeded(_container.GetInventory(), item => !CraftFromCompat.IsPlainItem(item), exactPrefabs: true);
                return session.AcceptPulledByPrefab(amounts);
            },
            () => { _lastReadySignature = null; _lastInventorySignatureHash = null; },
            (amount, status) =>
            {
                bool success = CraftFromCompat.Succeeded(status);
                if (success)
                {
                    _lastReadySignature = null;
                    _lastInventorySignatureHash = null;
                    Touch();
                    if (amount > 0)
                    {
                        OnMaterialsDeposited(amount);
                        player.Message(MessageHud.MessageType.TopLeft,
                            HomesteadLocalization.Format("hs_blueprint_accepted_materials", amount));
                    }
                }
                else Message(player, HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete"), MessageHud.MessageType.Center);
                completed(success);
            });
    }

    private int PullFromAzuCraftyBoxes()
    {
        if (_nview == null || !_nview.IsValid() || !_nview.IsOwner() || CraftFromCompat.IsBusy(this) ||
            CraftFromCompat.IsBlocked(this) || !ReloadPlan())
        {
            return 0;
        }

        ZoneMaterialEscrow.Session session = CreateMaterialSession();
        return AzuCraftyBoxesCompat.PullMissingMaterials(this, session.GetMissingRequirements(),
            (requirement, amount) => session.AcceptPulled(requirement, amount));
    }

    private int AcceptAllFromPlayerInventory(Player player)
    {
        Inventory inventory = player.GetInventory();
        return CreateMaterialSession().AcceptAllNeeded(
            inventory,
            item => item.m_shared.m_questItem || player.IsItemEquiped(item));
    }

    private int AcceptMaterialFromInventory(Inventory sourceInventory, ItemDrop.ItemData item, int requestedAmount)
    {
        if (_nview == null || !_nview.IsValid() || sourceInventory == null || item == null || requestedAmount <= 0)
        {
            return 0;
        }

        return CreateMaterialSession().AcceptNeededOnly(sourceInventory, item, requestedAmount);
    }

    private void AcceptMaterialAmount(ZoneBlueprintRequirement requirement, int amount)
    {
        if (_nview == null || !_nview.IsValid() || !_nview.IsOwner() || CraftFromCompat.IsBlocked(this))
            throw new InvalidOperationException("Blueprint material ledger lost authority.");
        if (amount <= 0)
        {
            return;
        }

        SetDeposited(requirement.ItemName, GetDeposited(requirement.ItemName) + amount);
        AddRefundMaterial(requirement, amount);
    }

    private void OnMaterialsDeposited(int amount)
    {
        if (amount <= 0) return;
        if (!_confirmInProgress) _depositedDuringVisit = true;
        if (Time.unscaledTime < _nextDepositEffect) return;
        _nextDepositEffect = Time.unscaledTime + .15f;
        BlueprintChestAssets.Play(transform.position, transform.rotation, finished: false);
    }

    private bool HasAllMaterials()
    {
        foreach (var requirement in _requirements)
            if (GetDeposited(requirement.ItemName) < requirement.Amount) return false;
        return _requirements.Count > 0;
    }

    private void SetBoardLit(bool lit)
    {
        if (_boardLit == lit || !MaterialMan.instance) return;
        // Share WearNTear's property block so highlights do not erase the drawing.
        if (lit) MaterialMan.instance.SetValue<float>(gameObject, BoardReady, 1f);
        else MaterialMan.instance.ResetValue(gameObject, BoardReady);
        _boardLit = lit;
    }

    private void UpdatePreview()
    {
        if (Player.m_localPlayer == null || _blueprint == null || _plan == null)
        {
            return;
        }

        SetBoardLit(HasAllMaterials());
        if (_planVisual) _planVisual!.SetColor(BlueprintConfig.PreviewGhostColor);
        if (!TryGetAnchorTransform(out Vector3 anchorPosition, out Quaternion anchorRotation))
        {
            ClearPreview();
            return;
        }

        HashSet<int> readyEntries = GetReadyEntryIndices(out string readySignature);
        if (_previewGhost.HasRoot && _planVisual && _planVisual!.SettingsMatch &&
            string.Equals(readySignature, _lastReadySignature, StringComparison.Ordinal))
        {
            _previewGhost.SetTransform(anchorPosition, anchorRotation);
            return;
        }

        RebuildPreview(readyEntries, readySignature, anchorPosition, anchorRotation);
    }

    private void RebuildPreview(HashSet<int>? readyEntries = null, string? readySignature = null, Vector3? anchorPosition = null, Quaternion? anchorRotation = null)
    {
        if (Player.m_localPlayer == null || _blueprint == null || _plan == null)
        {
            return;
        }

        Vector3 resolvedAnchorPosition = default;
        Quaternion resolvedAnchorRotation = default;
        if ((!anchorPosition.HasValue || !anchorRotation.HasValue) &&
            !TryGetAnchorTransform(out resolvedAnchorPosition, out resolvedAnchorRotation))
        {
            ClearPreview();
            return;
        }

        Vector3 previewAnchor = anchorPosition ?? resolvedAnchorPosition;
        Quaternion previewRotation = anchorRotation ?? resolvedAnchorRotation;
        if (readyEntries == null || !_planVisual)
        {
            readyEntries ??= GetReadyEntryIndices(out readySignature);
            ClearPreview();
            GameObject root = _previewGhost.CreateEmpty($"HomesteadPlanPreview_{GetBlueprintName()}");
            _planVisual = root.AddComponent<ZoneBlueprintPlanPreview>();
            _planVisual.Initialize(_plan.Entries, readyEntries, BlueprintConfig.PreviewGhostColor, _built);
            RebuildStationPreview();
        }
        else
        {
            _planVisual!.SetReady(readyEntries, _built);
            UpdateStationPreview();
        }
        _previewGhost.SetTransform(previewAnchor, previewRotation);
        _lastReadySignature = readySignature;
    }

    private void ClearPreview()
    {
        _previewGhost.Destroy();
        _planVisual = null;
        _stationGhost.Destroy();
        _stationVisuals.Clear();
    }

    private void RebuildStationPreview()
    {
        if (_blueprint == null || _stationRequirements.Count == 0)
        {
            return;
        }

        _stationGhost.CreateEmpty($"HomesteadPlanStationPreview_{GetBlueprintName()}");
        UpdateStationPreview();
    }

    private void UpdateStationPreview()
    {
        if (!_stationGhost.HasRoot) return;
        Vector3 chestPosition = transform.position;
        Quaternion chestRotation = transform.rotation;
        float step = 360f / _stationRequirements.Count;
        for (int i = 0; i < _stationRequirements.Count; i++)
        {
            if (!_stationVisuals.TryGetValue(i, out var visual) || !visual)
            {
                string name = _stationRequirements[i].PrefabName;
                GameObject? prefab = FindPrefab(name);
                if (!prefab) continue;
                visual = ZoneBlueprintVisuals.CreatePrefabVisualRoot(prefab!, $"HomesteadStationGhost_{name}");
                visual.transform.SetParent(_stationGhost.Root!.transform, true);
                _stationGhost.ApplyMaterial(visual, Color.white);
                _stationVisuals[i] = visual;
            }
            Vector3 localOffset = Quaternion.Euler(0f, step * i, 0f) * new Vector3(0f, 0f, -2.75f);
            Vector3 position = chestPosition + chestRotation * localOffset;
            position.y = HomesteadTerrainSupport.SampleGroundY(position.x, position.z, chestPosition.y);
            visual.transform.position = position;
            visual.transform.rotation = chestRotation * Quaternion.Euler(0f, 180f + step * i, 0f);
        }
    }

    private static GameObject? FindPrefab(string prefabName)
    {
        if (string.IsNullOrWhiteSpace(prefabName))
        {
            return null;
        }

        return ZNetScene.instance?.GetPrefab(prefabName) ?? HomesteadPrefabs.Instance.GetPrefab(prefabName) ?? ObjectDB.instance?.GetItemPrefab(prefabName);
    }

    private HashSet<int> GetReadyEntryIndices(out string signature)
    {
        HashSet<int> readyEntries = [];
        if (_plan == null || CanBuildInStages(_nview?.GetZDO(), BlueprintBuildCostPolicy.Capture(Player.m_localPlayer)))
        {
            signature = "";
            return readyEntries;
        }

        Dictionary<string, int> budget = GetDepositedMaterials();
        if (!TryGetAnchorTransform(out Vector3 anchor, out _))
        {
            signature = "";
            return readyEntries;
        }

        IEnumerable<(ZoneBlueprintCommands.BlueprintLoadEntry Entry, int Index)> orderedEntries = _plan.Entries
            .Select((entry, index) => (entry, index))
            .OrderBy(item => item.entry.Position.y)
            .ThenBy(item =>
            {
                Vector3 delta = item.entry.Position - anchor;
                return delta.x * delta.x + delta.z * delta.z;
            })
            .ThenBy(item => item.index);

        foreach ((ZoneBlueprintCommands.BlueprintLoadEntry entry, int index) in orderedEntries)
        {
            if (_built.Contains(index)) continue;
            Dictionary<string, ZoneBlueprintRequirement> entryRequirements = ZoneBlueprintCommands.GetEntryRequirements(entry);
            if (entryRequirements.Values.Any(requirement =>
                    !budget.TryGetValue(requirement.ItemName, out int available) ||
                    available < requirement.Amount))
            {
                continue;
            }

            foreach (ZoneBlueprintRequirement requirement in entryRequirements.Values)
            {
                budget[requirement.ItemName] -= requirement.Amount;
            }

            readyEntries.Add(index);
        }

        signature = string.Join(",", readyEntries.OrderBy(index => index));
        return readyEntries;
    }

    public List<ZoneBlueprintRequirement> GetMissingRequirementList()
    {
        return CreateMaterialSession().GetMissingRequirements();
    }

    private int GetRequiredTotal()
    {
        return _requirements.Sum(requirement => requirement.Amount);
    }

    private int GetDepositedTotal()
    {
        return _requirements.Sum(requirement => Mathf.Min(requirement.Amount, GetDeposited(requirement.ItemName)));
    }

    private Dictionary<string, int> GetDepositedMaterials()
    {
        Dictionary<string, int> materials = [];
        foreach (ZoneBlueprintRequirement requirement in _requirements)
        {
            materials[requirement.ItemName] = GetDeposited(requirement.ItemName);
        }

        return materials;
    }

    private int GetDeposited(string itemName)
    {
        return _nview?.GetZDO() != null
            ? _nview.GetZDO().GetInt(MaterialPrefix + itemName, 0)
            : 0;
    }

    private ZoneMaterialEscrow.Session CreateMaterialSession()
    {
        return new ZoneMaterialEscrow.Session(_requirements, GetDeposited, AcceptMaterialAmount);
    }

    private void SetDeposited(string itemName, int amount)
    {
        _nview?.GetZDO()?.Set(MaterialPrefix + itemName, Mathf.Max(0, amount));
    }

    private void ClearDepositedMaterials()
    {
        foreach (ZoneBlueprintRequirement requirement in _requirements)
        {
            SetDeposited(requirement.ItemName, 0);
        }

        ClearRefundMaterials();
    }

    private void AddRefundMaterial(ZoneBlueprintRequirement requirement, int amount)
    {
        if (amount <= 0 || _nview?.GetZDO() == null)
        {
            return;
        }

        List<RefundMaterial> materials = ReadRefundMaterials();
        RefundMaterial? material = materials.FirstOrDefault(item => item.ItemName == requirement.ItemName);
        if (material == null)
        {
            material = new RefundMaterial
            {
                ItemName = requirement.ItemName,
                PrefabName = requirement.PrefabName
            };
            materials.Add(material);
        }

        if (string.IsNullOrWhiteSpace(material.PrefabName))
        {
            material.PrefabName = requirement.PrefabName;
        }

        material.Amount = ZoneMaterialEscrow.AddAmountsSaturating(material.Amount, amount);
        WriteRefundMaterials(materials);
    }

    private List<RefundMaterial> ReadRefundMaterials()
    {
        return DecodeRefund(_nview?.GetZDO()?.GetString(RefundPayloadKey, "") ?? "");
    }

    private static List<RefundMaterial> DecodeRefund(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return [];
        }

        try
        {
            ZPackage package = new(payload);
            int version = package.ReadInt();
            if (version != RefundPayloadVersion)
            {
                return [];
            }

            int count = package.ReadInt();
            if (count < 0 || count > package.Size() / 6) return [];
            List<RefundMaterial> materials = new(count);
            for (int i = 0; i < count; i++)
            {
                materials.Add(new RefundMaterial
                {
                    ItemName = package.ReadString(),
                    PrefabName = package.ReadString(),
                    Amount = package.ReadInt()
                });
            }

            return materials;
        }
        catch (Exception)
        {
            return [];
        }
    }

    private void WriteRefundMaterials(IEnumerable<RefundMaterial> materials)
    {
        ZDO? zdo = _nview?.GetZDO();
        if (zdo == null)
        {
            return;
        }

        zdo.Set(RefundPayloadKey, EncodeRefund(materials));
    }

    private static string EncodeRefund(IEnumerable<RefundMaterial> materials)
    {
        List<RefundMaterial> activeMaterials = materials
            .Where(item => item.Amount > 0 && !string.IsNullOrWhiteSpace(item.ItemName))
            .OrderBy(item => item.ItemName, StringComparer.Ordinal)
            .ToList();

        if (activeMaterials.Count == 0)
        {
            return "";
        }

        ZPackage package = new();
        package.Write(RefundPayloadVersion);
        package.Write(activeMaterials.Count);
        foreach (RefundMaterial material in activeMaterials)
        {
            package.Write(material.ItemName);
            package.Write(material.PrefabName);
            package.Write(material.Amount);
        }

        return package.GetBase64();
    }

    private void ClearRefundMaterials()
    {
        _nview?.GetZDO()?.Set(RefundPayloadKey, "");
    }

    private string GetBlueprintName()
    {
        return _nview?.GetZDO() != null
            ? _nview.GetZDO().GetString(BlueprintNameKey, "")
            : "";
    }

    private bool TryGetAnchorTransform(out Vector3 position, out Quaternion rotation)
    {
        position = default;
        rotation = default;
        if (_nview?.GetZDO() == null)
        {
            return false;
        }

        return TryReadAnchor(_nview.GetZDO(), out position, out rotation);
    }

    private static bool TryReadAnchor(ZDO zdo, out Vector3 position, out Quaternion rotation)
    {
        position = new Vector3(
            ReadRequiredFloat(zdo, AnchorXKey),
            ReadRequiredFloat(zdo, AnchorYKey),
            ReadRequiredFloat(zdo, AnchorZKey));
        rotation = new Quaternion(
            ReadRequiredFloat(zdo, AnchorRotXKey),
            ReadRequiredFloat(zdo, AnchorRotYKey),
            ReadRequiredFloat(zdo, AnchorRotZKey),
            ReadRequiredFloat(zdo, AnchorRotWKey));
        return ZoneTransformPayload.IsFinite(position) && ZoneTransformPayload.IsFinite(rotation);
    }

    private static float ReadRequiredFloat(ZDO zdo, string key)
    {
        return zdo.GetFloat(key, float.NaN);
    }

    private void OnDestroyed()
    {
        _confirmationCanceled = true;
        ReleaseAzuCraftyBoxesContainer("PlanChest.WearNTear.m_onDestroyed");
        TryRefundDepositedMaterials("WearNTear.m_onDestroyed");
    }

    internal void HandleDestroyPrefix(string source)
    {
        _confirmationCanceled = true;
        ReleaseAzuCraftyBoxesContainer(source);
        TryRefundDepositedMaterials(source);
    }

    private bool CanContinueConfirmation(string name, Vector3 anchorPosition, Quaternion anchorRotation)
    {
        if (_confirmationCanceled ||
            !_confirmInProgress ||
            _confirmationPermit == null || !_confirmationPermit.IsValid ||
            _nview == null ||
            !_nview.IsValid() ||
            !_nview.IsOwner())
        {
            return false;
        }

        ZDO? zdo = _nview.GetZDO();
        return zdo != null &&
               !zdo.GetBool(ConfirmedKey, false) &&
               zdo.GetInt(RevisionKey) == _confirmationPermit.InitialRevision &&
               string.Equals(GetBlueprintName(), name, StringComparison.OrdinalIgnoreCase) &&
               TryGetAnchorTransform(out Vector3 currentAnchor, out Quaternion currentRotation) &&
               (currentAnchor - anchorPosition).sqrMagnitude < 0.0001f &&
               Mathf.Abs(Quaternion.Dot(currentRotation, anchorRotation)) > 0.9999f;
    }

    private bool TryCommitConfirmation(string name, Vector3 anchorPosition, Quaternion anchorRotation)
    {
        if (!CanContinueConfirmation(name, anchorPosition, anchorRotation))
        {
            return false;
        }

        ZDO? zdo = _nview?.GetZDO();
        if (zdo == null)
        {
            return false;
        }

        zdo.Set(ConfirmedKey, true);
        _confirmationCommitted = zdo.GetBool(ConfirmedKey, false);
        return _confirmationCommitted;
    }

    private void CompleteCommittedConfirmation()
    {
        try
        {
            ClearDepositedMaterials();
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning(
                $"Blueprint confirmation committed, but escrow cleanup failed: {ex.Message}");
        }

        try
        {
            BlueprintChestAssets.Play(transform.position, transform.rotation, finished: true);
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning(
                $"Blueprint confirmation committed, but its visual effect failed: {ex.Message}");
        }

        try
        {
            if (_nview != null && _nview.IsValid() && _nview.IsOwner())
            {
                _nview.Destroy();
            }
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning(
                $"Blueprint confirmation committed, but the plan chest could not be removed: {ex.Message}");
        }
    }

    private void ReleaseAzuCraftyBoxesContainer(string source)
    {
        AzuCraftyBoxesCompat.RemoveContainer(_container != null && _container ? _container : GetComponent<Container>(), source);
    }

    private void TryRefundDepositedMaterials(string source)
    {
        if (CraftFromCompat.IsBlocked(this)) return;
        if (_refundStarted || _nview == null)
        {
            return;
        }

        ZDO zdo = _nview.GetZDO();
        if (zdo == null || zdo.GetBool(ConfirmedKey, false))
        {
            return;
        }

        if (!_nview.IsValid() || !_nview.IsOwner())
        {
            return;
        }

        _refundStarted = true;
        try
        {
            RefundDepositedMaterials();
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning($"Blueprint refund failed during {source}: {ex}");
        }
    }

    private void RefundDepositedMaterials()
    {
        List<RefundMaterial> refundMaterials = ReadRefundMaterials();
        if (refundMaterials.All(material => material.Amount <= 0))
        {
            return;
        }

        ClearDepositedMaterials();
        Vector3 dropPosition = transform.position;
        ScheduleRefundDrop(refundMaterials, dropPosition);
    }

    private static void ScheduleRefundDrop(List<RefundMaterial> refundMaterials, Vector3 dropPosition)
    {
        if (HomesteadPlugin.Instance != null)
        {
            HomesteadPlugin.Instance.StartCoroutine(DropRefundMaterialsDeferred(refundMaterials, dropPosition));
            return;
        }

        DropRefundMaterials(refundMaterials, dropPosition);
    }

    private static IEnumerator DropRefundMaterialsDeferred(List<RefundMaterial> refundMaterials, Vector3 dropPosition)
    {
        yield return new WaitForEndOfFrame();
        DropRefundMaterials(refundMaterials, dropPosition);
    }

    private static void DropRefundMaterials(IEnumerable<RefundMaterial> refundMaterials, Vector3 dropPosition)
    {
        foreach (RefundMaterial material in refundMaterials)
        {
            if (material.Amount <= 0)
            {
                continue;
            }

            GameObject? prefab = FindPrefab(material.PrefabName);
            ItemDrop? itemDrop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
            if (itemDrop == null)
            {
                HomesteadPlugin.HomesteadLogger.LogWarning($"Failed to refund Homestead blueprint material '{material.ItemName}': prefab '{material.PrefabName}' was not found.");
                continue;
            }

            ZoneMaterialEscrow.GiveOrDropItem(itemDrop.m_itemData, material.Amount, dropPosition, preferInventory: false, prefab);
        }
    }

    public static bool TryGetAnchor(Container? container, out ZoneBlueprintPlanAnchor anchor)
    {
        anchor = null!;
        if (!container)
        {
            return false;
        }

        anchor = container.GetComponent<ZoneBlueprintPlanAnchor>();
        return anchor != null && anchor.ReloadPlan();
    }

    private sealed class RefundMaterial
    {
        public string ItemName { get; set; } = "";
        public string PrefabName { get; set; } = "";
        public int Amount { get; set; }
    }

    private static void Message(Player player, string message, MessageHud.MessageType type)
    {
        try
        {
            HomesteadPlugin.HomesteadLogger.LogInfo(message);
            player.Message(type, message);
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning(
                $"Could not show a blueprint plan message after processing the request: {ex.Message}");
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.Update))]
    private static class PlayerUpdatePatch
    {
        private static void Postfix(Player __instance)
        {
            if (Time.frameCount == _lastConfirmInputFrame ||
                __instance == null ||
                __instance != Player.m_localPlayer ||
                !__instance.TakeInput() ||
                __instance.IsDead() ||
                !BlueprintConfig.ChestConfirmHotkey.IsDown())
            {
                return;
            }

            GameObject hoverObject = __instance.GetHoverObject();
            if (hoverObject == null)
            {
                return;
            }

            ZoneBlueprintPlanAnchor anchor = hoverObject.GetComponentInParent<ZoneBlueprintPlanAnchor>();
            if (anchor == null)
            {
                return;
            }

            _lastConfirmInputFrame = Time.frameCount;
            anchor.TryConfirm(__instance);
        }
    }

    private static string FormatShortcut(BepInEx.Configuration.KeyboardShortcut shortcut)
    {
        string text = ConfigValueHelpers.FormatShortcut(shortcut);
        return string.Equals(text, "None", StringComparison.OrdinalIgnoreCase) ? "Unbound" : text;
    }
}

internal static class ZoneBlueprintPlanChestPrefab
{
    internal const string PrefabName = "piece_chest_wood_blueprint";
    internal static readonly int PrefabHash = StringExtensionMethods.GetStableHashCode(PrefabName);

    private static ManualLogSource? _logger;
    private static bool _initialized;

    public static void Initialize(ManualLogSource logger)
    {
        _logger = logger;
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        HomesteadPrefabs.OnPrefabsRegistered += RegisterPrefab;
    }

    public static HomesteadCommandResult PlacePlanChest(string blueprintName, Player player, Vector3 anchor, Quaternion anchorRotation, Vector3 chestPosition, Quaternion chestRotation)
    {
        long playerId = player.GetPlayerID();
        return PlacePlanChest(
            blueprintName,
            playerId,
            HomesteadPlayerIdentity.ResolveLocalPlatformId(playerId),
            anchor,
            anchorRotation,
            chestPosition,
            chestRotation);
    }

    public static HomesteadCommandResult PlacePlanChest(string blueprintName, long playerId, string ownerPlatformId,
        Vector3 anchor, Quaternion anchorRotation, Vector3 chestPosition, Quaternion chestRotation,
        long vfxExcludePeer = 0L)
    {
        RegisterPrefab();
        if (!ZoneBlueprintChestLifecycle.CanPlaceChests(ownerPlatformId, requestedCount: 1, out string limitReason))
        {
            return HomesteadCommandResult.Fail(limitReason);
        }

        GameObject? prefab = ZoneChestPlacement.GetRegisteredNetworkPrefab(PrefabName, PrefabHash);
        if (!prefab)
        {
            return HomesteadCommandResult.Fail(HomesteadLocalization.Text("hs_blueprint_chest_prefab_not_ready"));
        }

        GameObject? chest = null;
        try
        {
            var creatorPlatform = HomesteadPlayerIdentity.ResolveCreatorPlatformId(playerId, vfxExcludePeer);
            chest = Object.Instantiate(prefab, chestPosition, chestRotation);
            ZDO zdo = ZoneChestPlacement.RequireValidNetworkedSpawn(
                chest,
                PrefabHash,
                "Blueprint plan chest");
            // Material slots represent ZDO balances. Multi User Chest validates physical stacks.
            zdo.Set("MUC_Ignore", true);
            Piece piece = chest.GetComponent<Piece>();
            if (piece != null)
            {
                piece.SetCreator(playerId, creatorPlatform);
                Player? creatorPlayer = Player.GetAllPlayers().FirstOrDefault(candidate => candidate.GetPlayerID() == playerId);
                ZNetPeer? creatorPeer = ZNet.instance?.GetPeer(vfxExcludePeer);
                string creatorName = creatorPlayer != null ? creatorPlayer.GetPlayerName() :
                    creatorPeer != null ? ZDOMan.instance?.GetZDO(creatorPeer.m_characterID)?.GetString(ZDOVars.s_playerName, "") ?? "" : "";
                zdo.Set(ZDOVars.s_creatorName, creatorName);
            }

            ZoneBlueprintChestLifecycle.SetOwnerPlatformId(zdo, ownerPlatformId);

            ZoneBlueprintPlanAnchor planAnchor = chest.GetComponent<ZoneBlueprintPlanAnchor>() ?? chest.AddComponent<ZoneBlueprintPlanAnchor>();
            planAnchor.SetPlan(blueprintName, anchor, anchorRotation);
            ZoneChestPlacement.PlayPlaceEffect(chest);
            ZoneChestPlacement.SafeOnPlaced(chest, _logger, "Blueprint chest");
            ZoneBlueprintChestVfx.BroadcastPlace(ZoneBlueprintChestVfx.ModePlan, ZoneTransformPayload.From(chestPosition, chestRotation), vfxExcludePeer);
            ZoneLimitCompat.RebuildCounts();
            return HomesteadCommandResult.Ok(HomesteadLocalization.Format("hs_blueprint_chest_placed", blueprintName));
        }
        catch (Exception ex)
        {
            _logger?.LogError($"Failed to create networked Homestead blueprint plan chest: {ex}");
            ZoneChestPlacement.DestroySpawned(chest);
            return HomesteadCommandResult.Fail(HomesteadLocalization.Format("hs_blueprint_chest_place_failed", ex.Message));
        }
    }

    public static GameObject? CreatePreview()
    {
        RegisterPrefab();
        GameObject? prefab = GetPrefab();
        if (!prefab)
        {
            return null;
        }

        GameObject root = new("HomesteadBlueprintChestPreview");
        int copied = ZoneBlueprintVisuals.CopyVisuals(prefab.transform, root.transform);
        if (copied == 0)
        {
            Object.Destroy(root);
            return null;
        }

        return root;
    }

    private static GameObject? GetPrefab()
    {
        return ZoneChestPlacement.GetRegisteredNetworkPrefab(PrefabName, PrefabHash);
    }

    internal static Sprite? GetIcon()
    {
        RegisterPrefab();
        return GetPrefab()?.GetComponent<Piece>()?.m_icon;
    }

    public static bool PlayPlaceEffect(Vector3 position, Quaternion rotation)
    {
        RegisterPrefab();
        return ZoneChestPlacement.PlayPlaceEffect(GetPrefab(), position, rotation);
    }

    private static void RegisterPrefab()
    {
        GameObject? existing = ZoneChestPlacement.GetRegisteredNetworkPrefab(PrefabName, PrefabHash);
        if (existing)
        {
            return;
        }

        if (HomesteadPrefabs.Instance.GetPrefab(PrefabName))
        {
            return;
        }

        if (!ZNetScene.instance) return;
        GameObject? source = BlueprintChestAssets.Load();
        if (!source)
        {
            return;
        }

        GameObject prefab = HomesteadPrefabs.Instance.CreateClonedPrefab(PrefabName, source);
        if (!prefab)
        {
            return;
        }

        ConfigurePrefab(prefab);
        BlueprintChestAssets.ConfigureEffects(prefab.GetComponent<Piece>(), prefab.GetComponent<Container>(), prefab.GetComponent<WearNTear>());
        HomesteadPrefabs.Instance.AddPrefab(prefab);
        HomesteadPrefabs.Instance.RegisterToZNetScene(prefab);
        _logger?.LogInfo("Registered Homestead blueprint chest prefab.");
    }

    private static void ConfigurePrefab(GameObject prefab)
    {
        Container container = prefab.GetComponent<Container>();
        if (container != null)
        {
            container.m_name = HomesteadLocalization.Token("hs_blueprint_chest_name");
            container.m_width = 8;
            container.m_height = BlueprintConfig.BlueprintChestRows;
            container.m_autoDestroyEmpty = false;
            container.m_privacy = Container.PrivacySetting.Public;
            container.m_defaultItems = new DropTable();
        }

        Piece piece = prefab.GetComponent<Piece>();
        if (piece != null)
        {
            piece.m_name = HomesteadLocalization.Token("hs_blueprint_chest_name");
            piece.m_description = HomesteadLocalization.Token("hs_blueprint_chest_desc");
            piece.m_resources = Array.Empty<Piece.Requirement>();
            piece.m_craftingStation = null;
        }

        if (prefab.GetComponent<ZoneBlueprintPlanAnchor>() == null)
        {
            prefab.AddComponent<ZoneBlueprintPlanAnchor>();
        }
    }
}
