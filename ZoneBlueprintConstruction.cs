using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;
using UnityEngine;
using Entry = Homestead.ZoneBlueprintCommands.BlueprintLoadEntry;
using Plan = Homestead.ZoneBlueprintCommands.BlueprintLoadPlan;
using PieceCosts = System.Collections.Generic.Dictionary<string, Homestead.ZoneBlueprintRequirement>;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Homestead;

internal sealed partial class ZoneBlueprintPlanAnchor
{
    private const string BuiltCountKey = "hs_plan_built_count";
    private const string PartsKey = "hs_plan_parts";
    internal const string RevisionKey = "hs_plan_revision";
    internal bool Busy => _confirmInProgress || _withdrawing;

    private static readonly Queue<(Player Player, CraftingStation Station, ZoneBlueprintPlanAnchor Anchor,
        ushort OwnerRevision, string Balance, int Frame)> PendingStations = new();

    // PlacePiece instantiates the actual station synchronously. OnEnable adds it to Instances
    // before Start registers its range. Loading a zone or spawning a ghost never enters this hook.
    [HarmonyPatch(typeof(Player), nameof(Player.PlacePiece), typeof(Piece), typeof(Vector3), typeof(Quaternion), typeof(bool), typeof(bool))]
    private static class StationPlacedPatch
    {
        private static void Prefix(out int __state) => __state = CraftingStation.Instances.Count;

        private static void Postfix(Player __instance, Piece piece, Vector3 pos, int __state, bool __runOriginal)
        {
            if (!__runOriginal || __instance != Player.m_localPlayer || !piece || ActiveAnchors.Count == 0) return;
            var stations = CraftingStation.Instances;
            for (int i = __state; i < stations.Count; ++i)
            {
                if (stations[i] is not CraftingStation station || !station) continue;
                var placed = station.GetComponentInParent<Piece>();
                if (!placed || placed.transform.position != pos || !placed.TryGetComponent(out ZNetView view) ||
                    !view.IsValid() || view.GetZDO().GetPrefab() != Utils.GetPrefabName(piece.gameObject).GetStableHashCode() ||
                    placed.GetCreator() != __instance.GetPlayerID()) continue;
                foreach (var anchor in ActiveAnchors)
                {
                    if (!anchor || !anchor.isActiveAndEnabled || anchor._withdrawing ||
                        !anchor.CanBuildAutomatically(__instance)) continue;
                    var chest = anchor._nview!.GetZDO();
                    string balance = chest.GetString(RefundPayloadKey);
                    if (!chest.GetBool(ConfirmedKey) && !string.IsNullOrEmpty(balance))
                        PendingStations.Enqueue((__instance, station, anchor, chest.OwnerRevision, balance, Time.frameCount));
                }
                break;
            }
        }
    }

    internal static void ClearStationPlacements() => PendingStations.Clear();

    internal static void ProcessStationPlacements()
    {
        // One outstanding permit per client. A finished chest can disappear before
        // settlement, so wait for the permit rather than the lifetime of the object.
        if (PendingStations.Count == 0 || ZoneBlueprintConfirmation.HasActivePermit ||
            PendingStations.Peek().Frame == Time.frameCount) return;
        var (player, station, anchor, ownerRevision, balance, _) = PendingStations.Dequeue();
        if (!station || !anchor || !anchor.isActiveAndEnabled || anchor.Busy ||
            !anchor.CanBuildAutomatically(player, station)) return;
        var chest = anchor._nview!.GetZDO();
        if (chest.OwnerRevision != ownerRevision || chest.GetString(RefundPayloadKey) != balance || chest.GetBool(ConfirmedKey) ||
            !CanBuildInStages(chest, BlueprintBuildCostPolicy.Capture(player)) ||
            anchor._container!.GetInventory().NrOfItems() != 0 || !anchor.ReloadPlan() ||
            !anchor._stationRequirements.Any(s => s.StationName == station.m_name) ||
            anchor.GetDepositedTotal() == 0) return;
        anchor.StartConfirmation(player, chest, automatic: true, station);
    }

    private bool CanUsePlacedStation(Player player, CraftingStation station)
    {
        if (!station || !station.isActiveAndEnabled || station.GetComponentInParent<ZNetView>()?.IsValid() != true ||
            _refundStarted || _absorbing || !ZoneBlueprintChestLifecycle.HasContainerAccess(_container, player.GetPlayerID()) ||
            (_container!.m_checkGuardStone && !PrivateArea.CheckAccess(transform.position, 0f, flash: false))) return false;
        // Match vanilla's horizontal distance. Another station of the same type must
        // not extend the range of the one just placed.
        var delta = transform.position - station.transform.position;
        delta.y = 0f;
        return delta.magnitude < station.GetStationBuildRange();
    }

    private static bool CanBuildInStages(ZDO? chest, BlueprintBuildCostPolicy policy) =>
        chest != null && !BlueprintConfig.AlwaysRestoreTerrain &&
        !policy.DebugNoCost && !policy.NoBuildCost && !policy.NoCraftCost;

    [HarmonyPatch(typeof(Container), "RPC_RequestOpen")]
    private static class OpenWhileBuildingPatch
    {
        private static bool Prefix(Container __instance, long uid)
        {
            if (!__instance.TryGetComponent(out ZoneBlueprintPlanAnchor anchor) ||
                !anchor._confirmInProgress || !anchor._nview || !anchor._nview!.IsValid() || !anchor._nview.IsOwner()) return true;
            anchor._nview.InvokeRPC(uid, "RPC_OpenResponse", false);
            return false;
        }
    }

    // Private sign text and terrain are omitted from remote previews. Use only the common
    // geometry and the original loadable ordinals to identify a layout across peers.
    private static string Identity(ZoneBlueprintFile file, Plan plan)
    {
        var geometry = new ZoneBlueprintFile { Entries = ZoneBlueprintStorePreviewPayload.CreatePreviewBlueprint(file).Entries };
        string text = ZoneBlueprintFileFormat.Serialize(geometry).Replace("\r", "") +
            string.Join(",", plan.Entries.Select(e => e.SourceIndex));
        using SHA256 hash = SHA256.Create();
        return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(text)));
    }

    private static bool ReadProgress(ZDO state, string snapshot, string identity, int n, Plan plan,
        HashSet<int> completed, out byte[] flags)
    {
        completed.Clear();
        flags = new byte[(n + 7) / 8];
        int count = state.GetInt(BuiltCountKey);
        if (snapshot.Length == 0) return count == 0 && state.GetInt(RevisionKey) == 0;
        // These bits record completed purchases, independent of the spawned pieces' lifetimes.
        if (count < 0 || !snapshot.StartsWith(identity + ":", StringComparison.Ordinal)) return false;
        try
        {
            flags = Convert.FromBase64String(snapshot.Substring(identity.Length + 1));
        }
        catch (FormatException) { return false; }
        if (flags.Length != (n + 7) / 8) return false;
        for (int i = 0; i < plan.Entries.Count; i++)
        {
            int index = plan.Entries[i].SourceIndex;
            if ((flags[index / 8] & (1 << (index % 8))) != 0) completed.Add(i);
        }
        return completed.Count == count;
    }

    private bool RefreshProgress(bool force = false)
    {
        if (_plan == null || _blueprint == null || !_nview || !_nview!.IsValid()) return false;
        ZDO state = _nview.GetZDO();
        string snapshot = state.GetString(PartsKey);
        if (!force && _progressSnapshot == snapshot && _built.Count == state.GetInt(BuiltCountKey)) return !_planMismatch;
        _progressSnapshot = snapshot;
        if (snapshot.Length != 0) _planIdentity ??= Identity(_blueprint, _plan);
        _planMismatch = !ReadProgress(state, snapshot, _planIdentity ?? "", _blueprint.Entries.Count, _plan, _built, out _);
        if (_planMismatch)
        {
            ClearPreview();
            return false;
        }
        var remaining = _built.Count == 0 ? _plan :
            new Plan(_plan.Entries.Where((_, i) => !_built.Contains(i)).ToList(), [], []);
        _requirements = ZoneBlueprintCommands.CollectRequirements(remaining);
        var stations = ZoneBlueprintCommands.CollectCraftingStations(remaining);
        bool changed = !_stationRequirements.Select(s => s.PrefabName).SequenceEqual(stations.Select(s => s.PrefabName));
        _stationRequirements = stations;
        if (changed && _planVisual)
        {
            _stationVisuals.Clear();
            _stationGhost.Destroy();
            RebuildStationPreview();
        }
        _lastReadySignature = null;
        return true;
    }

    private sealed class StageSelection
    {
        internal readonly List<(Entry Entry, BlueprintPieceSupport.Body? Body)> Ready = [];
        internal bool FinishRemaining;
        internal readonly Dictionary<string, int> Budget = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, int> DeferredStations = new(StringComparer.Ordinal);
        internal Entry? FirstDeferred;
        internal bool NeedsSupport;

        internal bool Fits(PieceCosts recipe)
        {
            foreach (var cost in recipe.Values)
                if (Budget[cost.ItemName] < cost.Amount) return false;
            return true;
        }
    }

    private static string? StationName(Entry entry)
    {
        if (!entry.Prefab.TryGetComponent(out Piece piece) || !piece.m_craftingStation) return null;
        return piece.m_craftingStation.m_name;
    }

    // No terrain survey for a manual finish. The client has already checked the displayed
    // balance. The server independently prices every unpaid entry before its first debit.
    private static IEnumerable<object?> SelectRemaining(Plan plan, HashSet<int> completed, ZDO chest,
        StageSelection selection, bool verifyBalance)
    {
        selection.FinishRemaining = true;
        var budget = selection.Budget;
        var recipes = verifyBalance ? new Dictionary<GameObject, PieceCosts>() : null;
        if (verifyBalance)
        {
            foreach (var refund in DecodeRefund(chest.GetString(RefundPayloadKey)))
            {
                if (refund.Amount <= 0 || refund.Amount != chest.GetInt(MaterialPrefix + refund.ItemName))
                    throw new InvalidOperationException("Blueprint material and refund balances disagree.");
                budget.Add(refund.ItemName, refund.Amount);
            }
        }
        long slice = Stopwatch.GetTimestamp();
        for (int i = 0; i < plan.Entries.Count; i++)
        {
            if (i % 128 == 0 && Stopwatch.GetTimestamp() - slice >= Stopwatch.Frequency / 250)
            {
                yield return null;
                slice = Stopwatch.GetTimestamp();
            }
            if (completed.Contains(i)) continue;
            var entry = plan.Entries[i];
            selection.Ready.Add((entry, null));
            if (recipes == null) continue;
            if (!recipes.TryGetValue(entry.Prefab, out var recipe))
                recipes.Add(entry.Prefab, recipe = ZoneBlueprintCommands.GetEntryRequirements(entry));
            if (recipe.Count == 0) throw new InvalidOperationException("Missing blueprint material costs.");
            foreach (var cost in recipe.Values)
            {
                if (cost.Amount <= 0 || !budget.TryGetValue(cost.ItemName, out int available) || available < cost.Amount)
                    throw new InvalidOperationException("Insufficient materials to finish the blueprint.");
                budget[cost.ItemName] = available - cost.Amount;
            }
        }
        if (budget.Values.Any(amount => amount != 0))
            throw new InvalidOperationException("Excess blueprint material balance.");
    }

    // Both peers walk the same unpaid ordinals. The client samples terrain and
    // nearby ZDOs in slices. The server uses those observations to reconstruct the graph.
    private static IEnumerable<object?> SelectPieces(Plan plan, HashSet<int> completed, ZDO chest, Vector3 anchor,
        HashSet<string>? missingStations, BlueprintPieceSupport.Survey? survey, StageSelection selection, bool sample)
    {
        if (survey == null)
        {
            if (missingStations != null) throw new InvalidOperationException("Cannot finish with missing stations.");
            foreach (var pause in SelectRemaining(plan, completed, chest, selection, verifyBalance: !sample)) yield return pause;
            yield break;
        }
        int count = plan.Entries.Count;
        if (survey.Terrain.Length != (count + 7) / 8 ||
            (count % 8 != 0 && (survey.Terrain[survey.Terrain.Length - 1] >> (count % 8)) != 0))
            throw new InvalidOperationException("Invalid blueprint ground mask.");
        using var probe = new BlueprintPieceSupport();
        // A soft budget for graph work on either peer. Clock time only decides
        // when to yield, never which contacts or candidates to accept.
        long slice = Stopwatch.GetTimestamp();
        bool Due() => Stopwatch.GetTimestamp() - slice >= Stopwatch.Frequency / 250; // ~4 ms
        var offsets = new Dictionary<(GameObject, Quaternion, Vector3), float>();
        var costs = new Dictionary<GameObject, (PieceCosts Recipe, string? Station)>();
        var order = new List<(int Height, float Distance, Entry Entry, PieceCosts Recipe, BlueprintPieceSupport.Body Body)>(count - completed.Count);
        int bottom = int.MaxValue;
        bool hasGround = false;
        for (int i = 0; i < count; i++)
        {
            if (i > 0 && i % 128 == 0 && (sample || Due()))
            {
                probe.ReleaseShapes();
                yield return null;
                slice = Stopwatch.GetTimestamp();
            }
            var entry = plan.Entries[i];
            var info = probe.Describe(entry.Prefab);
            // An oversized preview is not a support if ZNetView ignores its saved scale.
            var scale = info.SyncScale ? entry.Scale : info.Scale;
            var key = (entry.Prefab, entry.Rotation, scale);
            if (!offsets.TryGetValue(key, out float offset))
            {
                offset = HomesteadTerrainSupport.TryGetWearNTearBounds(entry.Prefab, Vector3.zero,
                    entry.Rotation, scale, out var bounds) ? bounds.min.y : 0f;
                offsets.Add(key, offset);
            }
            Vector3 delta = entry.Position - anchor;
            int height = Mathf.RoundToInt((delta.y + offset) * 100f);
            bottom = Math.Min(bottom, height);
            if (completed.Contains(i)) continue;
            if (!costs.TryGetValue(entry.Prefab, out var item))
            {
                item = (ZoneBlueprintCommands.GetEntryRequirements(entry), StationName(entry));
                costs.Add(entry.Prefab, item);
                foreach (var cost in item.Recipe.Values)
                    if (!selection.Budget.ContainsKey(cost.ItemName))
                        selection.Budget.Add(cost.ItemName, chest.GetInt(MaterialPrefix + cost.ItemName));
            }
            if (item.Recipe.Count == 0 || !selection.Fits(item.Recipe)) continue;
            if (item.Station != null && missingStations?.Contains(item.Station) == true)
            {
                selection.FirstDeferred ??= entry;
                if (!selection.DeferredStations.ContainsKey(item.Station))
                    selection.DeferredStations.Add(item.Station, entry.SourceIndex);
                continue;
            }
            var body = probe.Candidate(entry, info, scale);
            if (body == null)
            {
                selection.NeedsSupport = true;
                continue;
            }
            if (sample) probe.Inspect(body, i, survey);
            body.Grounded = (survey.Terrain[i >> 3] & (1 << (i & 7))) != 0 && (sample || body.CheckGround());
            hasGround |= body.Grounded;
            order.Add((height, delta.x * delta.x + delta.z * delta.z, entry, item.Recipe, body));
        }

        // No amount of rechecking floating pieces can produce a first support.
        if (!hasGround && survey.Neighbors.Count == 0)
        {
            selection.NeedsSupport |= order.Count > 0;
            yield break;
        }
        probe.LoadNeighbors(survey);
        if (Due())
        {
            probe.ReleaseShapes();
            yield return null;
            slice = Stopwatch.GetTimestamp();
        }
        order.Sort((a, b) =>
        {
            int comparison = a.Height.CompareTo(b.Height);
            if (comparison == 0) comparison = a.Distance.CompareTo(b.Distance);
            return comparison != 0 ? comparison : a.Entry.SourceIndex.CompareTo(b.Entry.SourceIndex);
        });

        // Visit each 2 m band in order. Before moving higher, let any newly
        // supported neighbors catch up, including those below this band.
        int attempts = 0;
        for (int start = 0; start < order.Count;)
        {
            int end = start + 1;
            int band = (order[start].Height - bottom) / 200;
            while (end < order.Count && (order[end].Height - bottom) / 200 == band) end++;
            int next = start;
            while (true)
            {
                int index;
                if (next < end) index = next++;
                else if (!probe.TryRetry(out index)) break;
                if (attempts++ % 64 == 0 && Due())
                {
                    probe.ReleaseShapes();
                    yield return null;
                    slice = Stopwatch.GetTimestamp();
                }
                TrySelect(index);
            }
            start = end;
        }
        selection.NeedsSupport |= order.Any(p => p.Body.Strength == 0 && selection.Fits(p.Recipe));

        void TrySelect(int i)
        {
            var piece = order[i];
            if (!selection.Fits(piece.Recipe))
            {
                probe.StopWaiting(piece.Body);
                return;
            }
            if (!probe.TryConnect(piece.Body, i)) return;
            foreach (var cost in piece.Recipe.Values) selection.Budget[cost.ItemName] -= cost.Amount;
            selection.Ready.Add((piece.Entry, piece.Body));
        }
    }

    // The server must reproduce the same operation and exact unpaid ordinals before any debit.
    private static string SelectionId(string identity, StageSelection selection)
    {
        using SHA256 hash = SHA256.Create();
        string text = identity + (selection.FinishRemaining ? ":finish:" : ":2m:") +
            string.Join(",", selection.Ready.Select(p => p.Entry.SourceIndex));
        foreach (var station in selection.DeferredStations.Keys.OrderBy(s => s, StringComparer.Ordinal))
            text += ":" + station.Length + ":" + station;
        return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(text)));
    }

    private IEnumerator ConfirmStages(Player player, ZDO chest, string name, Vector3 anchor,
        Quaternion rotation, BlueprintBuildCostPolicy policy, bool automatic = false, CraftingStation? placedStation = null,
        bool finishRequested = false)
    {
        var permit = _confirmationPermit!;
        var plan = _plan!;
        bool Valid() => this && player && !player.IsDead() && player == Player.m_localPlayer &&
            (player.transform.position - transform.position).sqrMagnitude <= 100f && _plan == plan &&
            CanContinueConfirmation(name, anchor, rotation) && policy.MatchesCurrent(player) &&
            CanBuildInStages(chest, policy) && _container && !_container!.IsInUse() &&
            _container.GetInventory().NrOfItems() == 0 && (!automatic || CanBuildAutomatically(player, placedStation));
        if (!Valid())
        {
            Message(player, HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete"), MessageHud.MessageType.Center);
            yield break;
        }
        // Sample once per station after the permit arrives, never when accepting materials.
        Vector3 stationOrigin = transform.position;
        HashSet<string> checkedStations = new(StringComparer.Ordinal);
        HashSet<string>? missingStations = null;
        foreach (var station in _stationRequirements)
        {
            if (ZoneBlueprintCommands.HasBuildStation(station.StationName, stationOrigin))
                checkedStations.Add(station.StationName);
            else
                (missingStations ??= new(StringComparer.Ordinal)).Add(station.StationName);
        }
        bool finish = !automatic && finishRequested && missingStations == null && GetDepositedTotal() == GetRequiredTotal();
        var survey = finish ? null : new BlueprintPieceSupport.Survey(new byte[(plan.Entries.Count + 7) / 8]);
        var selection = new StageSelection();
        foreach (var pause in SelectPieces(plan, _built, chest, anchor, missingStations, survey, selection, true))
        {
            yield return pause;
            if (!Valid()) yield break;
        }
        if (selection.DeferredStations.Count > ZoneBlueprintConfirmation.MaxDeferredStations ||
            survey?.Terrain.Length > BlueprintPieceSupport.Survey.MaxTerrainBytes)
        {
            Message(player, HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete"), MessageHud.MessageType.Center);
            yield break;
        }
        // Placing an unrelated station must not spend the chest's balance.
        if (placedStation != null && !selection.Ready.Any(p => StationName(p.Entry) == placedStation.m_name)) yield break;
        if (selection.Ready.Count == 0)
        {
            if (selection.FirstDeferred is { } deferred)
                Message(player, HomesteadLocalization.Format("hs_blueprint_missing_crafting_station", deferred.Entry.Prefab), MessageHud.MessageType.Center);
            else if (!automatic || selection.NeedsSupport)
                Message(player, HomesteadLocalization.Text(selection.NeedsSupport ? "hs_blueprint_need_support" : "hs_blueprint_progress_wait"), MessageHud.MessageType.Center);
            yield break;
        }
        if (!ZoneLimitCompat.CanAddWearNTears(selection.Ready.Select(p => p.Entry.Position), out string limit))
        {
            Message(player, limit, MessageHud.MessageType.Center);
            yield break;
        }
        int checkedCount = 0;
        foreach (var (entry, _) in selection.Ready)
        {
            string error = ZoneBlueprintCommands.BuildAccessError(player, entry, false, stationOrigin, checkedStations);
            if (error.Length > 0 || !PrivateArea.CheckAccess(entry.Position, 0f, flash: true, wardCheck: true))
            {
                if (error.Length > 0) Message(player, error, MessageHud.MessageType.Center);
                yield break;
            }
            if (++checkedCount % 250 == 0)
            {
                yield return null;
                if (!Valid()) yield break;
            }
        }
        // A single request per confirmation. A retry uses exactly the original owner and
        // data revisions, even if the first committed batch is already visible.
        _planIdentity ??= Identity(_blueprint!, plan);
        var request = ZoneBlueprintConfirmation.MakeRequest(permit, chest, SelectionId(_planIdentity, selection),
            survey, selection.DeferredStations.Values);
        // The server can remove the finished chest before its reply reaches us.
        transform.GetPositionAndRotation(out var chestPosition, out var chestRotation);
        float resend = 0f;
        float deadline = Time.realtimeSinceStartup + 15f;
        while (permit.IsValid && Time.realtimeSinceStartup < deadline)
        {
            if (permit.Built >= 0 && (permit.Finished || permit.Built == 0 ||
                (chest.IsValid() && chest.m_uid == permit.Chest && chest.GetInt(RevisionKey) >= permit.SettledRevision)))
                break;
            if (permit.Built < 0 && Time.realtimeSinceStartup >= resend)
            {
                ZoneBlueprintConfirmation.Submit(permit, request);
                resend = Time.realtimeSinceStartup + 1f;
            }
            yield return null;
        }
        permit.AwaitingSettlement = false;
        if (permit.Built <= 0)
        {
            if (player) Message(player, HomesteadLocalization.Text(permit.Built == 0
                ? "hs_blueprint_progress_wait" : "hs_blueprint_confirmation_incomplete"), MessageHud.MessageType.Center);
            yield break;
        }
        if (this && _nview && _nview!.IsValid() && !permit.Finished && RefreshProgress()) UpdatePreview();
        if (permit.Finished && player && player == Player.m_localPlayer)
            BlueprintChestAssets.Play(chestPosition, chestRotation, finished: true);
        if (player) Message(player, HomesteadLocalization.Format(permit.Built >= selection.Ready.Count
            ? "hs_blueprint_progress_built" : "hs_blueprint_progress_partial", permit.Built), MessageHud.MessageType.TopLeft);
    }

    // One server-side work list per confirmation, reconstructed from the server file and the
    // actual balance. Split spawning across frames without asking the client for each batch.
    internal sealed class ConstructionPlan
    {
        internal const int BatchSize = 128;
        private readonly string _identity;
        private readonly int _total;
        private readonly byte[] _flags;
        private readonly List<(Entry Entry, BlueprintPieceSupport.Body? Body)> _ready;
        private readonly Stack<BlueprintPieceSupport.Body> _supportPath = new();
        private IEnumerator<object?>? _selection;
        private int _cursor;
        private readonly int _initialCount;
        internal int Built { get; private set; }
        internal bool Done => _selection == null && _cursor >= _ready.Count;

        internal ConstructionPlan(ZDO chest, string selectionId, BlueprintPieceSupport.Survey? survey,
            HashSet<int>? deferredStations, long playerId, Vector3 actorPosition)
        {
            string name = chest.GetString(BlueprintNameKey);
            if (string.IsNullOrWhiteSpace(name) || !TryReadAnchor(chest, out var position, out var rotation))
                throw new InvalidOperationException("Invalid construction anchor.");
            var file = ZoneBlueprintCommands.LoadBlueprintForPlan(name);
            var plan = ZoneBlueprintCommands.CreateLoadPlanForBlueprint(file, position, rotation);
            _identity = Identity(file, plan);
            _total = plan.Entries.Count;
            var completed = new HashSet<int>();
            if (!ReadProgress(chest, chest.GetString(PartsKey), _identity, file.Entries.Count, plan, completed, out _flags))
                throw new InvalidOperationException("Blueprint progress does not match the server plan.");
            _initialCount = completed.Count;
            // Dedicated servers may not have the client's station objects loaded. The
            // request can exclude a station only through an unpaid server-plan entry.
            HashSet<string>? missingStations = null;
            if (deferredStations != null)
            {
                missingStations = new(StringComparer.Ordinal);
                for (int i = 0; i < plan.Entries.Count; ++i)
                {
                    var entry = plan.Entries[i];
                    if (!completed.Contains(i) && deferredStations.Contains(entry.SourceIndex) &&
                        StationName(entry) is { } station) missingStations.Add(station);
                }
                if (missingStations.Count != deferredStations.Count)
                    throw new InvalidOperationException("Invalid deferred blueprint station.");
            }
            var selection = new StageSelection();
            _ready = selection.Ready;
            _selection = Prepare();

            IEnumerator<object?> Prepare()
            {
                foreach (var pause in SelectPieces(plan, completed, chest, position, missingStations, survey, selection, false))
                    yield return pause;
                if (SelectionId(_identity, selection) != selectionId ||
                    (deferredStations != null && !deferredStations.SetEquals(selection.DeferredStations.Values)))
                    throw new InvalidOperationException("Blueprint selection does not match the server plan.");
                if (_ready.Count > 0 && !ZoneLimitCompat.CanAddWearNTears(_ready.Select(p => p.Entry.Position), out string reason))
                    throw new InvalidOperationException(reason);
                // BuildBatch checks the first batch before spending. Check the rest of a
                // manual finish up front as well, then recheck at each actual settlement.
                if (!selection.FinishRemaining || _ready.Count <= BatchSize) yield break;
                var policy = BlueprintBuildCostPolicy.Capture(null);
                long slice = Stopwatch.GetTimestamp();
                for (int i = BatchSize; i < _ready.Count; ++i)
                {
                    if (!Allowed(_ready[i].Entry, playerId, actorPosition, policy))
                        throw new InvalidOperationException("Cannot finish all remaining blueprint pieces here.");
                    if ((i + 1) % BatchSize == 0 && Stopwatch.GetTimestamp() - slice >= Stopwatch.Frequency / 250)
                    {
                        yield return null;
                        slice = Stopwatch.GetTimestamp();
                    }
                }
            }
        }

        internal bool FinishSelection()
        {
            if (_selection == null) return true;
            if (_selection.MoveNext()) return false;
            _selection.Dispose();
            _selection = null;
            return true;
        }

        private static bool Allowed(Entry entry, long playerId, Vector3 position, BlueprintBuildCostPolicy policy) =>
            !ZNetScene.OutsideActiveArea(entry.Position, ZoneSystem.GetZone(position)) &&
            HomesteadTerrainSupport.HasWardAccess(entry.Position, playerId) &&
            entry.Prefab.TryGetComponent(out Piece piece) && !policy.IsFree(piece) &&
            entry.Prefab.TryGetComponent(out ZNetView view) && view.m_persistent;

        internal bool BuildBatch(ZDO chest, long playerId, Vector3 position)
        {
            var policy = BlueprintBuildCostPolicy.Capture(null);
            int revision = chest.GetInt(RevisionKey);
            if (_selection != null || !CanBuildInStages(chest, policy) || chest.GetInt(BuiltCountKey) != _initialCount + Built ||
                revision == int.MaxValue || Done) return false;

            var entries = new List<Entry>();
            var bodies = new List<BlueprintPieceSupport.Body?>();
            int pass = _cursor + 1;
            while (!Done && entries.Count < BatchSize)
            {
                var (entry, body) = _ready[_cursor++];
                if (!Allowed(entry, playerId, position, policy)) return false;
                if (body != null && !body.StillSupported(pass, _supportPath)) continue;
                entries.Add(entry);
                bodies.Add(body);
            }
            if (entries.Count == 0) return false;
            var batch = new Plan(entries, entries.Select(e => e.Position).ToList(), []);
            if (_ready.Count > BatchSize && !ZoneLimitCompat.CanAddWearNTears(batch.Positions, out _)) return false;
            string oldRefund = chest.GetString(RefundPayloadKey);
            var refunds = DecodeRefund(oldRefund);
            var debits = new List<(string Key, int Before, int After)>();
            foreach (var cost in ZoneBlueprintCommands.CollectRequirements(batch))
            {
                string key = MaterialPrefix + cost.ItemName;
                int available = chest.GetInt(key);
                var refund = refunds.SingleOrDefault(r => r.ItemName == cost.ItemName);
                if (cost.Amount <= 0 || cost.Amount > available || refund == null || refund.Amount != available) return false;
                refund.Amount -= cost.Amount;
                debits.Add((key, available, refund.Amount));
            }
            int next = _initialCount + Built + entries.Count;
            bool finished = next == _total;
            if (debits.Count == 0 || (finished && refunds.Any(r => r.Amount != 0))) return false;

            foreach (var entry in entries)
                _flags[entry.SourceIndex / 8] |= (byte)(1 << (entry.SourceIndex % 8));
            string snapshot = chest.GetString(PartsKey);
            string updated = _identity + ":" + Convert.ToBase64String(_flags);
            string remainingRefund = EncodeRefund(refunds);
            long creator = chest.GetLong(ZDOVars.s_creator);
            if (creator == 0) creator = playerId;
            string creatorName = chest.GetString(ZDOVars.s_creatorName);
            int platform = chest.GetInt(ZDOVars.s_creatorIndex, -1);
            long owner = chest.GetOwner();
            if (!chest.IsOwner() && chest.OwnerRevision >= ushort.MaxValue - 1) return false;
            var created = new ZDO[entries.Count];
            // Each batch is a complete transaction. No yield or GameObject callbacks between
            // creating ZDOs, debiting the escrow and recording the completed ordinals.
            try
            {
                chest.SetOwner(ZNet.GetUID());
                for (int i = 0; i < entries.Count; i++)
                    ZoneBlueprintCommands.CreatePieceZdo(entries[i], creator, creatorName, platform, out created[i]);
                foreach (var debit in debits) chest.Set(debit.Key, debit.After);
                chest.Set(RefundPayloadKey, remainingRefund);
                chest.Set(PartsKey, updated);
                chest.Set(BuiltCountKey, next);
                chest.Set(RevisionKey, revision + 1);
                if (finished) chest.Set(ConfirmedKey, true);
                else chest.SetOwner(owner);
            }
            catch
            {
                foreach (var zdo in created) if (zdo != null) SavedZdoHelper.Destroy(zdo);
                foreach (var debit in debits) chest.Set(debit.Key, debit.Before);
                chest.Set(RefundPayloadKey, oldRefund);
                chest.Set(PartsKey, snapshot);
                chest.Set(BuiltCountKey, next - entries.Count);
                chest.Set(RevisionKey, revision);
                chest.Set(ConfirmedKey, false);
                chest.SetOwner(owner);
                throw;
            }
            Built += entries.Count;
            for (int i = 0; i < created.Length; ++i)
                if (bodies[i] is { } built) built.Id = created[i].m_uid;
            if (finished) ZDOMan.instance.DestroyZDO(chest);
            return true;
        }
    }
}
