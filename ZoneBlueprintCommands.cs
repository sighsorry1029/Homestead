using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Logging;
using UnityEngine;

namespace Homestead;

internal static class ZoneBlueprintCommands
{
    private const int BlueprintPlanBatchSize = 250;
    private const float MaxBlueprintHorizontalOffset = 512f;
    private const float MaxBlueprintVerticalOffset = 512f;
    private const float MaxBlueprintScaleComponent = 64f;
    internal const int MaxBlueprintSnapPointCount = 256;
    private const float BlueprintSnapPointDedupeDistance = 0.01f;
    private const float PlanGhostCleanupStartupDelaySeconds = 600f;
    private const float PlanGhostCleanupRegistryRetrySeconds = 60f;
    private const float PlanGhostCleanupIntervalSeconds = 6f * 60f * 60f;
    private const string BlueprintPieceMarkerKey = "sighsorry.Homestead.blueprint_piece";
    private static readonly int BlueprintPlacedHash = StringExtensionMethods.GetStableHashCode(BlueprintPieceMarkerKey);
    private static readonly Dictionary<string, bool> BuildRecipeCache = new(StringComparer.Ordinal);
    private static readonly HashSet<string> MissingPrefabWarnings = new(StringComparer.OrdinalIgnoreCase);

    private static ManualLogSource _logger = null!;
    private static bool _initialized;
    private static int _buildRecipeCacheObjectDbCount = -1;
    private static float _nextPlanGhostCleanupAt;

    public static void Initialize(ManualLogSource logger)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        _logger = logger;
        ResetForWorldSession();
        ZoneBlueprintPlanRpc.Initialize(logger);
    }

    public static void Update()
    {
        CleanupPlanGhostFilesIfDue();
    }

    public static void ResetForWorldSession()
    {
        _nextPlanGhostCleanupAt = Time.realtimeSinceStartup + PlanGhostCleanupStartupDelaySeconds;
        BuildRecipeCache.Clear();
        _buildRecipeCacheObjectDbCount = -1;
        MissingPrefabWarnings.Clear();
    }

    internal static HomesteadCommandResult SaveSelectedBlueprint(string name, Player player, HashSet<(long Creator, int Index)> clanGrants)
    {
        EnsureWorldReady();
        name = (name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return HomesteadCommandResult.Fail(HomesteadLocalization.Text("hs_blueprint_name_required"));
        }

        if (!ZoneBlueprintSaveTool.TryGetSelectedBlueprint(
                name,
                player,
                clanGrants,
                out ZoneBlueprintFile blueprint,
                out IReadOnlyCollection<ZDOID> selectedZdos,
                out string selectionError))
        {
            return HomesteadCommandResult.Fail(selectionError);
        }

        if (blueprint.Entries.Count == 0)
        {
            return HomesteadCommandResult.Fail(HomesteadLocalization.Text("hs_blueprint_no_selected_wearnttear"));
        }

        string path = SaveBlueprint(name, blueprint);
        ZoneBlueprintSnapPointTool.ConsumeForSelection(selectedZdos);
        return HomesteadCommandResult.Ok(
            HomesteadLocalization.Format("hs_blueprint_saved_to_path", name, blueprint.Entries.Count, blueprint.TerrainContacts.Count, path));
    }

    internal static HomesteadCommandResult PlaceBlueprintPlanAt(string name, Player player, Vector3 anchor, Quaternion anchorRotation)
    {
        return PlaceBlueprintPlanAt(name, player, anchor, anchorRotation, anchorRotation);
    }

    internal static HomesteadCommandResult PlaceBlueprintPlanAt(string name, Player player, Vector3 anchor, Quaternion anchorRotation, Quaternion chestRotation)
    {
        ZoneBlueprintFile blueprint = LoadBlueprint(name);
        string transformError = ValidateBlueprintTransforms(blueprint);
        if (!string.IsNullOrWhiteSpace(transformError))
        {
            return HomesteadCommandResult.Fail(transformError);
        }

        if (!ZoneTransformPayload.IsFinite(anchor))
        {
            return HomesteadCommandResult.Fail(
                HomesteadLocalization.Text("hs_blueprint_place_payload_missing_transform"));
        }

        anchorRotation = ZoneTransformPayload.SanitizeYawRotation(anchorRotation, Quaternion.identity);
        chestRotation = ZoneTransformPayload.SanitizeYawRotation(chestRotation, anchorRotation);
        Vector3 chestPosition = GetPlanChestPosition(blueprint, anchor, anchorRotation, chestRotation);
        if (!ZoneTransformPayload.IsFinite(chestPosition))
        {
            return HomesteadCommandResult.Fail(
                HomesteadLocalization.Text("hs_blueprint_place_payload_missing_transform"));
        }

        if (ZNet.instance != null && !ZNet.instance.IsServer())
        {
            ZoneBlueprintPlanRpc.RequestPlace(name, blueprint, anchor, anchorRotation, chestPosition, chestRotation);
            return HomesteadCommandResult.Ok(HomesteadLocalization.Format("hs_blueprint_plan_request_sent", name));
        }

        BlueprintLoadPlan plan = CreateLoadPlan(blueprint, anchor, anchorRotation);
        if (plan.Entries.Count == 0)
        {
            return HomesteadCommandResult.Fail(HomesteadLocalization.Format("hs_blueprint_no_valid_entries", name));
        }

        return ZoneBlueprintPlanChestPrefab.PlacePlanChest(name, player, anchor, anchorRotation, chestPosition, chestRotation);
    }

    internal static IEnumerator FinalizeBlueprintPlanAsync(
        string name,
        ZoneBlueprintFile blueprint,
        Player player,
        Vector3 anchor,
        Quaternion anchorRotation,
        Vector3 chestPosition,
        Dictionary<string, int> depositedMaterials,
        BlueprintBuildCostPolicy costPolicy,
        long creatorId,
        string creatorName,
        int creatorPlatformIndex,
        Func<bool> canContinue,
        Func<bool> tryCommit,
        Action<HomesteadCommandResult> onComplete)
    {
        Func<bool> reservationCanContinue = canContinue;
        canContinue = () => costPolicy.MatchesCurrent(player) && reservationCanContinue();
        if (!canContinue())
        {
            onComplete(HomesteadCommandResult.Fail(HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete")));
            yield break;
        }

        string transformError = ValidateBlueprintTransforms(blueprint);
        if (!string.IsNullOrWhiteSpace(transformError))
        {
            onComplete(HomesteadCommandResult.Fail(transformError));
            yield break;
        }

        BlueprintLoadPlan? plan = null;
        string planError = "";
        yield return CreateLoadPlanAsync(blueprint, anchor, anchorRotation, (value, error) =>
        {
            plan = value;
            planError = error;
        });

        if (!canContinue())
        {
            onComplete(HomesteadCommandResult.Fail(HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete")));
            yield break;
        }

        if (plan == null)
        {
            onComplete(HomesteadCommandResult.Fail(string.IsNullOrWhiteSpace(planError) ? HomesteadLocalization.Format("hs_blueprint_load_failed_plain", name) : planError));
            yield break;
        }

        if (plan.Entries.Count == 0)
        {
            onComplete(HomesteadCommandResult.Fail(HomesteadLocalization.Format("hs_blueprint_no_valid_entries", name)));
            yield break;
        }

        if (!ZoneLimitCompat.CanAddWearNTears(plan.Positions, out string limitReason))
        {
            onComplete(HomesteadCommandResult.Fail(limitReason));
            yield break;
        }

        bool debugBypass = costPolicy.DebugNoCost;
        if (!debugBypass)
        {
            string accessReason = "";
            yield return ValidateBuildAccessWithoutInventoryAsync(player, plan.Entries, costPolicy.NoBuildCost,
                chestPosition, value => accessReason = value);
            if (!canContinue())
            {
                onComplete(HomesteadCommandResult.Fail(HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete")));
                yield break;
            }

            if (!string.IsNullOrEmpty(accessReason))
            {
                onComplete(HomesteadCommandResult.Fail(accessReason));
                yield break;
            }

            List<ZoneBlueprintRequirement> requirements = [];
            yield return CollectRequirementsAsync(plan.Entries, costPolicy, value => requirements = value);
            if (!canContinue())
            {
                onComplete(HomesteadCommandResult.Fail(HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete")));
                yield break;
            }

            foreach (ZoneBlueprintRequirement requirement in requirements)
            {
                depositedMaterials.TryGetValue(requirement.ItemName, out int deposited);
                if (deposited < requirement.Amount)
                {
                    onComplete(HomesteadCommandResult.Fail(HomesteadLocalization.Format(
                        "hs_blueprint_missing_deposited",
                        HomesteadLocalization.MaybeLocalize(requirement.DisplayName),
                        deposited,
                        requirement.Amount)));
                    yield break;
                }
            }
        }

        Func<int>? rollbackTerrain = null;
        SpawnPlanResult? spawnResult = null;
        bool spawnRollbackAttempted = false;
        bool terrainRollbackAttempted = false;
        bool committed = false;
        try
        {
            bool terrainApplied = false;
            if (BlueprintConfig.ShouldApplyTerrainSupport(player) && plan.SupportContacts.Count > 0)
            {
                bool terrainReady = false;
                yield return HomesteadTerrainSupport.ApplyWorldSupportContactsAsync(
                    plan.SupportContacts,
                    player.GetPlayerID(),
                    debugBypass,
                    canContinue,
                    (success, changed, rollback) =>
                    {
                        terrainReady = success;
                        terrainApplied = changed;
                        rollbackTerrain = rollback;
                    });
                if (!terrainReady)
                {
                    if (!canContinue())
                    {
                        string cancelKey = terrainApplied
                            ? "hs_blueprint_terrain_rollback_incomplete"
                            : "hs_blueprint_confirmation_incomplete";
                        onComplete(HomesteadCommandResult.Fail(HomesteadLocalization.Text(cancelKey)));
                        yield break;
                    }

                    string key = terrainApplied
                        ? "hs_blueprint_terrain_rollback_incomplete"
                        : "hs_blueprint_terrain_apply_failed";
                    onComplete(HomesteadCommandResult.Fail(HomesteadLocalization.Text(key)));
                    yield break;
                }
            }

            if (!canContinue())
            {
                int rollbackFailures = 0;
                if (rollbackTerrain != null)
                {
                    rollbackFailures = rollbackTerrain();
                    terrainRollbackAttempted = true;
                }

                string message = rollbackFailures == 0
                    ? HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete")
                    : HomesteadLocalization.Format("hs_blueprint_confirmation_rollback_incomplete", rollbackFailures);
                onComplete(HomesteadCommandResult.Fail(message));
                yield break;
            }

            spawnResult = new SpawnPlanResult(plan.Entries.Count);
            yield return SpawnPlanAsync(plan, creatorId, creatorName, creatorPlatformIndex, spawnResult, canContinue);
            if (!canContinue() && spawnResult.Success)
            {
                spawnResult.Failure = "Blueprint confirmation was canceled.";
            }

            if (!spawnResult.Success)
            {
                int rollbackFailures = RollbackSpawnedPlan(spawnResult);
                spawnRollbackAttempted = true;
                if (rollbackTerrain != null)
                {
                    rollbackFailures += rollbackTerrain();
                    terrainRollbackAttempted = true;
                }

                string errorKey = rollbackFailures == 0
                    ? "hs_blueprint_plan_spawn_failed"
                    : "hs_blueprint_plan_spawn_rollback_incomplete";
                onComplete(HomesteadCommandResult.Fail(HomesteadLocalization.Format(
                    errorKey,
                    spawnResult.CreatedCount,
                    spawnResult.ExpectedCount,
                    rollbackFailures)));
                yield break;
            }

            bool chestCommitted = false;
            try
            {
                chestCommitted = canContinue() && tryCommit();
            }
            catch (Exception ex)
            {
                spawnResult.Failure = $"Blueprint chest commit failed: {ex.Message}";
            }

            if (!chestCommitted)
            {
                if (string.IsNullOrWhiteSpace(spawnResult.Failure))
                {
                    spawnResult.Failure = "Blueprint chest commit was canceled.";
                }

                int rollbackFailures = RollbackSpawnedPlan(spawnResult);
                spawnRollbackAttempted = true;
                if (rollbackTerrain != null)
                {
                    rollbackFailures += rollbackTerrain();
                    terrainRollbackAttempted = true;
                }

                string message = rollbackFailures == 0
                    ? HomesteadLocalization.Text("hs_blueprint_confirmation_incomplete")
                    : HomesteadLocalization.Format("hs_blueprint_confirmation_rollback_incomplete", rollbackFailures);
                onComplete(HomesteadCommandResult.Fail(message));
                yield break;
            }

            committed = true;
            onComplete(HomesteadCommandResult.Ok(
                HomesteadLocalization.Format(
                    "hs_blueprint_confirmed",
                    name,
                    spawnResult.CreatedCount,
                    terrainApplied ? HomesteadLocalization.Text("hs_common_yes") : HomesteadLocalization.Text("hs_common_no"))));
        }
        finally
        {
            if (!committed)
            {
                int rollbackFailures = 0;
                if (!spawnRollbackAttempted && spawnResult != null && spawnResult.ZdosToRollback.Count > 0)
                {
                    rollbackFailures += RollbackSpawnedPlan(spawnResult);
                }

                if (!terrainRollbackAttempted && rollbackTerrain != null)
                {
                    rollbackFailures += rollbackTerrain();
                }

                if (rollbackFailures > 0)
                {
                    _logger.LogError($"Blueprint confirmation cleanup finished with {rollbackFailures} rollback failures.");
                }
            }
        }
    }

    internal static List<string> GetBlueprintNames()
    {
        string directory = GetWorldBlueprintDirectory();
        if (!Directory.Exists(directory))
        {
            return [];
        }

        return Directory.GetFiles(directory, "*" + ZoneBlueprintFileFormat.BlueprintExtension)
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static bool TryLoadBlueprint(string name, out ZoneBlueprintFile blueprint)
    {
        try
        {
            blueprint = LoadBlueprint(name);
            return true;
        }
        catch
        {
            blueprint = null!;
            return false;
        }
    }

    internal static string SerializeBlueprintForStore(string name)
    {
        ZoneBlueprintFile blueprint = LoadBlueprint(name);
        return ZoneBlueprintFileFormat.Serialize(blueprint);
    }

    internal static string SaveBlueprintFromStore(string preferredName, ZoneBlueprintFile blueprint) =>
        SavePurchaseFile(preferredName, blueprint, "", out _);

    internal static string SavePurchaseFile(string preferredName, ZoneBlueprintFile blueprint, string receipt, out bool alreadySaved)
    {
        alreadySaved = false;
        string baseName = SanitizePathSegment(string.IsNullOrWhiteSpace(preferredName) ? "store_blueprint" : preferredName.Trim());
        if (receipt.Length != 0)
        {
            if (!Guid.TryParseExact(receipt, "N", out _)) throw new InvalidDataException("Invalid purchase receipt.");
            string directory = GetWorldBlueprintDirectory();
            Directory.CreateDirectory(directory);
            // A lost acknowledgement can replay after restart, including after a lower numbered name became free.
            foreach (string candidate in Directory.EnumerateFiles(directory, baseName + "*" + ZoneBlueprintFileFormat.BlueprintExtension))
            {
                if (!ZoneBlueprintFileFormat.HasPurchaseStamp(candidate, receipt)) continue;
                alreadySaved = true;
                blueprint.Name = Path.GetFileNameWithoutExtension(candidate);
                return candidate;
            }
        }
        string name = GetUniqueBlueprintName(baseName);
        blueprint.Name = name;
        return SaveBlueprint(name, blueprint, receipt);
    }

    internal static List<ZDO> FindBlueprintWearNTearZdos(Player player, ZoneAreaSelection selection)
    {
        List<ZDO> zdos = [];
        List<ZDO> nearby = [];

        ZoneAreaTargetOverlay.CollectNearbyZdos(selection, nearby);
        foreach (ZDO zdo in nearby)
        {
            if (IsHomesteadBlueprintChest(zdo))
            {
                continue;
            }

            if (!TryReadSavableWearNTear(zdo, out _))
            {
                continue;
            }

            if (!selection.Contains(zdo.GetPosition()))
            {
                continue;
            }

            zdos.Add(zdo);
        }

        return zdos;
    }

    internal static bool IsHomesteadBlueprintChest(ZDO zdo)
    {
        if (zdo == null || !zdo.IsValid())
        {
            return false;
        }

        int prefab = zdo.GetPrefab();
        return prefab == ZoneBlueprintPlanChestPrefab.PrefabHash;
    }

    internal static bool IsHomesteadBlueprintChestPrefab(GameObject? prefab)
    {
        if (!prefab)
        {
            return false;
        }

        string prefabName = Utils.GetPrefabName(prefab);
        return string.Equals(prefabName, ZoneBlueprintPlanChestPrefab.PrefabName, StringComparison.OrdinalIgnoreCase);
    }

    internal static ZoneBlueprintFile CaptureBlueprintFromZdos(
        string name,
        Player player,
        Vector3 anchor,
        Quaternion anchorRotation,
        IEnumerable<ZDO> sourceZdos,
        float radius,
        IEnumerable<Vector3>? worldSnapPoints = null)
    {
        Quaternion inverseAnchorRotation = Quaternion.Inverse(anchorRotation);
        List<ZoneBlueprintEntry> entries = [];
        List<TerrainContactSource> terrainContactSources = [];

        foreach (ZDO zdo in sourceZdos.ToList())
        {
            if (!TryReadSavableWearNTear(zdo, out GameObject prefab))
            {
                continue;
            }

            Vector3 position = zdo.GetPosition();
            Quaternion rotation = zdo.GetRotation();
            Vector3 scale = ReadScale(zdo, prefab);

            Vector3 localPosition = inverseAnchorRotation * (position - anchor);
            Quaternion localRotation = inverseAnchorRotation * rotation;
            entries.Add(new ZoneBlueprintEntry
            {
                Prefab = Utils.GetPrefabName(prefab),
                LocalPos = ToArray(localPosition),
                LocalRot = ToArray(localRotation),
                Scale = ToArray(scale),
                Text = ReadBlueprintText(zdo, prefab)
            });

            terrainContactSources.Add(new TerrainContactSource(prefab, position, rotation, scale));
        }

        List<TerrainWorldContact> worldTerrainContacts = BlueprintTerrainContactSampler.CaptureWorldContacts(
            terrainContactSources,
            BlueprintConfig.TerrainSupportContactTolerance);
        List<ZoneBlueprintTerrainContact> terrainContacts = BlueprintTerrainContactSampler.ToBlueprintContacts(
            anchor,
            inverseAnchorRotation,
            worldTerrainContacts);

        return new ZoneBlueprintFile
        {
            Name = name,
            Creator = player.GetPlayerName(),
            World = GetWorldName(),
            SavedAt = HomesteadTimestamp.Now(),
            Radius = radius,
            Entries = entries
                .OrderBy(entry => entry.Prefab, StringComparer.Ordinal)
                .ThenBy(entry => entry.LocalPos[0])
                .ThenBy(entry => entry.LocalPos[2])
                .ThenBy(entry => entry.LocalPos[1])
                .ToList(),
            SnapPoints = CreateBlueprintSnapPoints(anchor, inverseAnchorRotation, worldSnapPoints),
            TerrainContacts = terrainContacts
        };
    }

    private static List<ZoneBlueprintSnapPoint> CreateBlueprintSnapPoints(
        Vector3 anchor,
        Quaternion inverseAnchorRotation,
        IEnumerable<Vector3>? worldSnapPoints)
    {
        List<ZoneBlueprintSnapPoint> snapPoints = [];
        if (worldSnapPoints == null)
        {
            return snapPoints;
        }

        foreach (Vector3 worldPoint in worldSnapPoints)
        {
            if (!ZoneTransformPayload.IsFinite(worldPoint))
            {
                continue;
            }

            Vector3 localPoint = inverseAnchorRotation * (worldPoint - anchor);
            TryAddBlueprintSnapPoint(snapPoints, localPoint);
            if (snapPoints.Count >= MaxBlueprintSnapPointCount)
            {
                break;
            }
        }

        return snapPoints;
    }

    internal static ZoneBlueprintFile LoadBlueprintForPlan(string name)
    {
        return LoadPlanBlueprint(name);
    }

    internal static BlueprintLoadPlan CreateLoadPlanForBlueprint(ZoneBlueprintFile blueprint, Vector3 anchor, Quaternion anchorRotation)
    {
        return CreateLoadPlan(blueprint, anchor, anchorRotation);
    }

    internal static HomesteadCommandResult SaveUploadedBlueprintForPlan(
        string preferredName,
        ZoneBlueprintFile blueprint,
        long playerId,
        out string savedName)
    {
        savedName = "";
        string validationError = ValidateBlueprintFile(blueprint);
        if (!string.IsNullOrWhiteSpace(validationError))
        {
            return HomesteadCommandResult.Fail(validationError);
        }

        string requestedName = SanitizePathSegment(string.IsNullOrWhiteSpace(preferredName) ? blueprint.Name : preferredName);
        string requestedPath = GetPlanGhostBlueprintPath(requestedName);
        Directory.CreateDirectory(Path.GetDirectoryName(requestedPath)!);
        blueprint.World = GetWorldName();

        if (File.Exists(requestedPath))
        {
            try
            {
                ZoneBlueprintFile existing = ZoneBlueprintFileFormat.ReadFile(requestedPath);
                string existingText = ZoneBlueprintFileFormat.Serialize(existing);
                string incomingText = ZoneBlueprintFileFormat.Serialize(CloneForName(blueprint, requestedName));
                if (string.Equals(existingText, incomingText, StringComparison.Ordinal))
                {
                    savedName = requestedName;
                    return HomesteadCommandResult.Ok(HomesteadLocalization.Format("hs_blueprint_server_already_has", savedName));
                }
            }
            catch
            {
                // If the existing file is unreadable, avoid overwriting it and create a unique upload name.
            }

            requestedName = GetUniquePlanGhostBlueprintName($"{requestedName}_p{Math.Abs(playerId)}");
        }

        blueprint.Name = requestedName;
        string path = GetPlanGhostBlueprintPath(requestedName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ZoneBlueprintFileFormat.WriteFile(path, blueprint);
        savedName = requestedName;
        return HomesteadCommandResult.Ok(HomesteadLocalization.Format("hs_blueprint_uploaded_to_server", savedName));
    }

    internal static string SerializePreviewBlueprintForPlan(string name)
    {
        ZoneBlueprintFile blueprint = LoadPlanBlueprint(name);
        if (!ZoneBlueprintNetworkPayload.TryCreatePreviewText(blueprint, out string blueprintText, out string reason))
        {
            throw new InvalidOperationException(reason);
        }

        return blueprintText;
    }

    internal static List<ZoneBlueprintRequirement> CollectRequirements(BlueprintLoadPlan plan)
    {
        return CollectRequirements(plan.Entries);
    }

    internal static Dictionary<string, ZoneBlueprintRequirement> GetEntryRequirements(BlueprintLoadEntry entry)
    {
        Dictionary<string, ZoneBlueprintRequirement> requirements = [];
        AccumulateEntryRequirements(requirements, entry);
        return requirements;
    }

    private static void AccumulateEntryRequirements(
        Dictionary<string, ZoneBlueprintRequirement> requirements,
        BlueprintLoadEntry entry,
        BlueprintBuildCostPolicy policy)
    {
        Piece piece = entry.Prefab.GetComponent<Piece>();
        if (piece != null && !policy.IsFree(piece))
        {
            AccumulateEntryRequirements(requirements, entry);
        }
    }

    private static void AccumulateEntryRequirements(
        Dictionary<string, ZoneBlueprintRequirement> requirements,
        BlueprintLoadEntry entry)
    {
        Piece piece = entry.Prefab.GetComponent<Piece>();
        if (piece == null)
        {
            return;
        }

        foreach (Piece.Requirement requirement in piece.m_resources)
        {
            if (!requirement.m_resItem || requirement.m_amount <= 0)
            {
                continue;
            }

            string itemName = requirement.m_resItem.m_itemData.m_shared.m_name;
            if (!requirements.TryGetValue(itemName, out ZoneBlueprintRequirement aggregate))
            {
                aggregate = new ZoneBlueprintRequirement
                {
                    ItemName = itemName,
                    PrefabName = Utils.GetPrefabName(requirement.m_resItem.gameObject),
                    DisplayName = requirement.m_resItem.m_itemData.m_shared.m_name
                };
                requirements[itemName] = aggregate;
            }

            aggregate.Amount = ZoneMaterialEscrow.AddAmountsSaturating(aggregate.Amount, requirement.GetAmount(0));
        }
    }

    internal static List<ZoneBlueprintCraftingStationRequirement> CollectCraftingStations(BlueprintLoadPlan plan)
    {
        Dictionary<string, ZoneBlueprintCraftingStationRequirement> stations = new(StringComparer.Ordinal);
        foreach (BlueprintLoadEntry entry in plan.Entries)
        {
            Piece piece = entry.Prefab.GetComponent<Piece>();
            CraftingStation? station = piece != null ? piece.m_craftingStation : null;
            if (station == null)
            {
                continue;
            }

            string stationName = station.m_name;
            if (string.IsNullOrWhiteSpace(stationName) || stations.ContainsKey(stationName))
            {
                continue;
            }

            stations[stationName] = new ZoneBlueprintCraftingStationRequirement
            {
                StationName = stationName,
                PrefabName = Utils.GetPrefabName(station.gameObject),
                DisplayName = stationName
            };
        }

        return stations.Values.OrderBy(station => station.StationName, StringComparer.Ordinal).ToList();
    }

    internal static Vector3 GetPlanChestPosition(ZoneBlueprintFile blueprint, Vector3 anchor, Quaternion anchorRotation)
    {
        return GetPlanChestPosition(blueprint, anchor, anchorRotation, anchorRotation);
    }

    internal static Vector3 GetPlanChestPosition(ZoneBlueprintFile blueprint, Vector3 anchor, Quaternion anchorRotation, Quaternion chestRotation)
    {
        return ResolvePlanChestPosition(anchor, GetPlanChestOffset(blueprint, anchorRotation, chestRotation));
    }

    internal static List<Vector3> GetPreviewChestPoints(ZoneBlueprintFile blueprint)
    {
        var points = new List<Vector3>(blueprint.Entries.Count);
        foreach (ZoneBlueprintEntry entry in blueprint.Entries)
            if (IsLoadableBlueprintEntry(entry)) points.Add(FromVector(entry.LocalPos));
        return points;
    }

    internal static Vector3? GetPlanChestOffset(ZoneBlueprintFile blueprint, Quaternion anchorRotation, Quaternion chestRotation,
        List<Vector3>? previewPoints = null)
    {
        Quaternion inverseChestRotation = Quaternion.Inverse(chestRotation);
        bool hasPosition = false;
        float minX = 0f;
        float maxX = 0f;
        float minZ = 0f;
        int count = previewPoints?.Count ?? blueprint.Entries.Count;
        for (int i = 0; i < count; i++)
        {
            Vector3 point;
            if (previewPoints != null)
            {
                point = previewPoints[i];
            }
            else
            {
                ZoneBlueprintEntry entry = blueprint.Entries[i];
                if (!IsLoadableBlueprintEntry(entry)) continue;
                point = FromVector(entry.LocalPos);
            }

            Vector3 position = inverseChestRotation * (anchorRotation * point);
            if (!hasPosition)
            {
                minX = maxX = position.x;
                minZ = position.z;
                hasPosition = true;
                continue;
            }

            // Preserve Enumerable.Min/Max's different NaN handling and first-value ties.
            if (position.x < minX || float.IsNaN(position.x))
            {
                minX = position.x;
            }

            if (position.x > maxX || float.IsNaN(maxX))
            {
                maxX = position.x;
            }

            if (position.z < minZ || float.IsNaN(position.z))
            {
                minZ = position.z;
            }
        }

        if (!hasPosition)
        {
            return null;
        }

        Vector3 local = new((minX + maxX) * 0.5f, 0f, minZ - 2.5f);
        return chestRotation * local;
    }

    internal static Vector3 ResolvePlanChestPosition(Vector3 anchor, Vector3? offset)
    {
        if (!offset.HasValue) return anchor;
        Vector3 world = anchor + offset.Value;
        world.y = HomesteadTerrainSupport.SampleGroundY(world.x, world.z, anchor.y);
        return world;
    }

    private static BlueprintLoadPlan CreateLoadPlan(ZoneBlueprintFile blueprint, Vector3 anchor, Quaternion anchorRotation)
    {
        List<BlueprintLoadEntry> entries = [];
        List<Vector3> positions = [];

        for (int index = 0; index < blueprint.Entries.Count; index++)
        {
            ZoneBlueprintEntry entry = blueprint.Entries[index];
            if (!TryCreateLoadEntry(blueprint, entry, anchor, anchorRotation, out BlueprintLoadEntry? loadEntry, out string error))
            {
                throw new InvalidOperationException(error);
            }

            if (loadEntry == null)
            {
                continue;
            }

            loadEntry.SourceIndex = index;
            entries.Add(loadEntry);
            positions.Add(loadEntry.Position);
        }

        List<Vector3> supportContacts = new(blueprint.TerrainContacts.Count);
        foreach (ZoneBlueprintTerrainContact contact in blueprint.TerrainContacts)
        {
            if (!TryCreateWorldTerrainContact(contact, anchor, anchorRotation, out Vector3 worldContact))
            {
                throw new InvalidOperationException(
                    HomesteadLocalization.Format("hs_blueprint_terrain_contact_invalid", blueprint.Name));
            }

            supportContacts.Add(worldContact);
        }

        return new BlueprintLoadPlan(entries, positions, supportContacts);
    }

    private static IEnumerator CreateLoadPlanAsync(ZoneBlueprintFile blueprint, Vector3 anchor, Quaternion anchorRotation, Action<BlueprintLoadPlan?, string> onComplete)
    {
        List<BlueprintLoadEntry> entries = [];
        List<Vector3> positions = [];
        int processedSinceYield = 0;

        foreach (ZoneBlueprintEntry entry in blueprint.Entries)
        {
            if (!TryCreateLoadEntry(blueprint, entry, anchor, anchorRotation, out BlueprintLoadEntry? loadEntry, out string error))
            {
                onComplete(null, error);
                yield break;
            }

            if (loadEntry != null)
            {
                entries.Add(loadEntry);
                positions.Add(loadEntry.Position);
            }

            processedSinceYield++;
            if (processedSinceYield >= BlueprintPlanBatchSize)
            {
                processedSinceYield = 0;
                yield return null;
            }
        }

        List<Vector3> supportContacts = new(blueprint.TerrainContacts.Count);
        foreach (ZoneBlueprintTerrainContact contact in blueprint.TerrainContacts)
        {
            if (!TryCreateWorldTerrainContact(contact, anchor, anchorRotation, out Vector3 worldContact))
            {
                onComplete(
                    null,
                    HomesteadLocalization.Format("hs_blueprint_terrain_contact_invalid", blueprint.Name));
                yield break;
            }

            supportContacts.Add(worldContact);
            processedSinceYield++;
            if (processedSinceYield >= BlueprintPlanBatchSize)
            {
                processedSinceYield = 0;
                yield return null;
            }
        }

        onComplete(new BlueprintLoadPlan(entries, positions, supportContacts), "");
    }

    private static bool TryCreateLoadEntry(
        ZoneBlueprintFile blueprint,
        ZoneBlueprintEntry entry,
        Vector3 anchor,
        Quaternion anchorRotation,
        out BlueprintLoadEntry? loadEntry,
        out string error)
    {
        loadEntry = null;
        error = "";
        if (!TryCreateWorldEntryTransform(
                entry,
                anchor,
                anchorRotation,
                out Vector3 position,
                out Quaternion rotation,
                out Vector3 scale))
        {
            error = HomesteadLocalization.Format(
                "hs_blueprint_entry_transform_invalid",
                blueprint.Name,
                entry.Prefab);
            return false;
        }

        GameObject prefab = ZNetScene.instance.GetPrefab(entry.Prefab);
        if (!prefab)
        {
            LogMissingPrefabOnce(blueprint.Name, entry.Prefab);
            return true;
        }

        if (prefab.GetComponent<WearNTear>() == null || !HasBuildRecipe(prefab))
        {
            return true;
        }

        loadEntry = new BlueprintLoadEntry(entry, prefab, position, rotation, scale);
        return true;
    }

    internal static bool IsLoadableBlueprintEntry(ZoneBlueprintEntry entry)
    {
        return IsLoadableBlueprintEntry(entry, out _);
    }

    internal static bool IsLoadableBlueprintEntry(ZoneBlueprintEntry entry, out bool missingPrefab)
    {
        missingPrefab = false;
        if (!TryNormalizeBlueprintEntryTransform(entry, out _, out _, out _))
        {
            return false;
        }

        GameObject? prefab = ZNetScene.instance?.GetPrefab(entry.Prefab);
        if (!prefab)
        {
            missingPrefab = true;
            return false;
        }

        return prefab && prefab.GetComponent<WearNTear>() != null && HasBuildRecipe(prefab);
    }

    internal static string ValidateBlueprintTransforms(ZoneBlueprintFile blueprint)
    {
        foreach (ZoneBlueprintEntry entry in blueprint.Entries)
        {
            if (!TryNormalizeBlueprintEntryTransform(entry, out _, out _, out _))
            {
                return HomesteadLocalization.Format(
                    "hs_blueprint_entry_transform_invalid",
                    blueprint.Name,
                    entry.Prefab);
            }
        }

        foreach (ZoneBlueprintTerrainContact contact in blueprint.TerrainContacts)
        {
            if (!TryReadBlueprintTerrainContact(contact, out _))
            {
                return HomesteadLocalization.Format("hs_blueprint_terrain_contact_invalid", blueprint.Name);
            }
        }

        if (!TryNormalizeBlueprintSnapPoints(blueprint))
        {
            return HomesteadLocalization.Format(
                "hs_blueprint_entry_transform_invalid",
                blueprint.Name,
                "snap point");
        }

        return "";
    }

    internal static bool TryReadBlueprintSnapPoint(ZoneBlueprintSnapPoint snapPoint, out Vector3 localPoint)
    {
        localPoint = default;
        if (snapPoint == null)
        {
            return false;
        }

        localPoint = new Vector3(snapPoint.LocalX, snapPoint.LocalY, snapPoint.LocalZ);
        return ZoneTransformPayload.IsFinite(localPoint) && IsWithinBlueprintOffset(localPoint);
    }

    internal static bool TryAddBlueprintSnapPoint(List<ZoneBlueprintSnapPoint> snapPoints, Vector3 localPoint)
    {
        if (snapPoints == null ||
            snapPoints.Count >= MaxBlueprintSnapPointCount ||
            !ZoneTransformPayload.IsFinite(localPoint) ||
            !IsWithinBlueprintOffset(localPoint))
        {
            return false;
        }

        float dedupeDistanceSquared = BlueprintSnapPointDedupeDistance * BlueprintSnapPointDedupeDistance;
        foreach (ZoneBlueprintSnapPoint existing in snapPoints)
        {
            if (TryReadBlueprintSnapPoint(existing, out Vector3 existingPoint) &&
                (existingPoint - localPoint).sqrMagnitude <= dedupeDistanceSquared)
            {
                return false;
            }
        }

        snapPoints.Add(new ZoneBlueprintSnapPoint
        {
            LocalX = localPoint.x,
            LocalY = localPoint.y,
            LocalZ = localPoint.z
        });
        return true;
    }

    private static bool TryNormalizeBlueprintSnapPoints(ZoneBlueprintFile blueprint)
    {
        if (blueprint.SnapPoints == null || blueprint.SnapPoints.Count > MaxBlueprintSnapPointCount)
        {
            return false;
        }

        List<ZoneBlueprintSnapPoint> normalized = [];
        foreach (ZoneBlueprintSnapPoint snapPoint in blueprint.SnapPoints)
        {
            if (!TryReadBlueprintSnapPoint(snapPoint, out Vector3 localPoint))
            {
                return false;
            }

            TryAddBlueprintSnapPoint(normalized, localPoint);
        }

        blueprint.SnapPoints = normalized;
        return true;
    }

    private static bool TryCreateWorldEntryTransform(
        ZoneBlueprintEntry entry,
        Vector3 anchor,
        Quaternion anchorRotation,
        out Vector3 position,
        out Quaternion rotation,
        out Vector3 scale)
    {
        position = default;
        rotation = default;
        scale = default;
        if (!ZoneTransformPayload.IsFinite(anchor) ||
            !TryNormalizeQuaternion(anchorRotation, out Quaternion normalizedAnchorRotation) ||
            !TryNormalizeBlueprintEntryTransform(entry, out Vector3 localPosition, out Quaternion localRotation, out scale))
        {
            return false;
        }

        position = anchor + normalizedAnchorRotation * localPosition;
        Quaternion worldRotation = normalizedAnchorRotation * localRotation;
        Vector3 worldOffset = position - anchor;
        return ZoneTransformPayload.IsFinite(position) &&
               IsWithinBlueprintOffset(worldOffset) &&
               TryNormalizeQuaternion(worldRotation, out rotation);
    }

    private static bool TryNormalizeBlueprintEntryTransform(
        ZoneBlueprintEntry entry,
        out Vector3 localPosition,
        out Quaternion localRotation,
        out Vector3 scale)
    {
        localPosition = default;
        localRotation = default;
        scale = default;
        if (entry.LocalPos == null ||
            entry.LocalRot == null ||
            entry.Scale == null ||
            entry.LocalPos.Length < 3 ||
            entry.LocalRot.Length < 4 ||
            entry.Scale.Length < 3)
        {
            return false;
        }

        localPosition = FromVector(entry.LocalPos);
        scale = FromVector(entry.Scale);
        if (!ZoneTransformPayload.IsFinite(localPosition) ||
            !IsWithinBlueprintOffset(localPosition) ||
            !ZoneTransformPayload.IsFinite(scale) ||
            Mathf.Abs(scale.x) > MaxBlueprintScaleComponent ||
            Mathf.Abs(scale.y) > MaxBlueprintScaleComponent ||
            Mathf.Abs(scale.z) > MaxBlueprintScaleComponent ||
            !TryNormalizeQuaternion(FromQuaternion(entry.LocalRot), out localRotation))
        {
            return false;
        }

        entry.LocalRot[0] = localRotation.x;
        entry.LocalRot[1] = localRotation.y;
        entry.LocalRot[2] = localRotation.z;
        entry.LocalRot[3] = localRotation.w;
        return true;
    }

    private static bool TryCreateWorldTerrainContact(
        ZoneBlueprintTerrainContact contact,
        Vector3 anchor,
        Quaternion anchorRotation,
        out Vector3 worldContact)
    {
        worldContact = default;
        if (!ZoneTransformPayload.IsFinite(anchor) ||
            !TryNormalizeQuaternion(anchorRotation, out Quaternion normalizedAnchorRotation) ||
            !TryReadBlueprintTerrainContact(contact, out Vector3 localContact))
        {
            return false;
        }

        worldContact = anchor + normalizedAnchorRotation * localContact;
        return ZoneTransformPayload.IsFinite(worldContact) &&
               IsWithinBlueprintOffset(worldContact - anchor);
    }

    private static bool TryReadBlueprintTerrainContact(
        ZoneBlueprintTerrainContact contact,
        out Vector3 localContact)
    {
        localContact = new Vector3(contact.LocalX, contact.LocalY, contact.LocalZ);
        return ZoneTransformPayload.IsFinite(localContact) && IsWithinBlueprintOffset(localContact);
    }

    private static bool IsWithinBlueprintOffset(Vector3 offset)
    {
        if (Mathf.Abs(offset.y) > MaxBlueprintVerticalOffset)
        {
            return false;
        }

        float horizontalSquared = offset.x * offset.x + offset.z * offset.z;
        return ZoneTransformPayload.IsFinite(horizontalSquared) &&
               horizontalSquared <= MaxBlueprintHorizontalOffset * MaxBlueprintHorizontalOffset;
    }

    private static bool TryNormalizeQuaternion(Quaternion value, out Quaternion normalized)
    {
        normalized = default;
        if (!ZoneTransformPayload.IsFinite(value))
        {
            return false;
        }

        float magnitudeSquared =
            value.x * value.x +
            value.y * value.y +
            value.z * value.z +
            value.w * value.w;
        if (!ZoneTransformPayload.IsFinite(magnitudeSquared) || magnitudeSquared < 0.0001f)
        {
            return false;
        }

        float inverseMagnitude = 1f / Mathf.Sqrt(magnitudeSquared);
        normalized = new Quaternion(
            value.x * inverseMagnitude,
            value.y * inverseMagnitude,
            value.z * inverseMagnitude,
            value.w * inverseMagnitude);
        return ZoneTransformPayload.IsFinite(normalized);
    }

    private static void LogMissingPrefabOnce(string blueprintName, string prefabName)
    {
        string key = $"{blueprintName}\n{prefabName}";
        if (MissingPrefabWarnings.Add(key))
        {
            _logger.LogWarning($"Skipping missing prefab '{prefabName}' while loading blueprint '{blueprintName}'.");
        }
    }

    private static IEnumerator SpawnPlanAsync(
        BlueprintLoadPlan plan,
        long playerId,
        string playerName,
        int creatorPlatformIndex,
        SpawnPlanResult result,
        Func<bool> canContinue)
    {
        int processedSinceYield = 0;

        foreach (BlueprintLoadEntry item in plan.Entries)
        {
            if (!canContinue())
            {
                result.Failure = "Blueprint confirmation was canceled.";
                break;
            }

            if (!TrySpawnPlanEntry(item, playerId, playerName, creatorPlatformIndex, out ZDO? zdo, out string failure))
            {
                if (zdo != null)
                {
                    result.ZdosToRollback.Add(zdo);
                }

                result.Failure = failure;
                break;
            }

            result.CreatedCount++;
            result.ZdosToRollback.Add(zdo!);

            processedSinceYield++;
            if (processedSinceYield >= BlueprintPlanBatchSize)
            {
                processedSinceYield = 0;
                yield return null;
            }
        }
    }

    private static bool TrySpawnPlanEntry(
        BlueprintLoadEntry item,
        long playerId,
        string playerName,
        int creatorPlatformIndex,
        out ZDO? zdo,
        out string failure)
    {
        zdo = null;
        failure = "";
        try
        {
            if (ZDOMan.instance == null || !item.Prefab || ZNetScene.instance == null)
            {
                failure = $"Could not initialize '{item.Entry.Prefab}'.";
                return false;
            }

            CreatePieceZdo(item, playerId, playerName, creatorPlatformIndex, out zdo);
            GameObject spawned = ZNetScene.instance.CreateObject(zdo);
            if (!spawned)
            {
                failure = $"Could not create '{item.Entry.Prefab}'.";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            failure = ex.Message;
            return false;
        }
    }

    // Assign the output before initializing fields so a failed initialization can be rolled back.
    internal static void CreatePieceZdo(BlueprintLoadEntry item, long playerId, string playerName,
        int creatorPlatformIndex, out ZDO zdo)
    {
        int prefabHash = StringExtensionMethods.GetStableHashCode(item.Prefab.name);
        zdo = ZDOMan.instance.CreateNewZDO(item.Position, prefabHash)
            ?? throw new InvalidOperationException($"Could not initialize '{item.Entry.Prefab}'.");
        zdo.SetPrefab(prefabHash);
        zdo.SetRotation(item.Rotation);
        ZNetView prefabView = item.Prefab.GetComponent<ZNetView>();
        if (prefabView != null)
        {
            zdo.Persistent = prefabView.m_persistent;
            zdo.Distant = prefabView.m_distant;
            zdo.Type = prefabView.m_type;
        }
        zdo.Set(ZDOVars.s_scaleHash, item.Scale);
        ApplyBlueprintText(item, zdo);
        zdo.Set(ZDOVars.s_creator, playerId);
        zdo.Set(ZDOVars.s_creatorName, playerName);
        if (creatorPlatformIndex >= 0) zdo.Set(ZDOVars.s_creatorIndex, creatorPlatformIndex);
        zdo.Set(BlueprintPlacedHash, true);
    }

    private static int RollbackSpawnedPlan(SpawnPlanResult result)
    {
        int failures = 0;
        for (int index = result.ZdosToRollback.Count - 1; index >= 0; index--)
        {
            ZDO zdo = result.ZdosToRollback[index];
            try
            {
                SavedZdoHelper.Destroy(zdo);
            }
            catch (Exception ex)
            {
                failures++;
                _logger.LogError($"Failed to roll back blueprint plan object {zdo.m_uid}: {ex}");
            }
        }

        try
        {
            SavedZdoHelper.FlushDestroyed();
        }
        catch (Exception ex)
        {
            failures++;
            _logger.LogError($"Failed to flush rolled-back blueprint plan objects: {ex}");
        }

        if (!string.IsNullOrWhiteSpace(result.Failure))
        {
            _logger.LogWarning(
                $"Blueprint plan spawn stopped after {result.CreatedCount}/{result.ExpectedCount} objects: {result.Failure}");
        }

        return failures;
    }

    private static void ApplyBlueprintText(BlueprintLoadEntry item, ZDO zdo)
    {
        if (string.IsNullOrEmpty(item.Entry.Text) || item.Prefab.GetComponent<TextReceiver>() == null)
        {
            return;
        }

        zdo.Set(ZDOVars.s_text, item.Entry.Text);
    }

    private sealed class SpawnPlanResult
    {
        public SpawnPlanResult(int expectedCount)
        {
            ExpectedCount = expectedCount;
        }

        public int ExpectedCount { get; }
        public int CreatedCount { get; set; }
        public string Failure { get; set; } = "";
        public List<ZDO> ZdosToRollback { get; } = [];
        public bool Success => CreatedCount == ExpectedCount && string.IsNullOrWhiteSpace(Failure);
    }

    private static List<ZoneBlueprintRequirement> CollectRequirements(IEnumerable<BlueprintLoadEntry> entries)
    {
        Dictionary<string, ZoneBlueprintRequirement> requirements = [];
        foreach (BlueprintLoadEntry entry in entries)
        {
            AccumulateEntryRequirements(requirements, entry);
        }

        return requirements.Values.OrderBy(requirement => requirement.ItemName, StringComparer.Ordinal).ToList();
    }

    private static IEnumerator CollectRequirementsAsync(IEnumerable<BlueprintLoadEntry> entries, BlueprintBuildCostPolicy policy, Action<List<ZoneBlueprintRequirement>> onComplete)
    {
        Dictionary<string, ZoneBlueprintRequirement> requirements = [];
        int processedSinceYield = 0;

        foreach (BlueprintLoadEntry entry in entries)
        {
            AccumulateEntryRequirements(requirements, entry, policy);

            processedSinceYield++;
            if (processedSinceYield >= BlueprintPlanBatchSize)
            {
                processedSinceYield = 0;
                yield return null;
            }
        }

        onComplete(requirements.Values.OrderBy(requirement => requirement.ItemName, StringComparer.Ordinal).ToList());
    }

    internal static bool HasBuildStation(string name, Vector3 chestPosition) =>
        ZoneSystem.instance.GetGlobalKey(GlobalKeys.NoWorkbench) ||
        ZoneBuildCameraStationRangePatch.CoversPoint(name, chestPosition);

    internal static string BuildAccessError(Player player, BlueprintLoadEntry entry, bool skipKnowledgeAndStations,
        Vector3 chestPosition, HashSet<string> checkedStations)
    {
        Piece piece = entry.Prefab.GetComponent<Piece>();
        if (piece != null)
        {
            // IsKnown also checks DLC ownership. Preserve that condition when
            // Hammer mode skips only recipe discovery and crafting stations.
            if (skipKnowledgeAndStations && !string.IsNullOrEmpty(piece.m_dlc) &&
                (DLCMan.instance == null || !DLCMan.instance.IsDLCInstalled(piece.m_dlc)))
            {
                return HomesteadLocalization.Format("hs_blueprint_missing_dlc", entry.Entry.Prefab);
            }

            if (!skipKnowledgeAndStations && !player.HaveRequirements(piece, Player.RequirementMode.IsKnown))
            {
                return HomesteadLocalization.Format("hs_blueprint_missing_known_station_or_materials", entry.Entry.Prefab);
            }

            // Optional supported pieces can be skipped. Only cache successful checks.
            if (!skipKnowledgeAndStations && piece.m_craftingStation != null &&
                !checkedStations.Contains(piece.m_craftingStation.m_name))
            {
                if (!HasBuildStation(piece.m_craftingStation.m_name, chestPosition))
                    return HomesteadLocalization.Format("hs_blueprint_missing_crafting_station", entry.Entry.Prefab);
                checkedStations.Add(piece.m_craftingStation.m_name);
            }
        }
        return "";
    }

    private static IEnumerator ValidateBuildAccessWithoutInventoryAsync(Player player, IEnumerable<BlueprintLoadEntry> entries,
        bool skipKnowledgeAndStations, Vector3 chestPosition, Action<string> onComplete)
    {
        int processedSinceYield = 0;
        HashSet<string> checkedStations = new(StringComparer.Ordinal);

        foreach (BlueprintLoadEntry entry in entries)
        {
            string error = BuildAccessError(player, entry, skipKnowledgeAndStations, chestPosition, checkedStations);
            if (error.Length > 0)
            {
                onComplete(error);
                yield break;
            }

            processedSinceYield++;
            if (processedSinceYield >= BlueprintPlanBatchSize)
            {
                processedSinceYield = 0;
                yield return null;
            }
        }

        onComplete("");
    }

    internal static bool TryReadWearNTear(ZDO zdo, out GameObject prefab)
    {
        prefab = null!;
        if (zdo == null || !zdo.IsValid())
        {
            return false;
        }

        prefab = ZNetScene.instance.GetPrefab(zdo.GetPrefab());
        return prefab && prefab.GetComponent<WearNTear>() != null && prefab.GetComponent<ZNetView>() != null;
    }

    internal static bool TryReadSavableWearNTear(ZDO zdo, out GameObject prefab)
    {
        return TryReadWearNTear(zdo, out prefab) && HasBuildRecipe(prefab);
    }

    internal static bool HasBuildRecipe(GameObject? prefab)
    {
        if (!prefab)
        {
            return false;
        }

        Piece piece = prefab.GetComponent<Piece>();
        if (piece == null || piece.m_resources == null)
        {
            return false;
        }

        return HasResourceCost(piece) && IsRegisteredPlayerBuildPiece(prefab);
    }

    private static bool HasResourceCost(Piece piece)
    {
        return piece.m_resources.Any(requirement => requirement.m_resItem && requirement.m_amount > 0);
    }

    private static bool IsRegisteredPlayerBuildPiece(GameObject prefab)
    {
        string prefabName = Utils.GetPrefabName(prefab);
        if (string.IsNullOrWhiteSpace(prefabName))
        {
            return false;
        }

        ObjectDB? objectDb = ObjectDB.instance;
        if (objectDb == null || objectDb.m_items == null)
        {
            return false;
        }

        if (_buildRecipeCacheObjectDbCount != objectDb.m_items.Count)
        {
            BuildRecipeCache.Clear();
            _buildRecipeCacheObjectDbCount = objectDb.m_items.Count;
        }

        if (BuildRecipeCache.TryGetValue(prefabName, out bool cached))
        {
            return cached;
        }

        foreach (GameObject itemPrefab in objectDb.m_items)
        {
            ItemDrop itemDrop = itemPrefab ? itemPrefab.GetComponent<ItemDrop>() : null!;
            PieceTable? pieceTable = itemDrop?.m_itemData.m_shared.m_buildPieces;
            if (pieceTable?.m_pieces == null)
            {
                continue;
            }

            if (pieceTable.m_pieces.Any(piecePrefab =>
                    piecePrefab &&
                    string.Equals(Utils.GetPrefabName(piecePrefab), prefabName, StringComparison.Ordinal)))
            {
                BuildRecipeCache[prefabName] = true;
                return true;
            }
        }

        BuildRecipeCache[prefabName] = false;
        return false;
    }

    private static ZoneBlueprintFile LoadBlueprint(string name)
    {
        string path = GetBlueprintPath(name);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Homestead blueprint not found: {path}");
        }

        return ZoneBlueprintFileFormat.ReadFile(path);
    }

    private static ZoneBlueprintFile LoadPlanBlueprint(string name)
    {
        if (ZNet.instance != null && !ZNet.instance.IsServer())
        {
            if (ZoneBlueprintPlanRpc.TryGetCachedPreview(name, out ZoneBlueprintFile serverPreview))
            {
                return serverPreview;
            }

            throw new FileNotFoundException($"Homestead server blueprint preview is not cached: {name}");
        }

        string planGhostPath = GetPlanGhostBlueprintPath(name);
        if (File.Exists(planGhostPath))
        {
            return ZoneBlueprintFileFormat.ReadFile(planGhostPath);
        }

        return LoadBlueprint(name);
    }

    private static string SaveBlueprint(string name, ZoneBlueprintFile blueprint, string receipt = "")
    {
        string path = GetBlueprintPath(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ZoneBlueprintFileFormat.WriteFile(path, blueprint, overwrite: receipt.Length == 0, receipt: receipt);
        bool iconReady = false;
        try
        {
            iconReady = ZoneBlueprintVisuals.RenderAndCacheIcon(name, blueprint) != null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning($"Failed to render Homestead blueprint icon '{name}' immediately: {ex.Message}");
        }

        try
        {
            ZoneBlueprintSaveToolMenu.RefreshAfterBlueprintSaved(name, blueprint, iconReady);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                $"Saved Homestead blueprint '{name}', but its menu refresh failed: {ex.Message}");
        }

        return path;
    }

    private static ZoneBlueprintFile CloneForName(ZoneBlueprintFile blueprint, string name)
    {
        return new ZoneBlueprintFile
        {
            Version = blueprint.Version,
            Name = name,
            Creator = blueprint.Creator,
            World = blueprint.World,
            SavedAt = blueprint.SavedAt,
            Radius = blueprint.Radius,
            Entries = blueprint.Entries
                .Select(entry => new ZoneBlueprintEntry
                {
                    Prefab = entry.Prefab,
                    LocalPos = entry.LocalPos.ToArray(),
                    LocalRot = entry.LocalRot.ToArray(),
                    Scale = entry.Scale.ToArray(),
                    Text = entry.Text
                })
                .ToList(),
            SnapPoints = blueprint.SnapPoints
                .Select(snapPoint => new ZoneBlueprintSnapPoint
                {
                    LocalX = snapPoint.LocalX,
                    LocalY = snapPoint.LocalY,
                    LocalZ = snapPoint.LocalZ
                })
                .ToList(),
            TerrainContacts = blueprint.TerrainContacts
                .Select(contact => new ZoneBlueprintTerrainContact
                {
                    LocalX = contact.LocalX,
                    LocalY = contact.LocalY,
                    LocalZ = contact.LocalZ
                })
                .ToList()
        };
    }

    private static string ValidateBlueprintFile(ZoneBlueprintFile blueprint)
    {
        if (blueprint.Entries.Count == 0)
        {
            return HomesteadLocalization.Text("hs_blueprint_no_entries");
        }

        string transformError = ValidateBlueprintTransforms(blueprint);
        if (!string.IsNullOrWhiteSpace(transformError))
        {
            return transformError;
        }

        if (ZNetScene.instance == null)
        {
            return HomesteadLocalization.Text("hs_common_world_not_ready");
        }

        int validEntries = 0;
        foreach (ZoneBlueprintEntry entry in blueprint.Entries)
        {
            if (IsLoadableBlueprintEntry(entry, out bool missingPrefab))
            {
                validEntries++;
            }

            if (missingPrefab)
            {
                LogMissingPrefabOnce(blueprint.Name, entry.Prefab);
            }
        }

        return validEntries > 0 ? "" : HomesteadLocalization.Format("hs_blueprint_no_valid_entries", blueprint.Name);
    }

    private static string GetUniqueBlueprintName(string baseName)
    {
        string candidate = baseName;
        int index = 2;
        while (File.Exists(GetBlueprintPath(candidate)))
        {
            candidate = $"{baseName}_{index++}";
        }

        return candidate;
    }

    private static string GetUniquePlanGhostBlueprintName(string preferredName)
    {
        string baseName = SanitizePathSegment(string.IsNullOrWhiteSpace(preferredName) ? "plan_ghost" : preferredName.Trim());
        string candidate = baseName;
        int index = 2;
        while (File.Exists(GetPlanGhostBlueprintPath(candidate)))
        {
            candidate = $"{baseName}_{index++}";
        }

        return candidate;
    }

    private static void EnsureWorldReady()
    {
        if (ZNet.instance == null || ZNetScene.instance == null || ZDOMan.instance == null || ZoneSystem.instance == null)
        {
            throw new InvalidOperationException("World is not ready.");
        }
    }

    private static string GetBlueprintPath(string name)
    {
        return Path.Combine(GetWorldBlueprintDirectory(), SanitizePathSegment(name) + ZoneBlueprintFileFormat.BlueprintExtension);
    }

    private static string GetPlanGhostBlueprintPath(string name)
    {
        return Path.Combine(GetPlanGhostBlueprintDirectory(), SanitizePathSegment(name) + ZoneBlueprintFileFormat.BlueprintExtension);
    }

    internal static string GetBlueprintIconPath(string name)
    {
        return Path.Combine(GetWorldBlueprintDirectory(), SanitizePathSegment(name) + ZoneBlueprintFileFormat.IconExtension);
    }

    private static string GetWorldBlueprintDirectory()
    {
        return HomesteadPlugin.BlueprintStorageFullPath;
    }

    private static string GetPlanGhostBlueprintDirectory()
    {
        return HomesteadPlugin.PlanGhostStorageFullPath;
    }

    private static void CleanupPlanGhostFilesIfDue()
    {
        if (ZNet.instance == null || !ZNet.instance.IsServer() || ZDOMan.instance == null)
        {
            return;
        }

        float now = Time.realtimeSinceStartup;
        if (_nextPlanGhostCleanupAt <= 0f)
        {
            _nextPlanGhostCleanupAt = now + PlanGhostCleanupStartupDelaySeconds;
            return;
        }

        if (now < _nextPlanGhostCleanupAt)
        {
            return;
        }

        _nextPlanGhostCleanupAt = now + PlanGhostCleanupIntervalSeconds;
        try
        {
            CleanupPlanGhostFiles();
        }
        catch (Exception ex)
        {
            _nextPlanGhostCleanupAt = Time.realtimeSinceStartup + PlanGhostCleanupRegistryRetrySeconds;
            _logger.LogWarning($"Homestead plan ghost cleanup failed: {ex.Message}");
        }
    }

    private static void CleanupPlanGhostFiles()
    {
        if (!ZoneBlueprintChestZdoRegistry.IsReady)
        {
            _nextPlanGhostCleanupAt = Time.realtimeSinceStartup + PlanGhostCleanupRegistryRetrySeconds;
            return;
        }

        string directory = GetPlanGhostBlueprintDirectory();
        if (!Directory.Exists(directory))
        {
            return;
        }

        HashSet<string> liveNames = new(StringComparer.OrdinalIgnoreCase);
        foreach (ZDO zdo in ZoneBlueprintChestZdoRegistry.EnumerateChestZdos())
        {
            if (zdo.GetPrefab() != ZoneBlueprintPlanChestPrefab.PrefabHash)
            {
                continue;
            }

            string name = zdo.GetString(ZoneBlueprintPlanAnchor.BlueprintNameKey, "");
            if (!string.IsNullOrWhiteSpace(name))
            {
                liveNames.Add(SanitizePathSegment(name));
            }
        }

        int deleted = 0;
        foreach (string path in Directory.GetFiles(directory, "*" + ZoneBlueprintFileFormat.BlueprintExtension, SearchOption.TopDirectoryOnly))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrWhiteSpace(name) || liveNames.Contains(name))
            {
                continue;
            }

            try
            {
                File.Delete(path);
                deleted++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to delete orphan Homestead plan ghost blueprint '{path}': {ex.Message}");
            }
        }

        if (deleted > 0)
        {
            _logger.LogInfo($"Homestead plan ghost cleanup deleted {deleted} orphan blueprint file(s).");
        }
    }

    private static string GetWorldName()
    {
        return ZNet.instance?.GetWorldName() ?? "unknown";
    }

    private static string SanitizePathSegment(string value)
    {
        char[] invalidChars = Path.GetInvalidFileNameChars();
        string sanitized = new string(value.Select(character => invalidChars.Contains(character) ? '_' : character).ToArray()).Trim();
        if (sanitized.Length == 0)
        {
            throw new InvalidOperationException("Blueprint name resolves to an empty path segment.");
        }

        return sanitized;
    }

    private static Vector3 ReadScale(ZDO zdo, GameObject prefab)
    {
        return zdo.GetVec3(ZDOVars.s_scaleHash, prefab.transform.localScale);
    }

    private static string ReadBlueprintText(ZDO zdo, GameObject prefab)
    {
        if (prefab.GetComponent<TextReceiver>() == null)
        {
            return "";
        }

        ZNetView? instance = ZNetScene.instance != null ? ZNetScene.instance.FindInstance(zdo) : null;
        TextReceiver? receiver = instance != null ? instance.GetComponent<TextReceiver>() : null;
        string text = receiver != null ? receiver.GetText() : zdo.GetString(ZDOVars.s_text, "");
        return (text ?? "").Replace(";", "").Replace("\0", "");
    }

    private static float[] ToArray(Vector3 value)
    {
        return [Round(value.x), Round(value.y), Round(value.z)];
    }

    private static float[] ToArray(Quaternion value)
    {
        return [Round(value.x), Round(value.y), Round(value.z), Round(value.w)];
    }

    private static Vector3 FromVector(float[] value)
    {
        return new Vector3(value[0], value[1], value[2]);
    }

    private static Quaternion FromQuaternion(float[] value)
    {
        return new Quaternion(value[0], value[1], value[2], value[3]);
    }

    private static float Round(float value)
    {
        return Mathf.Round(value * 1000f) / 1000f;
    }

    internal sealed class BlueprintLoadPlan
    {
        public BlueprintLoadPlan(List<BlueprintLoadEntry> entries, List<Vector3> positions, List<Vector3> supportContacts)
        {
            Entries = entries;
            Positions = positions;
            SupportContacts = supportContacts;
        }

        public List<BlueprintLoadEntry> Entries { get; }
        public List<Vector3> Positions { get; }
        public List<Vector3> SupportContacts { get; }
    }

    internal sealed class BlueprintLoadEntry
    {
        // Original file ordinal, independent of missing/unloadable prefabs on this peer.
        internal int SourceIndex { get; set; }
        public BlueprintLoadEntry(ZoneBlueprintEntry entry, GameObject prefab, Vector3 position, Quaternion rotation, Vector3 scale)
        {
            Entry = entry;
            Prefab = prefab;
            Position = position;
            Rotation = rotation;
            Scale = scale;
        }

        public ZoneBlueprintEntry Entry { get; }
        public GameObject Prefab { get; }
        public Vector3 Position { get; }
        public Quaternion Rotation { get; }
        public Vector3 Scale { get; }
    }
}
