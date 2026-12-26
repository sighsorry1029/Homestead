using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

// Runs in a disposable original-game client/server world, never the user's save.
public sealed partial class Probe
{
    private object hammerResult;
    private static bool hammerTerrainIgnoredWard;
    private static int hammerTerrainCalls;

    private object HammerInvoke(object target, string name, params object[] args)
    {
        Type type = target as Type ?? target.GetType();
        bool isStatic = target is Type;
        MethodInfo method = type.GetMethods(Any).Single(m => m.Name == name && m.IsStatic == isStatic &&
            m.GetParameters().Length >= args.Length &&
            m.GetParameters().Skip(args.Length).All(p => p.IsOptional) &&
            m.GetParameters().Take(args.Length).Select((p, i) => args[i] == null ||
                (p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType).IsInstanceOfType(args[i])).All(ok => ok));
        object[] supplied = args.Concat(method.GetParameters().Skip(args.Length).Select(p => p.DefaultValue)).ToArray();
        object result = method.Invoke(isStatic ? null : target, supplied);
        Array.Copy(supplied, args, args.Length);
        return result;
    }

    private Type HammerType(string name) => mod.GetType("Homestead." + name, true);
    private object HammerPolicy(Player player) => HammerInvoke(HammerType("BlueprintBuildCostPolicy"), "Capture", player);
    private void HammerRecordResult<T>(T result) => hammerResult = result;
    private static void HammerDrain(IEnumerator routine)
    {
        int remaining = 100000;
        while (routine.MoveNext())
        {
            if (--remaining <= 0) throw new Exception("Hammer fixture coroutine did not terminate.");
            if (routine.Current is IEnumerator nested) HammerDrain(nested);
        }
    }
    private static void HammerSetKey(GlobalKeys key, bool value)
    {
        if (value) ZoneSystem.instance.SetGlobalKey(key);
        else ZoneSystem.instance.RemoveGlobalKey(key);
        if (ZoneSystem.instance.GetGlobalKey(key) != value) throw new Exception("World modifier did not synchronize: " + key);
    }
    private object HammerPayableRequirements(IList entries, object policy)
    {
        Type listType = typeof(List<>).MakeGenericType(HammerType("ZoneBlueprintRequirement"));
        Delegate callback = Delegate.CreateDelegate(typeof(Action<>).MakeGenericType(listType), this,
            GetType().GetMethod(nameof(HammerRecordResult), Any).MakeGenericMethod(listType));
        hammerResult = null;
        HammerDrain((IEnumerator)HammerInvoke(HammerType("ZoneBlueprintCommands"), "CollectRequirementsAsync", entries, policy, callback));
        return hammerResult;
    }
    private int HammerReadyCount(Component anchor)
    {
        object[] args = { "" };
        return ((IEnumerable)HammerInvoke(anchor, "GetReadyEntryIndices", args)).Cast<object>().Count();
    }
    private static GameObject HammerPlanVisualRoot(Component anchor)
    {
        object ghost = anchor.GetType().GetField("_previewGhost", Any).GetValue(anchor);
        return (GameObject)ghost.GetType().GetProperty("Root", Any).GetValue(ghost);
    }
    private bool HammerPreviewHasPendingMaterial(Component anchor)
    {
        HammerInvoke(anchor, "UpdatePreview");
        GameObject root = HammerPlanVisualRoot(anchor);
        Check(root && root.transform.childCount == 1 && root.GetComponentsInChildren<Renderer>(true).Length > 0,
            "blueprint preview contains the original floor mesh");
        return root.GetComponentsInChildren<Renderer>(true).Any(renderer => renderer.enabled &&
            renderer.sharedMaterials.Any(material => material != null && material.renderQueue == (int)UnityEngine.Rendering.RenderQueue.Transparent));
    }
    private void CheckHammerStationPreview(Component anchor, string context)
    {
        HammerInvoke(anchor, "UpdatePreview");
        object ghost = anchor.GetType().GetField("_stationGhost", Any).GetValue(anchor);
        GameObject root = (GameObject)ghost.GetType().GetProperty("Root", Any).GetValue(ghost);
        Check(root && root.transform.childCount > 0 && root.GetComponentsInChildren<Renderer>(true).Length > 0,
            context + " retains the required station mesh visual");
        Check(root.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials)
                .All(m => m && m.color.Equals(Color.white)),
            context + " displays the station at full white independently of pending-piece alpha");
        Check(root.GetComponentsInChildren<CraftingStation>(true).Length == 0 &&
            root.transform.Cast<Transform>().All(child =>
                Vector2.Distance(new Vector2(child.position.x, child.position.z),
                    new Vector2(anchor.transform.position.x, anchor.transform.position.z)) > 1f),
            context + " keeps station previews around the chest without creating functional workstations");
    }
    private static IEnumerator HammerRejectTerrain(Action<bool, bool, Func<int>> completed)
    {
        completed(false, false, null);
        yield break;
    }
    private static bool HammerTerrainBoundary(bool ignoreWardAccess, Action<bool, bool, Func<int>> onComplete, ref IEnumerator __result)
    {
        hammerTerrainCalls++;
        hammerTerrainIgnoredWard = ignoreWardAccess;
        __result = HammerRejectTerrain(onComplete);
        return false;
    }

    private object HammerBlueprint(string name)
    {
        object blueprint = Call("ZoneBlueprintFileFormat", "Deserialize",
            "#Name:" + name + "\n#Pieces\nwood_floor;Building;0;0;0;0;0;0;1;\"\";1;1;1\n", name);
        string path = (string)Call("ZoneBlueprintCommands", "GetBlueprintPath", name);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
        HammerInvoke(HammerType("ZoneBlueprintFileFormat"), "WriteFile", path, blueprint);
        return blueprint;
    }
    private Component HammerChest(string name, Vector3 position, ICollection<GameObject> fixtures)
    {
        GameObject chest = Instantiate(ZNetScene.instance.GetPrefab("piece_chest_wood_blueprint"), position, Quaternion.identity);
        fixtures.Add(chest);
        Component anchor = chest.GetComponent(HammerType("ZoneBlueprintPlanAnchor"));
        // Manual ticking keeps the focused fixture deterministic.
        ((MonoBehaviour)anchor).CancelInvoke();
        HammerInvoke(anchor, "SetPlan", name, position + Vector3.right * 4f, Quaternion.identity);
        return anchor;
    }
    private ItemDrop.ItemData HammerWood(int amount)
    {
        GameObject prefab = ObjectDB.instance.GetItemPrefab("Wood");
        ItemDrop.ItemData item = prefab.GetComponent<ItemDrop>().m_itemData.Clone();
        item.m_dropPrefab = prefab;
        item.m_stack = amount;
        return item;
    }
    private static int HammerNewWood(IEnumerable<ItemDrop> before) =>
        FindObjectsByType<ItemDrop>(FindObjectsSortMode.None).Where(item => !before.Contains(item) && item &&
            item.m_itemData.m_shared.m_name == "$item_wood").Sum(item => item.m_itemData.m_stack);

    private IEnumerator CheckHammerMode()
    {
        var fixtures = new List<GameObject>();
        ItemDrop[] originalDrops = FindObjectsByType<ItemDrop>(FindObjectsSortMode.None);
        Piece[] originalPieces = FindObjectsByType<Piece>(FindObjectsSortMode.None);
        var keys = new Dictionary<GlobalKeys, bool>();
        foreach (GlobalKeys key in new[] { GlobalKeys.NoBuildCost, GlobalKeys.NoCraftCost, GlobalKeys.NoWorkbench })
            keys.Add(key, ZoneSystem.instance.GetGlobalKey(key));
        Player player = Player.m_localPlayer;
        FieldInfo debug = AccessTools.Field(typeof(Player), "m_noPlacementCost");
        bool oldDebug = player && (bool)debug.GetValue(player);
        FieldInfo pickup = AccessTools.Field(typeof(Player), "m_enableAutoPickup");
        bool oldPickup = (bool)pickup.GetValue(null);
        var settings = new Dictionary<ConfigEntryBase, object>();
        HashSet<string> known = player ? (HashSet<string>)AccessTools.Field(typeof(Player), "m_knownMaterial").GetValue(player) : null;
        Dictionary<string, int> stations = player ? (Dictionary<string, int>)AccessTools.Field(typeof(Player), "m_knownStations").GetValue(player) : null;
        string[] oldKnown = known?.ToArray();
        KeyValuePair<string, int>[] oldStations = stations?.ToArray();
        ItemDrop.ItemData[] oldInventory = player ? player.GetInventory().GetAllItems().ToArray() : null;
        var hooks = new Harmony("sighsorry.Homestead.HammerModeProbe");
        var config = BepInEx.Bootstrap.Chainloader.PluginInfos["sighsorry.Homestead"].Instance.Config;
        bool saveSettings = config.SaveOnConfigSet;
        void SetSetting(string field, string value)
        {
            ConfigEntryBase setting = (ConfigEntryBase)HammerType("BlueprintConfig").GetField(field, Any).GetValue(null);
            if (!settings.ContainsKey(setting)) settings.Add(setting, setting.BoxedValue);
            setting.SetSerializedValue(value);
        }
        try
        {
            // Keep this fixture's rapid On/Off changes from racing the disk reload watcher.
            config.SaveOnConfigSet = false;
            if (player) PreparePlacementPlayer();
            pickup.SetValue(null, false);
            if (player) debug.SetValue(player, false);
            foreach (GlobalKeys key in keys.Keys) HammerSetKey(key, false);
            SetSetting("_terrainSupport", "Off");
            SetSetting("_planPreviewMeshMerge", "Off");
            Piece floor = ZNetScene.instance.GetPrefab("wood_floor").GetComponent<Piece>();
            Check(floor && floor.m_resources.Sum(r => r.m_amount) > 1, "Hammer fixture uses original registered floor recipe");
            object normal = HammerPolicy(player);
            Check(!(bool)HammerInvoke(normal, "IsFree", floor), "normal world charges construction materials");
            HammerSetKey(GlobalKeys.NoBuildCost, true);
            object free = HammerPolicy(player);
            Check((bool)HammerInvoke(free, "IsFree", floor) && !(bool)free.GetType().GetField("DebugNoCost", Any).GetValue(free),
                "world Hammer mode waives construction cost without debug privileges");
            Check(!(bool)HammerInvoke(normal, "MatchesCurrent", player), "changing world cost invalidates a captured transaction");

            // Inactive test prefab preserves original component access restrictions.
            GameObject feastObject = new GameObject("HammerPolicyFeastFixture");
            feastObject.SetActive(false);
            fixtures.Add(feastObject);
            Piece feast = feastObject.AddComponent<Piece>();
            feastObject.AddComponent<Feast>();
            feast.m_resources = floor.m_resources;
            Check(feast.FreeBuildKey() == GlobalKeys.NoCraftCost && !(bool)HammerInvoke(free, "IsFree", feast),
                "Hammer mode does not waive a NoCraftCost piece");
            Type entryType = HammerType("ZoneBlueprintCommands+BlueprintLoadEntry");
            IList entries = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(entryType));
            foreach (GameObject prefab in new[] { floor.gameObject, feastObject })
            {
                object entry = Activator.CreateInstance(HammerType("ZoneBlueprintEntry"));
                entry.GetType().GetProperty("Prefab").SetValue(entry, prefab.name);
                entries.Add(Activator.CreateInstance(entryType, new object[] { entry, prefab, Vector3.zero, Quaternion.identity, Vector3.one }));
            }
            object mixed = Activator.CreateInstance(HammerType("ZoneBlueprintCommands+BlueprintLoadPlan"),
                new object[] { entries, new List<Vector3>(), new List<Vector3>() });
            int Total(object requirements) => ((IEnumerable)requirements).Cast<object>().Sum(r => (int)r.GetType().GetProperty("Amount").GetValue(r));
            int raw = Total(HammerInvoke(HammerType("ZoneBlueprintCommands"), "CollectRequirements", mixed));
            int payable = Total(HammerPayableRequirements(entries, free));
            Check(raw == payable * 2 && payable > 0, "mixed plan retains craft costs and immutable full recipe quantities");
            HammerSetKey(GlobalKeys.NoCraftCost, true);
            Check(Total(HammerPayableRequirements(entries, HammerPolicy(player))) == 0,
                "both native world keys waive their corresponding pieces");
            HammerSetKey(GlobalKeys.NoCraftCost, false);

            CheckHammerDismantle(floor, feast, fixtures);
            CheckHammerStorePayment();

            Vector3 center = player ? player.transform.position + Vector3.up * 30f : new Vector3(0, 5000, 0);
            string name = "hammer_probe_" + Guid.NewGuid().ToString("N");
            object blueprint = HammerBlueprint(name);
            HammerSetKey(GlobalKeys.NoBuildCost, false);
            Component anchor = HammerChest(name, center, fixtures);
            ZDO chestZdo = anchor.GetComponent<ZNetView>().GetZDO();
            int woodCost = floor.m_resources.Where(r => r.m_resItem && r.m_resItem.m_itemData.m_shared.m_name == "$item_wood").Sum(r => r.m_amount);
            Check(woodCost > 1 && woodCost == floor.m_resources.Sum(r => r.m_amount), "floor fixture has a single multi-wood recipe");
            Inventory source = new Inventory("HammerSource", null, 4, 2);
            ItemDrop.ItemData wood = HammerWood(woodCost + 3);
            Check(source.AddItem(wood), "source inventory prepared for ordinary deposits");
            Check((int)HammerInvoke(anchor, "AcceptMaterialFromInventory", source, wood, 1) == 1,
                "normal construction accepts an actual partial deposit");
            string depositedPayload = chestZdo.GetString("hs_plan_refund_payload", "");
            Check(depositedPayload.Length > 0 && source.CountItems("$item_wood") == woodCost + 2, "partial deposit is recorded once");
            Check((int)HammerInvoke(anchor, "GetRequiredTotal") == woodCost && (int)HammerInvoke(anchor, "GetDepositedTotal") == 1 &&
                Total(HammerInvoke(anchor, "GetMissingRequirementList")) == woodCost - 1 && HammerReadyCount(anchor) == 0,
                "normal chest progress and preview follow the real recipe and deposited amount");
            if (player)
            {
                Check(HammerPreviewHasPendingMaterial(anchor), "incomplete normal blueprint keeps its pending mesh material");
                var box = anchor.GetComponent<Container>();
                var held = (GameObject)HammerInvoke(HammerType("ZoneBlueprintPlanChestPrefab"), "CreatePreview");
                fixtures.Add(held);
                var heldMeshes = held.GetComponentsInChildren<MeshFilter>(true);
                var lid = box.transform.Find("Bench/Board");
                Check(heldMeshes.Length == 2 && heldMeshes.Count(m => m.sharedMesh == lid.GetComponent<MeshFilter>().sharedMesh) == 1 &&
                      !held.GetComponentInChildren<Collider>(true) && !held.GetComponentInChildren<ZNetView>(true),
                    "held chest shows the body and one closed lid without placing a collider or network object");
                Check(anchor.GetComponent<Piece>().m_icon && box.m_closed.activeSelf && !box.m_open.activeSelf &&
                      lid.GetComponent<Renderer>().sharedMaterial.shader.name == "Homestead/DraftingChest",
                    "registered chest has the bundled icon, shader and closed state");
                GameObject transparentRoot = HammerPlanVisualRoot(anchor);
                Renderer floorRenderer = transparentRoot.GetComponentsInChildren<Renderer>(true).First(r => r.enabled);
                Material[] originalGhosts = floorRenderer.sharedMaterials;
                SetSetting("_previewGhostAlpha", "0.3");
                SetSetting("_planPreviewMeshMerge", "On");
                HammerInvoke(anchor, "UpdatePreview");
                Material dithered = transparentRoot.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled)
                    .SelectMany(r => r.sharedMaterials).FirstOrDefault(m => m && m.shader.name == "Homestead/PlanPreviewDither");
                Check(HammerPlanVisualRoot(anchor) == transparentRoot && dithered && dithered.color == new Color(1f, 1f, 1f, 0.3f),
                    "enabling merge shows the unfunded floor with the selected dotted opacity");
                SetSetting("_previewGhostAlpha", "0.6");
                HammerInvoke(anchor, "UpdatePreview");
                Check(dithered.color == new Color(1f, 1f, 1f, 0.6f),
                    "live alpha updates the existing dotted material");
                SetSetting("_planPreviewMeshMerge", "Off");
                Check(HammerPreviewHasPendingMaterial(anchor) && HammerPlanVisualRoot(anchor) == transparentRoot &&
                      floorRenderer.sharedMaterials.SequenceEqual(originalGhosts) &&
                      originalGhosts.All(m => m.color == new Color(1f, 1f, 1f, 0.6f)) &&
                      chestZdo.GetString("hs_plan_refund_payload", "") == depositedPayload,
                    "disabling merge restores the original transparent slots with the new alpha and preserves the deposit");
                CheckHammerStationPreview(anchor, "normal plan");
            }
            HammerSetKey(GlobalKeys.NoBuildCost, true);
            Check((int)HammerInvoke(anchor, "GetRequiredTotal") == woodCost && (int)HammerInvoke(anchor, "GetDepositedTotal") == 1 &&
                Total(HammerInvoke(anchor, "GetMissingRequirementList")) == woodCost - 1 && HammerReadyCount(anchor) == 0,
                "Hammer mode does not zero the requirement UI or make incomplete previews ready");
            Check(chestZdo.GetString("hs_plan_refund_payload", "") == depositedPayload, "world mode change leaves the partial deposit untouched");
            if (player)
            {
                Check(HammerPreviewHasPendingMaterial(anchor), "incomplete Hammer blueprint retains the same pending mesh material");
                CheckHammerStationPreview(anchor, "Hammer plan");
                debug.SetValue(player, true);
                Check((int)HammerInvoke(anchor, "GetRequiredTotal") == woodCost && HammerReadyCount(anchor) == 0 &&
                    HammerPreviewHasPendingMaterial(anchor), "personal debug no-cost also preserves the old material-progress visual");
                debug.SetValue(player, false);
            }
            GameObject pendingRoot = player ? HammerPlanVisualRoot(anchor) : null;
            Check((int)HammerInvoke(anchor, "AcceptMaterialFromInventory", source, wood, woodCost - 1) == woodCost - 1 &&
                source.CountItems("$item_wood") == 3, "Hammer mode still accepts individual materials normally");
            Check(Total(HammerInvoke(anchor, "GetMissingRequirementList")) == 0 && HammerReadyCount(anchor) == 1,
                "deposits advance the Hammer preview to its original material-ready state");
            if (player)
            {
                Check(!HammerPreviewHasPendingMaterial(anchor), "fully funded Hammer preview uses the normal mesh material");
                // MaterialMan applies queued property changes at the end of the frame.
                yield return null;
                var board = anchor.transform.Find("Bench/Board").GetComponent<Renderer>();
                var ink = new MaterialPropertyBlock();
                board.GetPropertyBlock(ink);
                Check(ink.GetFloat("_Ready") > 0f && board.sharedMaterial.GetFloat("_Ready") == 0f,
                    "funding lights the placed plan without changing the shared preview material");
                Check(pendingRoot && HammerPlanVisualRoot(anchor) == pendingRoot, "funding the last piece preserves the existing preview root");
            }

            // Original successful settlement consumes deposits, even in a free world.
            ItemDrop[] beforeConsumed = FindObjectsByType<ItemDrop>(FindObjectsSortMode.None);
            chestZdo.Set("hs_plan_confirmed", true);
            HammerInvoke(anchor, "CompleteCommittedConfirmation");
            yield return null;
            Check(!anchor && HammerNewWood(beforeConsumed) == 0, "confirmed plan consumes its deposits and chest without a free-build refund");

            if (player)
            {
                HammerSetKey(GlobalKeys.NoBuildCost, false);
                Component rejected = HammerChest(name, center + Vector3.back * 10f, fixtures);
                Inventory rejectedSource = new Inventory("HammerRejectedDeposit", null, 2, 1);
                ItemDrop.ItemData rejectedWood = HammerWood(1);
                rejectedSource.AddItem(rejectedWood);
                Check((int)HammerInvoke(rejected, "AcceptMaterialFromInventory", rejectedSource, rejectedWood, 1) == 1,
                    "failed-confirmation fixture holds an actual deposit");
                string rejectedPayload = rejected.GetComponent<ZNetView>().GetZDO().GetString("hs_plan_refund_payload", "");
                known.Clear();
                ItemDrop[] beforeRejected = FindObjectsByType<ItemDrop>(FindObjectsSortMode.None);
                Check((bool)HammerInvoke(rejected, "TryConfirm", player), "undiscovered normal-world plan starts its confirmation attempt");
                float rejectedDeadline = Time.realtimeSinceStartup + 15f;
                while (rejected && (bool)rejected.GetType().GetField("_confirmInProgress", Any).GetValue(rejected) &&
                    Time.realtimeSinceStartup < rejectedDeadline) yield return null;
                Check(rejected && !(bool)rejected.GetType().GetField("_confirmInProgress", Any).GetValue(rejected) &&
                    (int)HammerInvoke(rejected, "GetDepositedTotal") == 1 &&
                    rejected.GetComponent<ZNetView>().GetZDO().GetString("hs_plan_refund_payload", "") == rejectedPayload &&
                    HammerNewWood(beforeRejected) == 0, "rejected normal-world confirmation leaves its chest and deposit available without consumption");

                // The rejected plan keeps its credit. Repeating confirmation must
                // collect only the outstanding amount, including on the first pull.
                Check(player.GetInventory().AddItem(HammerWood(woodCost + 2)), "carry more wood than the outstanding cost");
                int balanceAfterPull = player.GetInventory().CountItems("$item_wood") - (woodCost - 1);
                bool Confirming() => rejected && (bool)rejected.GetType().GetField("_confirmInProgress", Any).GetValue(rejected);
                for (int attempt = 0; attempt < 2; ++attempt)
                {
                    HammerInvoke(rejected, "TryConfirm", player);
                    rejectedDeadline = Time.realtimeSinceStartup + 15f;
                    while (Confirming() && Time.realtimeSinceStartup < rejectedDeadline) yield return null;
                    Check(rejected && !Confirming() && (int)HammerInvoke(rejected, "GetDepositedTotal") == woodCost &&
                        player.GetInventory().CountItems("$item_wood") == balanceAfterPull,
                        "manual confirmation only pulls outstanding wood (attempt " + (attempt + 1) + ")");
                }
                player.GetInventory().RemoveItem("$item_wood", balanceAfterPull);
                rejected.GetComponent<ZNetView>().GetZDO().Set("hs_plan_confirmed", true);
                HammerInvoke(rejected, "CompleteCommittedConfirmation");

                CheckHammerPlayerValidation(player, floor, blueprint, center, known, stations, SetSetting, hooks);
                HammerSetKey(GlobalKeys.NoWorkbench, false);
                known.Clear(); stations.Clear();
                for (int deposit = 0; deposit <= 1; deposit++)
                {
                    // Real reservation -> finalizer -> original settlement, with
                    // both empty and partially funded construction chests.
                    Component finish = HammerChest(name, center + Vector3.right * (10f + deposit * 10f), fixtures);
                    if (deposit > 0)
                    {
                        ItemDrop.ItemData one = HammerWood(deposit);
                        Inventory depositSource = new Inventory("HammerFinalDeposit", null, 2, 1);
                        depositSource.AddItem(one);
                        Check((int)HammerInvoke(finish, "AcceptMaterialFromInventory", depositSource, one, deposit) == deposit,
                            "end-to-end Hammer plan accepts its optional manual deposit");
                    }
                    Check((int)HammerInvoke(finish, "GetDepositedTotal") == deposit && HammerReadyCount(finish) == 0,
                        "unfinished preview remains material-incomplete before free confirmation (deposit " + deposit + ")");
                    CheckHammerStationPreview(finish, "Hammer confirmation fixture with undiscovered recipe/station (deposit " + deposit + ")");
                    ItemDrop[] beforeBuildDrops = FindObjectsByType<ItemDrop>(FindObjectsSortMode.None);
                    int inventoryBeforeBuild = player.GetInventory().CountItems("$item_wood");
                    long creator = player.GetPlayerID() + 50 + deposit;
                    finish.GetComponent<ZNetView>().GetZDO().Set(ZDOVars.s_creator, creator);
                    Check((bool)HammerInvoke(finish, "TryConfirm", player), "Hammer plan starts normal server-reserved confirmation (deposit " + deposit + ")");
                    float deadline = Time.realtimeSinceStartup + 15f;
                    while (finish && Time.realtimeSinceStartup < deadline) yield return null;
                    Check(!finish, "Hammer plan finishes without known recipe, known/nearby workbench, or full materials (deposit " + deposit + ")");
                    Check(HammerNewWood(beforeBuildDrops) == 0 && player.GetInventory().CountItems("$item_wood") == inventoryBeforeBuild,
                        "free confirmation consumes optional deposits without refunds (deposit " + deposit + ")");
                    Piece[] built = FindObjectsByType<Piece>(FindObjectsSortMode.None).Where(p => p && p.GetComponent<ZNetView>() &&
                        p.GetComponent<ZNetView>().IsValid() && p.GetComponent<ZNetView>().GetZDO().GetLong(ZDOVars.s_creator, 0) == creator).ToArray();
                    Check(built.Length == 1, "free confirmation creates exactly one piece with its original creator (deposit " + deposit + ")");
                }
                CheckConfirmationPermissions(player);
                HammerSetKey(GlobalKeys.NoBuildCost, false);
                HammerSetKey(GlobalKeys.NoWorkbench, true);
                known.Add("$item_wood");
                stations[floor.m_craftingStation.m_name] = 1;
                IEnumerator construction = CheckConstruction(player, fixtures, SetSetting);
                while (construction.MoveNext()) yield return construction.Current;
                // Initial world/hammer refresh can change the selection during the multi-frame preview check.
                IEnumerator heldPreview = CheckHeldBlueprintPreview();
                while (heldPreview.MoveNext()) yield return heldPreview.Current;
            }
        }
        finally
        {
            hooks.UnpatchSelf();
            Call("ZoneBlueprintConfirmation", "Reset");
            foreach (var setting in settings) setting.Key.BoxedValue = setting.Value;
            config.SaveOnConfigSet = saveSettings;
            if (player)
            {
                debug.SetValue(player, oldDebug);
                known.Clear(); foreach (string value in oldKnown) known.Add(value);
                stations.Clear(); foreach (var value in oldStations) stations.Add(value.Key, value.Value);
                player.GetInventory().GetAllItems().Clear(); player.GetInventory().GetAllItems().AddRange(oldInventory);
            }
            pickup.SetValue(null, oldPickup);
            foreach (var key in keys) HammerSetKey(key.Key, key.Value);
            foreach (GameObject fixture in fixtures)
                if (fixture)
                {
                    ZNetView view = fixture.GetComponent<ZNetView>();
                    if (view && view.IsValid()) { view.GetZDO().Set("hs_plan_confirmed", true); ZNetScene.instance.Destroy(fixture); }
                    else Destroy(fixture);
                }
            foreach (Piece piece in FindObjectsByType<Piece>(FindObjectsSortMode.None))
                if (!originalPieces.Contains(piece) && piece && piece.GetComponent<ZNetView>() && piece.GetComponent<ZNetView>().IsValid())
                    ZNetScene.instance.Destroy(piece.gameObject);
            foreach (ItemDrop drop in FindObjectsByType<ItemDrop>(FindObjectsSortMode.None))
                if (!originalDrops.Contains(drop) && drop && drop.GetComponent<ZNetView>() && drop.GetComponent<ZNetView>().IsValid())
                    ZNetScene.instance.Destroy(drop.gameObject);
        }
    }

    private void CheckHammerDismantle(Piece floor, Piece feast, ICollection<GameObject> fixtures)
    {
        Type refundType = HammerType("ZoneAreaDismantleTool+MaterialRefund");
        int Refund(GameObject prefab, ZDO zdo)
        {
            IDictionary refunds = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(typeof(string), refundType));
            HammerInvoke(HammerType("ZoneAreaDismantleTool"), "CollectRefundMaterials", prefab, zdo, refunds);
            return refunds.Values.Cast<object>().Sum(r => (int)refundType.GetProperty("Amount", Any).GetValue(r));
        }
        foreach (bool loaded in new[] { false, true })
        {
            GameObject instance = loaded ? Instantiate(floor.gameObject, new Vector3(0, 5000, 0), Quaternion.identity) : null;
            if (instance) fixtures.Add(instance);
            ZDO zdo = instance ? instance.GetComponent<ZNetView>().GetZDO() :
                ZDOMan.instance.CreateNewZDO(new Vector3(0, 5000, 0), floor.name.GetStableHashCode());
            try
            {
                HammerSetKey(GlobalKeys.NoBuildCost, false);
                int normal = Refund(floor.gameObject, zdo);
                Check(normal > 0, "ordinary dismantle refunds original materials (" + loaded + ")");
                HammerSetKey(GlobalKeys.NoBuildCost, true);
                Check(Refund(floor.gameObject, zdo) == 0, "Hammer dismantle suppresses material refunds (" + loaded + ")");
                Check(Refund(feast.gameObject, zdo) == normal, "NoBuildCost does not suppress NoCraftCost refunds (" + loaded + ")");
                HammerSetKey(GlobalKeys.NoCraftCost, true);
                Check(Refund(feast.gameObject, zdo) == 0, "NoCraftCost suppresses corresponding refunds (" + loaded + ")");
                HammerSetKey(GlobalKeys.NoCraftCost, false);
                HammerSetKey(GlobalKeys.NoBuildCost, false);
                Check(Refund(floor.gameObject, zdo) == normal, "turning off Hammer restores native current-mode refunds (" + loaded + ")");
                zdo.Set("PT_BuildPaidFactor", 0.5f);
                Check(Refund(floor.gameObject, zdo) == floor.m_resources.Where(r => r.m_recover && r.m_resItem).Sum(r =>
                    (int)Call("PathOfValheimanCompat", "GetRefundAmount", zdo, r)), "ordinary dismantle preserves saved PoV payment (" + loaded + ")");
                zdo.Set("PT_BuildSaved", true);
                Check(Refund(floor.gameObject, zdo) == 0, "ordinary dismantle preserves saved PoV free-build marker (" + loaded + ")");
            }
            finally { if (!instance) ZDOMan.instance.DestroyZDO(zdo); }
        }
        HammerSetKey(GlobalKeys.NoBuildCost, true);
    }

    private void CheckHammerStorePayment()
    {
        Type priceType = HammerType("ZoneBlueprintStorePriceItem");
        object price = Activator.CreateInstance(priceType);
        priceType.GetProperty("ItemName").SetValue(price, "$item_wood");
        priceType.GetProperty("PrefabName").SetValue(price, "Wood");
        priceType.GetProperty("Amount").SetValue(price, 3);
        IList prices = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(priceType));
        prices.Add(price);
        var bag = new Inventory("checkout", null, 4, 2);
        try
        {
            HammerSetKey(GlobalKeys.NoCraftCost, true);
            bool Pay() => (bool)HammerInvoke(HammerType("ZoneBlueprintStoreTrade"), "Pay", bag, prices);
            CfcAdd(bag, "Wood", 2);
            Check(!Pay() && bag.CountItems("$item_wood") == 2, "Hammer/NoCraftCost cannot partially pay for a store blueprint");
            CfcAdd(bag, "Wood", 1);
            Check(Pay() && bag.NrOfItems() == 0, "store purchase still consumes its actual three-material price");
            Check(!Pay(), "store payment cannot be reused after purchase");
        }
        finally { HammerSetKey(GlobalKeys.NoCraftCost, false); }
    }

    private IEnumerator CheckConstruction(Player player, ICollection<GameObject> fixtures, Action<string, string> setting)
    {
        if (ZoneSystem.instance.GetLocationIcon("StartTemple", out var spawn))
        {
            player.SetGodMode(true);
            player.TeleportTo(new Vector3(spawn.x, 100f, spawn.z + 15f), Quaternion.identity, true);
            float landedBy = Time.realtimeSinceStartup + 30f;
            while ((player.IsTeleporting() || !player.IsOnGround()) && Time.realtimeSinceStartup < landedBy) yield return null;
        }
        string name = "probe_construction";
        Component Place(string planName, Vector3 at)
        {
            Vector3 chestPosition = at - Vector3.right * 4;
            chestPosition.y = ZoneSystem.instance.GetGroundHeight(chestPosition);
            object result = HammerInvoke(HammerType("ZoneBlueprintPlanChestPrefab"), "PlacePlanChest",
                planName, player, at, Quaternion.identity, chestPosition, Quaternion.identity);
            if (!(bool)result.GetType().GetProperty("Success").GetValue(result))
                throw new Exception("Local placement failed: " + result.GetType().GetProperty("Message").GetValue(result));
            var placed = FindObjectsByType<Container>(FindObjectsSortMode.None)
                .Where(c => Vector3.Distance(c.transform.position, chestPosition) < 0.05f)
                .Select(c => c.GetComponent(HammerType("ZoneBlueprintPlanAnchor"))).Single(c => c);
            fixtures.Add(placed.gameObject);
            ((MonoBehaviour)placed).CancelInvoke();
            return placed;
        }
        bool Shows(Component c, string key) => ((string)HammerInvoke(c, "GetPlanHoverText"))
            .Contains((string)HammerInvoke(HammerType("HomesteadLocalization"), "Text", key));
        Bounds Footprint(string prefab)
        {
            object[] args = { ZNetScene.instance.GetPrefab(prefab), Vector3.zero, Quaternion.identity, Vector3.one, null };
            Check((bool)HammerInvoke(HammerType("HomesteadTerrainSupport"), "TryGetWearNTearBounds", args), prefab + " has a collider");
            return (Bounds)args[4];
        }
        var pole = Footprint("wood_pole");
        var deck = Footprint("wood_floor");
        string poleY = (-pole.min.y).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        string floorY = (pole.size.y - deck.min.y).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        System.IO.File.AppendAllText(report, $"Post {pole} y={poleY}, deck {deck} y={floorY}\n");
        object blueprint = Call("ZoneBlueprintFileFormat", "Deserialize", "#Name:" + name +
            "\n#Pieces\nwood_floor;Building;0;18;0;0;0;0;1;\"\";1;1;1\n" +
            "wood_floor;Building;0;" + floorY + ";0;0;0;0;1;\"\";1;1;1\n" +
            "wood_pole;Building;0;" + poleY + ";0;0;0;0;1;\"\";1;1;1\n", name);
        HammerInvoke(HammerType("ZoneBlueprintFileFormat"), "WriteFile",
            (string)Call("ZoneBlueprintCommands", "GetBlueprintPath", name), blueprint);
        Vector3 target = player.transform.position + Vector3.right * 5f;
        target.y = ZoneSystem.instance.GetGroundHeight(target);
        var anchor = Place(name, target);
        Check((player.transform.position - anchor.transform.position).magnitude < 10f,
            $"depositing player {player.transform.position} is near the chest {anchor.transform.position}");
        var container = anchor.GetComponent<Container>();
        var state = anchor.GetComponent<ZNetView>().GetZDO();
        long creator = player.GetPlayerID() + 977;
        state.Set(ZDOVars.s_creator, creator);
        int cost = (int)HammerInvoke(anchor, "GetRequiredTotal");
        int floorCost = ZNetScene.instance.GetPrefab("wood_floor").GetComponent<Piece>().m_resources.Sum(r => r.GetAmount(0));
        Check(cost > floorCost * 2, "progressive construction fixture includes a post and two floors");
        Piece[] Parts() => FindObjectsByType<Piece>(FindObjectsSortMode.None).Where(p => p && p.GetComponent<ZNetView>() &&
            p.GetComponent<ZNetView>().IsValid() && p.GetComponent<ZNetView>().GetZDO().GetLong(ZDOVars.s_creator) == creator &&
            p.GetComponent<ZNetView>().GetZDO().GetBool("sighsorry.Homestead.blueprint_piece")).ToArray();
        player.GetInventory().GetAllItems().Clear();
        void Deposit(Container chest, string resource, int count)
        {
            CfcAdd(player.GetInventory(), resource, count);
            chest.SetInUse(true);
            InventoryGui.instance.Show(chest);
            AccessTools.Method(typeof(InventoryGui), "OnStackAll").Invoke(InventoryGui.instance, null);
            // These cases exercise manual confirmation. Use vanilla's out-of-range
            // close path to leave the deposit pending. ConstructionPair covers Hide.
            AccessTools.Method(typeof(InventoryGui), "CloseContainer").Invoke(InventoryGui.instance, null);
            InventoryGui.instance.Hide();
        }
        bool Busy(Component c) => c && (bool)c.GetType().GetField("_confirmInProgress", Any).GetValue(c);
        IEnumerator Confirm(Component c)
        {
            HammerInvoke(c, "TryConfirm", player);
            float timeout = Time.realtimeSinceStartup + 12f;
            while (Busy(c) && Time.realtimeSinceStartup < timeout) yield return null;
            Check(!Busy(c), "confirmation completes or releases its reservation");
            yield return new WaitForSeconds(0.35f);
        }
        int postCost = cost - floorCost * 2;
        Deposit(container, "Wood", postCost + floorCost);
        yield return new WaitForSeconds(0.6f);
        Check(!Busy(anchor) && (int)HammerInvoke(anchor, "GetDepositedTotal") == postCost + floorCost &&
            Parts().Length == 0, "losing container range leaves the deposit available for manual confirmation");
        // Keep the second plan airborne so it needs the explicit finish action.
        var wholeTarget = player.transform.position + Vector3.left * 3f;
        wholeTarget.y = ZoneSystem.instance.GetGroundHeight(wholeTarget) + 10f;
        var whole = Place(name, wholeTarget);
        var wholeBox = whole.GetComponent<Container>();
        Check(Shows(anchor, "hs_blueprint_progress_confirm") && Shows(whole, "hs_blueprint_progress_confirm"),
            "both underfunded chests offer partial construction");
        var confirmation = Confirm(anchor);
        while (confirmation.MoveNext()) yield return confirmation.Current;
        Piece[] built = Parts();
        Check(anchor && built.Length == 2 && built.All(p => p.transform.position.y < target.y + 3f),
            "the chest builds bottom up despite reversed file order");
        Deposit(wholeBox, "Wood", postCost + floorCost);
        confirmation = Confirm(whole);
        while (confirmation.MoveNext()) yield return confirmation.Current;
        Check(whole && Shows(whole, "hs_blueprint_progress_confirm") &&
            (int)HammerInvoke(whole, "GetDepositedTotal") == postCost + floorCost,
            "an underfunded airborne plan holds its materials");
        Deposit(wholeBox, "Wood", floorCost);
        Check(Shows(whole, "hs_blueprint_finish_remaining") && Shows(whole, "hs_blueprint_finish_warning"),
            "full funding offers a finish with a collapse warning");
        Vector3 finishPosition = whole.transform.position;
        confirmation = Confirm(whole);
        while (confirmation.MoveNext()) yield return confirmation.Current;
        Check(!whole, "fully funded manual finish completes the airborne plan");
        var finishEffect = GameObject.Find("Finish(Clone)");
        Check(finishEffect && Vector3.Distance(finishEffect.transform.position, finishPosition) < .01f &&
              !finishEffect.GetComponent<ZNetView>(), "local completion effect outlives its chest without a new ZDO");
        HammerInvoke(anchor, "ReloadPlan", true);
        Check((int)HammerInvoke(anchor, "GetRequiredTotal") == floorCost &&
            (int)HammerInvoke(anchor, "GetDepositedTotal") == 0, "reload preserves remaining cost and paid pieces");
        var twinTarget = player.transform.position + Vector3.forward * 4;
        twinTarget.y = ZoneSystem.instance.GetGroundHeight(twinTarget);
        var twin = Place(name, twinTarget);
        var twinChest = twin.GetComponent<Container>();
        Check((int)HammerInvoke(twin, "GetRequiredTotal") == cost, "two chests for the same plan have independent progress");
        Deposit(twinChest, "Wood", postCost + 1);
        confirmation = Confirm(twin);
        while (confirmation.MoveNext()) yield return confirmation.Current;
        var twinState = twin.GetComponent<ZNetView>().GetZDO();
        Check(twin && twinState.GetInt("hs_plan_built_count") == 1 &&
              (int)HammerInvoke(twin, "GetDepositedTotal") == 1, "partial funding builds the post and retains one wood");
        var first = built.Single(p => p.name.StartsWith("wood_pole", StringComparison.Ordinal));
        var floorId = built.Single(p => p != first).GetComponent<ZNetView>().GetZDO().m_uid;
        int previousRevision = state.GetInt("hs_plan_revision");
        string progress = state.GetString("hs_plan_parts");
        ZNetScene.instance.Destroy(first.gameObject);
        yield return new WaitForSeconds(1f);
        Check(anchor && twin, $"both placed chests remain after post removal (primary={anchor != null}, twin={twin != null})");
        HammerInvoke(anchor, "Tick");
        Check(state.GetInt("hs_plan_built_count") == 2 && state.GetInt("hs_plan_revision") == previousRevision &&
              state.GetString("hs_plan_parts") == progress,
              $"removing a post keeps both slots paid (built={state.GetInt("hs_plan_built_count")}, revision={state.GetInt("hs_plan_revision")})");
        int amountDue = (int)HammerInvoke(anchor, "GetRequiredTotal");
        int credit = (int)HammerInvoke(anchor, "GetDepositedTotal");
        Check(amountDue == floorCost && credit == 0 && twinState.GetInt("hs_plan_built_count") == 1,
              $"remaining cost and other chest are unchanged (cost={amountDue}, credit={credit}, twin={twinState.GetInt("hs_plan_built_count")})");
        HammerInvoke(anchor, "ReloadPlan", true);
        Check(Shows(anchor, "hs_blueprint_progress_confirm"), "a reloaded partial plan still requires materials");
        Deposit(container, "Wood", postCost);
        confirmation = Confirm(anchor);
        while (confirmation.MoveNext()) yield return confirmation.Current;
        Check(Parts().Length == 1 && Parts()[0].GetComponent<ZNetView>().GetZDO().m_uid == floorId &&
            (int)HammerInvoke(anchor, "GetDepositedTotal") == postCost,
            "enough wood for the removed post stays available for the next floor");
        var beforeRefund = FindObjectsByType<ItemDrop>(FindObjectsSortMode.None);
        ZNetScene.instance.Destroy(twin.gameObject);
        yield return new WaitForSeconds(0.35f);
        Check(HammerNewWood(beforeRefund) == 1, "removing a partial chest refunds only unused wood");
        // Wait for the independent effect to finish before looking up the next one.
        float finishDeadline = Time.time + 10f;
        while (finishEffect && Time.time < finishDeadline) yield return null;
        Check(!finishEffect, "whole-plan completion effect self-destructs after playback");
        var stagedPosition = anchor.transform.position;
        Deposit(container, "Wood", floorCost - postCost);
        Check(anchor && Parts().Length == 1, "leaving range with full funding still allows manual confirmation");
        confirmation = Confirm(anchor);
        while (confirmation.MoveNext()) yield return confirmation.Current;
        Check(!anchor && Parts().Length == 2 && Parts().All(p => p.name.StartsWith("wood_floor", StringComparison.Ordinal)),
            "final confirmation builds only the high floor and removes the chest without replacing the post");
        var stagedEffect = GameObject.Find("Finish(Clone)");
        Check(stagedEffect && Vector3.Distance(stagedEffect.transform.position, stagedPosition) < .01f,
            "staged completion plays a fresh effect at its chest");
        string small = "probe_complete";
        const string foundation = "stone_pillar";
        Piece stone = ZNetScene.instance.GetPrefab(foundation).GetComponent<Piece>();
        var column = Footprint(foundation);
        var stoneKnown = (HashSet<string>)AccessTools.Field(typeof(Player), "m_knownMaterial").GetValue(player);
        stoneKnown.Add("$item_stone");
        if (stone.m_craftingStation)
            ((Dictionary<string, int>)AccessTools.Field(typeof(Player), "m_knownStations").GetValue(player))[stone.m_craftingStation.m_name] = 1;
        string columnY = (-column.min.y).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        string deckY = (column.size.y - deck.min.y).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        var twoMaterials = Call("ZoneBlueprintFileFormat", "Deserialize", "#Name:" + small +
            "\n#Pieces\nwood_floor;Building;0;" + deckY + ";0;0;0;0;1;\"\";1;1;1\n" +
            "wood_pole;Building;1;" + poleY + ";0;0;0;0;1;\"\";1;1;1\n" +
            foundation + ";Building;0;" + columnY + ";0;0;0;0;1;\"\";1;1;1\n", small);
        HammerInvoke(HammerType("ZoneBlueprintFileFormat"), "WriteFile",
            (string)Call("ZoneBlueprintCommands", "GetBlueprintPath", small), twoMaterials);
        target = player.transform.position + Vector3.back * 3f;
        target.y = ZoneSystem.instance.GetGroundHeight(target);
        var single = Place(small, target);
        single.GetComponent<ZNetView>().GetZDO().Set(ZDOVars.s_creator, creator);
        var one = single.GetComponent<Container>();
        Deposit(one, "Wood", floorCost + postCost);
        confirmation = Confirm(single);
        while (confirmation.MoveNext()) yield return confirmation.Current;
        Check(single && Parts().Length == 3 && Parts().Count(p => p.name.StartsWith("wood_pole", StringComparison.Ordinal)) == 1 &&
            (int)HammerInvoke(single, "GetDepositedTotal") == floorCost,
            "an affordable ground post builds beside missing stone while wood for the upper floor stays in escrow");
        Deposit(one, "Stone", stone.m_resources.Sum(r => r.GetAmount(0)));
        confirmation = Confirm(single);
        while (confirmation.MoveNext()) yield return confirmation.Current;
        Check(!single && Parts().Length == 5, "stone unlocks both bands with one confirmation");

        // Build on a temporary contact, then remove it before the vanilla wear check.
        string airborne = "probe_collapse";
        object floating = Call("ZoneBlueprintFileFormat", "Deserialize", "#Name:" + airborne +
            "\n#Pieces\nwood_floor;Building;0;25;0;0;0;0;1;\"\";1;1;1\n" +
            "wood_floor;Building;0;28;0;0;0;0;1;\"\";1;1;1\n", airborne);
        HammerInvoke(HammerType("ZoneBlueprintFileFormat"), "WriteFile",
            (string)Call("ZoneBlueprintCommands", "GetBlueprintPath", airborne), floating);
        var floatingPlan = Place(airborne, target + Vector3.right);
        var floatingState = floatingPlan.GetComponent<ZNetView>().GetZDO();
        floatingState.Set(ZDOVars.s_creator, creator);
        var floatingBox = floatingPlan.GetComponent<Container>();
        var support = new GameObject("Removable test footing") { layer = LayerMask.NameToLayer("terrain") };
        fixtures.Add(support);
        support.transform.position = target + Vector3.right + Vector3.up * (25f + deck.min.y - .5f);
        support.AddComponent<BoxCollider>();
        Physics.SyncTransforms();
        Deposit(floatingBox, "Wood", floorCost);
        confirmation = Confirm(floatingPlan);
        while (confirmation.MoveNext()) yield return confirmation.Current;
        var floatingPiece = Parts().Single(p => p.transform.position.y > target.y + 23f);
        GameObject preview = HammerPlanVisualRoot(floatingPlan);
        bool Visible(int slot) => preview.transform.GetChild(slot).GetComponentsInChildren<Renderer>().Any(r => r.enabled);
        Check(preview && preview.transform.childCount == 2 && !Visible(0) && Visible(1),
            "only the unpaid floor has a visible silhouette after partial construction");
        Destroy(support);
        yield return null;
        Physics.SyncTransforms();
        var dropBefore = FindObjectsByType<ItemDrop>(FindObjectsSortMode.None);
        var wear = floatingPiece.GetComponent<WearNTear>();
        wear.OnPlaced();
        wear.UpdateWear(Time.time);
        yield return new WaitForSeconds(1f);
        HammerInvoke(floatingPlan, "Tick");
        Check(!floatingPiece && floatingState.GetInt("hs_plan_built_count") == 1 &&
            (int)HammerInvoke(floatingPlan, "GetRequiredTotal") == floorCost &&
            (int)HammerInvoke(floatingPlan, "GetDepositedTotal") == 0 && HammerNewWood(dropBefore) == floorCost,
            "vanilla collapse drops wood once without reopening the slot or crediting the chest");
        Check(preview && preview == HammerPlanVisualRoot(floatingPlan) && !Visible(0) && Visible(1),
            "collapse does not restore the missing silhouette");
        setting("_planPreviewMeshMerge", "On");
        HammerInvoke(floatingPlan, "ReloadPlan", true);
        HammerInvoke(floatingPlan, "Tick");
        preview = HammerPlanVisualRoot(floatingPlan);
        Check(preview && preview.transform.childCount == 1 && Visible(0) &&
            Mathf.Abs(preview.transform.GetChild(0).localPosition.y - 28f) < 0.01f,
            "reloaded preview only creates geometry for the unfinished upper floor");
        setting("_planPreviewMeshMerge", "Off");
        Deposit(floatingBox, "Wood", floorCost);
        confirmation = Confirm(floatingPlan);
        while (confirmation.MoveNext()) yield return confirmation.Current;
        Check(!floatingPlan && Parts().Length == 6 && Parts().Count(p => Mathf.Abs(p.transform.position.y - target.y - 28f) < 0.01f) == 1,
            "after collapse the remaining materials complete only the upper floor");

        // The first floor parents the combined renderer. Paying for it must not hide its neighbours.
        const string grid = "probe_staged_merge";
        string layout = "#Name:" + grid + "\n#Pieces\n" + string.Concat(Enumerable.Range(0, 9)
            .Select(i => $"wood_floor;Building;{i % 3 * 2};0;{i / 3 * 2};0;0;0;1;\"\";1;1;1\n"));
        HammerInvoke(HammerType("ZoneBlueprintFileFormat"), "WriteFile",
            (string)Call("ZoneBlueprintCommands", "GetBlueprintPath", grid),
            Call("ZoneBlueprintFileFormat", "Deserialize", layout, grid));
        setting("_planPreviewMeshMerge", "On");
        var at = player.transform.position + Vector3.forward * 3;
        at.y = ZoneSystem.instance.GetGroundHeight(at);
        var merged = Place(grid, at);
        var meshRoot = HammerPlanVisualRoot(merged);
        MeshFilter[] VisibleMeshes() => meshRoot.GetComponentsInChildren<MeshFilter>()
            .Where(f => f.sharedMesh && f.GetComponent<MeshRenderer>().enabled).ToArray();
        long Indices() => VisibleMeshes().Sum(f => Enumerable.Range(0, f.sharedMesh.subMeshCount)
            .Sum(slot => (long)f.sharedMesh.GetIndexCount(slot)));
        long all = Indices();
        Check(all > 0 && VisibleMeshes().Any(f => f.sharedMesh.name == "Homestead plan preview"),
            "nine adjacent floors use a combined pending mesh");
        Deposit(merged.GetComponent<Container>(), "Wood", floorCost);
        confirmation = Confirm(merged);
        while (confirmation.MoveNext()) yield return confirmation.Current;
        Check(Indices() * 9 == all * 8, "completing the first slot leaves eight floors in the combined mesh");
        var paidFloor = FindObjectsByType<Piece>(FindObjectsSortMode.None).Single(p =>
            p.name.StartsWith("wood_floor", StringComparison.Ordinal) && Vector3.Distance(p.transform.position, at) < .05f);
        ZNetScene.instance.Destroy(paidFloor.gameObject);
        yield return new WaitForSeconds(0.7f);
        HammerInvoke(merged, "Tick");
        Check(Indices() * 9 == all * 8, "deleting the first floor does not restore it in the combined mesh");
        setting("_planPreviewMeshMerge", "Off");
        HammerInvoke(merged, "Tick");
        Check(Indices() * 9 == all * 8 && !meshRoot.transform.GetChild(0).GetComponentsInChildren<Renderer>().Any(r => r.enabled),
            "disabling mesh merging keeps the paid slot hidden and all remaining geometry visible");
        ZNetScene.instance.Destroy(merged.gameObject);
    }

    private void CheckHammerPlayerValidation(Player player, Piece floor, object blueprint, Vector3 center,
        HashSet<string> known, Dictionary<string, int> stations, Action<string, string> setSetting, Harmony hooks)
    {
        Type resultType = HammerType("HomesteadCommandResult");
        Delegate callback = Delegate.CreateDelegate(typeof(Action<>).MakeGenericType(resultType), this,
            GetType().GetMethod(nameof(HammerRecordResult), Any).MakeGenericMethod(resultType));
        int commits = 0;
        object Run(object policy = null)
        {
            hammerResult = null;
            IEnumerator routine = (IEnumerator)HammerInvoke(HammerType("ZoneBlueprintCommands"), "FinalizeBlueprintPlanAsync",
                "hammer_validation", blueprint, player, center, Quaternion.identity, center, new Dictionary<string, int>(),
                policy ?? HammerPolicy(player), player.GetPlayerID(), player.GetPlayerName(), -1,
                (Func<bool>)(() => true), (Func<bool>)(() => { commits++; return false; }), callback);
            HammerDrain(routine);
            Check(hammerResult != null, "confirmation returns an explicit result");
            return hammerResult;
        }
        bool Success(object result) => (bool)result.GetType().GetProperty("Success").GetValue(result);
        bool Failure(object result, string key) => !Success(result) &&
            (string)result.GetType().GetProperty("Message").GetValue(result) ==
            (string)HammerInvoke(HammerType("HomesteadLocalization"), "Format", key, new object[] { floor.name });
        HammerSetKey(GlobalKeys.NoBuildCost, false);
        HammerSetKey(GlobalKeys.NoCraftCost, false);
        known.Clear(); stations.Clear();
        if (floor.m_craftingStation) stations[floor.m_craftingStation.m_name] = 1;
        HammerSetKey(GlobalKeys.NoWorkbench, true);
        Check(Failure(Run(), "hs_blueprint_missing_known_station_or_materials") && commits == 0,
            "normal-world confirmation still rejects an undiscovered recipe");
        HammerSetKey(GlobalKeys.NoCraftCost, true);
        Check(Failure(Run(), "hs_blueprint_missing_known_station_or_materials") && commits == 0,
            "NoCraftCost alone does not bypass recipe discovery");
        HammerSetKey(GlobalKeys.NoCraftCost, false);
        foreach (Piece.Requirement req in floor.m_resources) if (req.m_resItem) known.Add(req.m_resItem.m_itemData.m_shared.m_name);
        stations.Clear();
        Check(Failure(Run(), "hs_blueprint_missing_known_station_or_materials") && commits == 0,
            "normal-world confirmation still requires discovery of the required station");
        if (floor.m_craftingStation) stations[floor.m_craftingStation.m_name] = 1;
        HammerSetKey(GlobalKeys.NoWorkbench, false);
        Check(floor.m_craftingStation && !CraftingStation.HaveBuildStationInRange(floor.m_craftingStation.m_name, center),
            "the test chest is outside workbench range");
        Check(Failure(Run(), "hs_blueprint_missing_crafting_station") && commits == 0,
            "normal-world confirmation still requires an actual nearby workbench");
        HammerSetKey(GlobalKeys.NoCraftCost, true);
        Check(Failure(Run(), "hs_blueprint_missing_crafting_station") && commits == 0,
            "NoCraftCost alone does not bypass the nearby workbench requirement");
        HammerSetKey(GlobalKeys.NoCraftCost, false);
        HammerSetKey(GlobalKeys.NoWorkbench, true);
        Check(!Success(Run()) && commits == 0, "normal confirmation still requires paid materials despite known recipe and NoWorkbench");
        HammerSetKey(GlobalKeys.NoBuildCost, true);
        HammerSetKey(GlobalKeys.NoWorkbench, false);
        known.Clear(); stations.Clear();
        string originalDlc = floor.m_dlc;
        try
        {
            floor.m_dlc = "HomesteadProbeMissingDlc_" + Guid.NewGuid().ToString("N");
            Check(!Success(Run()) && commits == 0, "Hammer confirmation retains the unrelated DLC ownership requirement");
        }
        finally { floor.m_dlc = originalDlc; }
        int before = FindObjectsByType<Piece>(FindObjectsSortMode.None).Count(p => p.GetComponent<ZNetView>() &&
            p.GetComponent<ZNetView>().IsValid() && p.GetComponent<ZNetView>().GetZDO().GetBool("sighsorry.Homestead.blueprint_piece", false));
        Check(!Success(Run()) && commits == 1,
            "Hammer confirmation reaches commit without known recipe, station discovery, nearby workbench, or paid materials");
        int after = FindObjectsByType<Piece>(FindObjectsSortMode.None).Count(p => p.GetComponent<ZNetView>() &&
            p.GetComponent<ZNetView>().IsValid() && p.GetComponent<ZNetView>().GetZDO().GetBool("sighsorry.Homestead.blueprint_piece", false));
        Check(after == before, "failed commit rolls back the free structure instead of leaving unpaid pieces");
        object stale = HammerPolicy(player);
        HammerSetKey(GlobalKeys.NoBuildCost, false);
        Check(!Success(Run(stale)) && commits == 1, "changed world policy aborts before another commit");
        HammerSetKey(GlobalKeys.NoBuildCost, true);

        // Intercept the terrain boundary, not the policy/permission implementation.
        // This verifies the actual finalizer never promotes world-free to ward bypass.
        IList contacts = (IList)blueprint.GetType().GetProperty("TerrainContacts").GetValue(blueprint);
        contacts.Add(Activator.CreateInstance(HammerType("ZoneBlueprintTerrainContact")));
        setSetting("_terrainSupport", "On");
        hooks.Patch(AccessTools.Method(HammerType("HomesteadTerrainSupport"), "ApplyWorldSupportContactsAsync"),
            prefix: new HarmonyMethod(typeof(Probe), nameof(HammerTerrainBoundary)));
        hammerTerrainCalls = 0;
        hammerTerrainIgnoredWard = true;
        try
        {
            Check(!Success(Run()) && hammerTerrainCalls == 1 && !hammerTerrainIgnoredWard,
                "world-free finalizer retains the terrain ward-access boundary");
        }
        finally
        {
            hooks.UnpatchSelf();
            contacts.Clear();
            setSetting("_terrainSupport", "Off");
        }
    }
}
