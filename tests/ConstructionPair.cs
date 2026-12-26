// Opt-in extension to the isolated GameTest Pair host. Does not ship in Homestead.
// Run in a fresh PowerShell: $env:CustomAfterMicrosoftCommonTargets = (Resolve-Path tests/ConstructionPair.targets).Path
// .\GameTest\Run.ps1 -Mode Pair or Client (Server runs the 1,000-piece completion probe)
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ValheimGameTest;

[BepInPlugin("local.homestead.construction", "Homestead construction probe", "1.0.0")]
[BepInDependency("local.valheimtest.smoke")]
public sealed class ConstructionPair : BaseUnityPlugin
{
    private void Awake()
    {
        var patches = new Harmony("local.homestead.construction");
        if (SmokeHost.Server && SmokeHost.Pair != null)
            patches.Patch(AccessTools.Method(typeof(ZSocket2), "GetHostName"),
                postfix: new HarmonyMethod(typeof(ConstructionPair), nameof(LocalPeerName)));
        patches.Patch(AccessTools.Method(typeof(SmokeHost), "Run"),
            postfix: new HarmonyMethod(typeof(ConstructionPair), nameof(Insert)));
        if (!SmokeHost.Server)
        {
            patches.Patch(AccessTools.Method(typeof(ZSFX), nameof(ZSFX.Play)),
                postfix: new HarmonyMethod(typeof(ConstructionPair), nameof(ObserveSound)));
            patches.Patch(AccessTools.Method(typeof(CraftingStation), nameof(CraftingStation.HaveBuildStationInRange)),
                prefix: new HarmonyMethod(typeof(ConstructionPair), nameof(ObserveStation)) { priority = Priority.Last });
        }
    }

    private static Vector3 _stationProbe;
    private static int _stationChecks;
    private static void ObserveStation(Vector3 point)
    {
        if (point == _stationProbe) ++_stationChecks;
    }

    private static readonly HashSet<string> Sounds = new();
    private static void ObserveSound(ZSFX __instance)
    {
        string name = __instance.name.Replace("(Clone)", "");
        if (name is not ("SetDown" or "Unlatch" or "Close" or "Knock" or "Collapse" or "Deposit" or "Finish")) return;
        if (!__instance.GetComponentInParent<ParticleSystem>()) return;
        var source = __instance.GetComponent<AudioSource>();
        SmokeHost.Log($"Chest {name} clip={source.clip?.name} playing={source.isPlaying} group={source.outputAudioMixerGroup?.name} volume={source.volume:F3} pitch={source.pitch:F3} spread={source.spread:F1} range={source.minDistance}-{source.maxDistance}");
        if (name == "Finish" && (source.clip?.name != "FinishAir" || source.clip.channels != 1 ||
            source.clip.frequency != 44100 || source.clip.samples != 39249 ||
            __instance.m_minDelay != 0 || __instance.m_maxDelay != 0 ||
            __instance.GetComponentsInChildren<AudioSource>(true).Length != 1))
            throw new Exception("Expected one immediate completion impact");
        if (source.isPlaying && source.spatialBlend == 1 && source.outputAudioMixerGroup?.name == "SFX" &&
            __instance.m_audioClips.All(c => c) && __instance.m_audioClips.Contains(source.clip)) Sounds.Add(name);
    }

    // CustomSocket reports an IP address. Give this isolated loopback peer the
    // same platform identity as the GameTest client so normal placement can run.
    private static void LocalPeerName(ref string __result)
    {
        if (ZNet.m_onlineBackend == OnlineBackendType.CustomSocket && __result == "127.0.0.1")
            __result = new Splatform.PlatformUserID("Local", 1200UL).ToString();
    }

    private static void Insert(ref IEnumerator __result) => __result = Run(__result);

    private static IEnumerator Run(IEnumerator original)
    {
        var cfg = BepInEx.Bootstrap.Chainloader.PluginInfos["sighsorry.Homestead"].Instance.Config;
        if (cfg.ContainsKey(new ConfigDefinition("07 - Blueprint", "Progressive Construction")))
            throw new Exception("Removed construction mode is still bound");
        if (cfg.ContainsKey(new ConfigDefinition("07 - Blueprint", "AzuCraftyBoxes Pull Mode")))
            throw new Exception("Removed pull mode is still bound");
        if (SmokeHost.Server && SmokeHost.Pair == null)
        {
            while (original.MoveNext()) yield return original.Current;
            CheckBulkCompletion();
            CheckSupportRevalidation();
            SupportOracle.Run();
            CheckOpposingSupports();
            yield break;
        }
        bool tested = false;
        while (original.MoveNext())
        {
            yield return original.Current;
            if (tested) continue;
            if (SmokeHost.Server)
            {
                if (!ZoneSystem.instance || !ZoneSystem.instance.LocationsGenerated) continue;
                tested = true;
                continue;
            }
            if (original.Current is not WaitForSeconds || !Player.m_localPlayer) continue;
            tested = true;
            var probe = Test();
            while (probe.MoveNext()) yield return probe.Current;
        }
        if (!tested) throw new Exception("Construction scenario did not run.");
    }

    private const string Name = "pair_construction";
    private static Bounds BoundsOf(string name)
    {
        object[] args = { ZNetScene.instance.GetPrefab(name), Vector3.zero, Quaternion.identity, Vector3.one, null };
        if (!(bool)AccessTools.Method(AccessTools.TypeByName("Homestead.HomesteadTerrainSupport"),
            "TryGetWearNTearBounds").Invoke(null, args)) throw new Exception("No bounds for " + name);
        return (Bounds)args[4];
    }

    private static string Row(string prefab, int x, float y) =>
        FormattableString.Invariant($"{prefab};Building;{x};{y};0;0;0;0;1;\"\";1;1;1\n");

    // The dedicated process has ZDOs but no local heightmap at this site.
    // Use the same ground-mask and live-ID inputs a remote owner would submit.
    private static Func<ZDO, long, Vector3, bool> ServerPlan(Component anchor, ZDO state, Vector3 origin,
        int count, IEnumerable<int> grounded, params ZDOID[] neighbors)
    {
        var type = anchor.GetType();
        object Field(string field) => AccessTools.Field(type, field).GetValue(anchor);
        var identity = AccessTools.Method(type, "Identity").Invoke(null, new[] { Field("_blueprint"), Field("_plan") });
        var surveyType = AccessTools.Inner(AccessTools.TypeByName("Homestead.BlueprintPieceSupport"), "Survey");
        object survey = null;
        if (grounded != null)
        {
            var mask = new byte[(count + 7) / 8];
            foreach (int index in grounded) mask[index / 8] |= (byte)(1 << (index % 8));
            survey = AccessTools.Constructor(surveyType, new[] { typeof(byte[]) }).Invoke(new object[] { mask });
            var observed = (Dictionary<ZDOID, bool>)AccessTools.Field(surveyType, "Neighbors").GetValue(survey);
            foreach (var id in neighbors) observed.Add(id, false);
        }
        var selected = Activator.CreateInstance(AccessTools.Inner(type, "StageSelection"), true);
        var scan = (IEnumerable)AccessTools.Method(type, "SelectPieces").Invoke(null, new object[] {
            Field("_plan"), Field("_built"), state, origin, null, survey, selected, survey == null });
        foreach (var _ in scan) { }
        var digest = AccessTools.Method(type, "SelectionId").Invoke(null, new[] { identity, selected });
        var planType = AccessTools.Inner(type, "ConstructionPlan");
        var plan = AccessTools.Constructor(planType, new[] { typeof(ZDO), typeof(string), surveyType, typeof(HashSet<int>),
            typeof(long), typeof(Vector3) }).Invoke(new object[] { state, digest, survey, null, 101L, origin });
        var advance = AccessTools.MethodDelegate<Func<bool>>(AccessTools.Method(planType, "FinishSelection"), plan);
        var build = AccessTools.MethodDelegate<Func<ZDO, long, Vector3, bool>>(AccessTools.Method(planType, "BuildBatch"), plan);
        uint revision = state.DataRevision;
        while (!advance())
            if (build(state, 101, origin) || revision != state.DataRevision)
                throw new Exception("Partial selection allowed a debit");
        return build;
    }

    private static void CheckSupportRevalidation()
    {
        const string name = "server_support";
        var start = new Vector3(512, 90, 512);
        var type = AccessTools.TypeByName("Homestead.ZoneBlueprintPlanAnchor");
        var path = (string)AccessTools.Method(AccessTools.TypeByName("Homestead.ZoneBlueprintCommands"),
            "GetPlanGhostBlueprintPath").Invoke(null, new object[] { name });
        var floor = BoundsOf("wood_floor");
        var post = BoundsOf("wood_pole2");
        File.WriteAllText(path, "#Name:" + name + "\n#Pieces\n" +
            // A 0.13 m floor would let the next floor touch the post directly
            // through vanilla's 0.15 m padding. Separate them with a 2 m wall.
            Row("woodwall", 4, 4f - BoundsOf("woodwall").min.y) +
            string.Concat(Enumerable.Range(2, 3).Select(i => Row("wood_floor", i * 4, 4f - floor.min.y))) +
            Row("wood_floor", 4, 4f + BoundsOf("woodwall").size.y - floor.min.y) +
            string.Concat(Enumerable.Range(0, 127).Select(i => FormattableString.Invariant(
                $"wood_floor;Building;{(i % 16 - 8)*2};{4f - floor.min.y};{8+i/16*2};0;0;0;1;\"\";1;1;1\n"))));
        var chest = Instantiate(ZNetScene.instance.GetPrefab("piece_chest_wood_blueprint"), start + Vector3.left * 2, Quaternion.identity);
        var anchor = chest.GetComponent(type);
        var state = chest.GetComponent<ZNetView>().GetZDO();
        AccessTools.Method(type, "SetPlan").Invoke(anchor, new object[] { name, start, Quaternion.identity });
        var wood = ((IList)AccessTools.Field(type, "_requirements").GetValue(anchor))[0];
        AccessTools.Method(type, "AcceptMaterialAmount").Invoke(anchor, new object[] { wood, 264 });
        var supports = new List<ZDOID>();
        int hash = "wood_pole2".GetStableHashCode();
        for (int i = 1; i <= 4; i++)
        {
            var pos = start + new Vector3(i == 3 ? 30 : i * 4, 4f - post.max.y - .02f, 0);
            var z = ZDOMan.instance.CreateNewZDO(pos, hash);
            z.SetPrefab(hash);
            z.SetRotation(Quaternion.identity);
            z.Persistent = true;
            z.SetOwner(ZNet.GetUID());
            z.Set(ZDOVars.s_support, 80f);
            supports.Add(z.m_uid);
        }
        var build = ServerPlan(anchor, state, start, 132, Enumerable.Range(5, 127), supports.ToArray());
        ZDOMan.instance.GetZDO(supports[0]).Set(ZDOVars.s_support, 11f);
        ZDOMan.instance.DestroyZDO(ZDOMan.instance.GetZDO(supports[1]));
        if (!build(state, 101, start) || state.GetInt("hs_plan_built_count") != 128)
            throw new Exception("Independent 128-piece batch failed");
        // The post recovers between batches but its skipped floor was never placed.
        ZDOMan.instance.GetZDO(supports[0]).Set(ZDOVars.s_support, 80f);
        if (build(state, 101, start) || state.GetInt("hs_plan_built_count") != 128 ||
            state.GetInt("hs_plan_material_$item_wood") != 8 ||
            (Convert.FromBase64String(state.GetString("hs_plan_parts").Split(':')[1])[0] & 31) != 0b01000)
            throw new Exception($"Wrong server settlement: paid={state.GetInt("hs_plan_built_count")}, wood={state.GetInt("hs_plan_material_$item_wood")}, snapshot={state.GetString("hs_plan_parts")}");
        SmokeHost.Log("PASS server rejected weakened, destroyed and distant supports plus the dependent floor, paid once for 128 independent floors even after post recovery");
    }

    private static void CheckOpposingSupports()
    {
        const string name = "server_bridge";
        var start = new Vector3(768, 90, 768);
        var type = AccessTools.TypeByName("Homestead.ZoneBlueprintPlanAnchor");
        var path = (string)AccessTools.Method(AccessTools.TypeByName("Homestead.ZoneBlueprintCommands"),
            "GetPlanGhostBlueprintPath").Invoke(null, new object[] { name });
        File.WriteAllText(path, "#Name:" + name + "\n#Pieces\n" +
            Row("stone_floor_2x2", 0, 0) + Row("stone_floor_2x2", 7, 0));
        var chest = Instantiate(ZNetScene.instance.GetPrefab("piece_chest_wood_blueprint"), start + Vector3.back * 3, Quaternion.identity);
        var anchor = chest.GetComponent(type);
        var state = chest.GetComponent<ZNetView>().GetZDO();
        AccessTools.Method(type, "SetPlan").Invoke(anchor, new object[] { name, start, Quaternion.identity });
        var recipe = ((IList)AccessTools.Field(type, "_requirements").GetValue(anchor))[0];
        int cost = ZNetScene.instance.GetPrefab("stone_floor_2x2").GetComponent<Piece>().m_resources.Single().GetAmount(0);
        AccessTools.Method(type, "AcceptMaterialAmount").Invoke(anchor, new object[] { recipe, cost });
        int hash = "stone_wall_1x1".GetStableHashCode();
        ZDO Donor(float x)
        {
            var zdo = ZDOMan.instance.CreateNewZDO(start + Vector3.right * x, hash);
            zdo.SetPrefab(hash);
            zdo.SetRotation(Quaternion.identity);
            zdo.Persistent = true;
            zdo.SetOwner(ZNet.GetUID());
            zdo.Set(ZDOVars.s_support, 600f);
            return zdo;
        }
        var left = Donor(-1.4f);
        var right = Donor(1.4f);
        Func<ZDO, long, Vector3, bool> Select() =>
            ServerPlan(anchor, state, start, 2, Array.Empty<int>(), left.m_uid, right.m_uid);
        foreach (var support in new[] { left, right })
        {
            var build = Select();
            support.Set(ZDOVars.s_support, 0f);
            if (build(state, 101, start) || state.GetInt("hs_plan_built_count") != 0 ||
                state.GetInt("hs_plan_material_$item_stone") != cost)
                throw new Exception("A single remaining support spent the bridge's stone");
            support.Set(ZDOVars.s_support, 600f);
        }
        var valid = Select();
        if (!valid(state, 101, start) || valid(state, 101, start) || state.GetInt("hs_plan_built_count") != 1 ||
            state.GetInt("hs_plan_material_$item_stone") != 0)
            throw new Exception("Opposing supports failed to settle the floor exactly once");
        SmokeHost.Log("PASS either support lost after planning cancels the debit, both restored settle the stone once");
    }

    private static void CheckBulkCompletion()
    {
        // Exercise the real server batch builder without loading any scene pieces.
        const int count = 1000;
        var type = AccessTools.TypeByName("Homestead.ZoneBlueprintPlanAnchor");
        var remove = AccessTools.MethodDelegate<Action<ZDOID>>(AccessTools.Method(typeof(ZDOMan), "HandleDestroyedZDO"), ZDOMan.instance);
        var path = (string)AccessTools.Method(AccessTools.TypeByName("Homestead.ZoneBlueprintCommands"),
            "GetPlanGhostBlueprintPath").Invoke(null, new object[] { Name });
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var text = new System.Text.StringBuilder("#Name:" + Name + "\n#Pieces\n");
        for (int i = 0; i < count; i++)
            text.Append($"wood_pole2;Building;{(i % 25 - 12)*2};{i / 250 * 2};{(i % 250 / 25 - 5)*2};0;0;0;1;\"\";1;1;1\n");
        text.Append("wood_floor;Building;0;22;0;0;0;0;1;\"\";1;1;1\n");
        File.WriteAllText(path, text.ToString());
        var start = new Vector3(256, 90, 256);
        var chest = Instantiate(ZNetScene.instance.GetPrefab("piece_chest_wood_blueprint"), start, Quaternion.identity);
        var anchor = chest.GetComponent(type);
        var state = chest.GetComponent<ZNetView>().GetZDO();
        AccessTools.Method(type, "SetPlan").Invoke(anchor, new object[] { Name, start, Quaternion.identity });
        object Field(string field) => AccessTools.Field(type, field).GetValue(anchor);
        var recipe = ((IList)Field("_requirements"))[0];
        int amount = count * ZNetScene.instance.GetPrefab("wood_pole2").GetComponent<Piece>().m_resources[0].GetAmount(0);
        AccessTools.Method(type, "AcceptMaterialAmount").Invoke(anchor, new object[] { recipe, amount });
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var build = ServerPlan(anchor, state, start, count + 1, Enumerable.Range(0, 250));
        timer.Stop();
        SmokeHost.Log($"1,000 posts in four bands, selection + server reconstruction {timer.ElapsedMilliseconds} ms");
        int frames = 0;
        while (state.GetInt("hs_plan_built_count") < count)
            if (++frames > 32 || !build(state, 100, start)) throw new Exception("Bulk construction stopped at " + state.GetInt("hs_plan_built_count"));
        var pieces = ZDOExtraData.GetAllZDOIDsWithHash(ZDOExtraData.Type.Int, "sighsorry.Homestead.blueprint_piece".GetStableHashCode())
            .Select(id => ZDOMan.instance.GetZDO(id)).Where(z => z.GetLong(ZDOVars.s_creator) == 100).ToArray();
        if (pieces.Length != count || state.GetInt("hs_plan_material_$item_wood") != 0 ||
            pieces.Any(p => p.GetLong("hs_plan_site") != 0 || p.GetInt("hs_plan_slot") != 0))
            throw new Exception("Unexpected bulk payment or per-piece link");
        SmokeHost.Log($"PASS {count} paid pieces in {frames} batches with no per-piece tracking tags");
        var snapshot = state.GetString("hs_plan_parts");
        foreach (var piece in pieces) remove(piece.m_uid);
        AccessTools.Method(type, "ReloadPlan").Invoke(anchor, new object[] { true });
        int due = (int)AccessTools.Method(type, "GetRequiredTotal").Invoke(anchor, null);
        int upper = ZNetScene.instance.GetPrefab("wood_floor").GetComponent<Piece>().m_resources.Sum(r => r.GetAmount(0));
        if (state.GetInt("hs_plan_built_count") != count || state.GetString("hs_plan_parts") != snapshot ||
            state.GetInt("hs_plan_material_$item_wood") != 0 || due != upper)
            throw new Exception("Destroyed lower pieces were charged again");
        SmokeHost.Log("PASS after removing all 1,000 pieces and reloading the plan, only the upper floor is payable");

        // Exercise Valheim's world data format here, separate from the Pair network test.
        var saved = new ZPackage();
        ZDOExtraData.PrepareSave();
        try { state.Save(saved); }
        finally { ZDOExtraData.ClearSave(); }
        saved.SetPos(0);
        var loaded = new ZDO();
        try
        {
            loaded.Load(saved, global::Version.c_WorldVersion);
            if (loaded.m_uid == state.m_uid ||
                loaded.GetInt("hs_plan_built_count") != count || loaded.GetString("hs_plan_parts") != snapshot)
                throw new Exception("Paid slots did not survive save/load");
        }
        finally { loaded.Reset(); }
        SmokeHost.Log("PASS game ZDO.Save/Load preserves all paid slots under a new ID");

        // A manual finish must cover the last batch before charging the first one.
        var second = Instantiate(ZNetScene.instance.GetPrefab("piece_chest_wood_blueprint"), start, Quaternion.identity);
        var remaining = second.GetComponent(type);
        var balance = second.GetComponent<ZNetView>().GetZDO();
        AccessTools.Method(type, "SetPlan").Invoke(remaining, new object[] { Name, start, Quaternion.identity });
        var accept = AccessTools.Method(type, "AcceptMaterialAmount");
        accept.Invoke(remaining, new object[] { recipe, amount + upper - 1 });
        void MustReject()
        {
            uint before = balance.DataRevision;
            try { ServerPlan(remaining, balance, start, count + 1, null); }
            catch (InvalidOperationException)
            {
                if (balance.DataRevision == before && balance.GetInt("hs_plan_built_count") == 0) return;
            }
            throw new Exception("Unaffordable manual finish was accepted or changed the chest");
        }
        MustReject();
        accept.Invoke(remaining, new object[] { recipe, 1 });
        string refund = balance.GetString("hs_plan_refund_payload");
        balance.Set("hs_plan_refund_payload", "");
        MustReject();
        balance.Set("hs_plan_refund_payload", refund);
        var finish = ServerPlan(remaining, balance, start, count + 1, null);
        if (!finish(balance, 102, start) || balance.GetInt("hs_plan_built_count") != 128)
            throw new Exception("Funded manual batch was not committed");
        AccessTools.Method(type, "ReloadPlan").Invoke(remaining, new object[] { true });
        var resume = ServerPlan(remaining, balance, start, count + 1, null);
        if (!finish(balance, 102, start) || resume(balance, 102, start))
            throw new Exception("Two plans debited the same progress");
        AccessTools.Method(type, "ReloadPlan").Invoke(remaining, new object[] { true });
        resume = ServerPlan(remaining, balance, start, count + 1, null);
        for (int i = 0; i < 6; ++i)
            if (!resume(balance, 102, start)) throw new Exception("Interrupted manual finish did not resume");
        var all = ZDOExtraData.GetAllZDOIDsWithHash(ZDOExtraData.Type.Int, "sighsorry.Homestead.blueprint_piece".GetStableHashCode())
            .Select(id => ZDOMan.instance.GetZDO(id)).Where(z => z != null && z.GetLong(ZDOVars.s_creator) == 102).ToArray();
        if (all.Length != count + 1 || all.Select(z => z.GetPosition()).Distinct().Count() != count + 1 ||
            resume(balance, 102, start)) throw new Exception("Manual finish duplicated or missed a paid piece");
        foreach (var piece in all) remove(piece.m_uid);
        SmokeHost.Log("PASS 1001-piece manual finish denied short and mismatched balances, resumed and paid each piece once");

        const string distantName = "server_distant";
        var distantPath = (string)AccessTools.Method(AccessTools.TypeByName("Homestead.ZoneBlueprintCommands"),
            "GetPlanGhostBlueprintPath").Invoke(null, new object[] { distantName });
        File.WriteAllText(distantPath, "#Name:" + distantName + "\n#Pieces\n" +
            string.Concat(Enumerable.Range(0, 128).Select(i => Row("wood_floor", i % 16 * 2, i / 16 * 2))) +
            Row("wood_floor", 480, 0));
        var third = Instantiate(ZNetScene.instance.GetPrefab("piece_chest_wood_blueprint"), start, Quaternion.identity);
        var distant = third.GetComponent(type);
        var account = third.GetComponent<ZNetView>().GetZDO();
        AccessTools.Method(type, "SetPlan").Invoke(distant, new object[] { distantName, start, Quaternion.identity });
        var floorCost = ((IList)AccessTools.Field(type, "_requirements").GetValue(distant))[0];
        int total = (int)AccessTools.Method(type, "GetRequiredTotal").Invoke(distant, null);
        accept.Invoke(distant, new object[] { floorCost, total });
        uint revision = account.DataRevision;
        try { ServerPlan(distant, account, start, 129, null); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("Cannot finish all remaining") &&
            account.DataRevision == revision && account.GetInt("hs_plan_material_$item_wood") == total)
        {
            SmokeHost.Log("PASS out-of-range piece 129 denied before charging the first batch");
            return;
        }
        throw new Exception("An out-of-range second batch was not rejected before settlement");
    }

    private static bool ConfirmShortcut(KeyboardShortcut __instance, ref bool __result)
    {
        __result = __instance.MainKey == KeyCode.E && __instance.Modifiers.Contains(KeyCode.LeftAlt);
        return false;
    }

    private static void Confirm(Container chest, Player player)
    {
        var keys = new Harmony("local.homestead.confirm");
        try
        {
            keys.Patch(AccessTools.Method(typeof(KeyboardShortcut), "IsDown"),
                prefix: new HarmonyMethod(typeof(ConstructionPair), nameof(ConfirmShortcut)));
            chest.Interact(player, false, false);
        }
        finally { keys.UnpatchSelf(); }
    }

    // Batch mode has no screen backbuffer. Render the live inventory canvas and restore it.
    private static void CaptureInventory(Canvas canvas)
    {
        var captures = (string)AccessTools.Field(typeof(SmokeHost), "captures").GetValue(null);
        Directory.CreateDirectory(captures);
        var mode = canvas.renderMode;
        var prior = canvas.worldCamera;
        var scale = canvas.scaleFactor;
        float distance = canvas.planeDistance;
        var active = RenderTexture.active;
        var camera = new GameObject("Material slots probe").AddComponent<Camera>();
        camera.enabled = false;
        camera.transform.position = Vector3.back * 100f;
        camera.cullingMask = LayerMask.GetMask("UI", "UI_inventory", "UI_priority");
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = new Color(.12f, .16f, .18f);
        camera.nearClipPlane = .01f;
        camera.farClipPlane = 5f;
        var target = RenderTexture.GetTemporary(1920, 1080, 24);
        var pixels = new Texture2D(715, 745, TextureFormat.RGB24, false);
        try
        {
            camera.targetTexture = target;
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = camera;
            canvas.planeDistance = 1f;
            canvas.scaleFactor = scale * target.width / Screen.width;
            Canvas.ForceUpdateCanvases();
            camera.Render();
            RenderTexture.active = target;
            pixels.ReadPixels(new Rect(0, target.height - pixels.height, pixels.width, pixels.height), 0, 0);
            File.WriteAllBytes(Path.Combine(captures, "Materials.png"), ImageConversion.EncodeToPNG(pixels));
        }
        finally
        {
            canvas.renderMode = mode;
            canvas.worldCamera = prior;
            canvas.planeDistance = distance;
            canvas.scaleFactor = scale;
            RenderTexture.active = active;
            camera.targetTexture = null;
            RenderTexture.ReleaseTemporary(target);
            Destroy(pixels);
            Destroy(camera.gameObject);
        }
    }

    private static IEnumerator Test()
    {
        var player = Player.m_localPlayer;
        // The scenario outlasts spawn protection. Keep roaming enemies from
        // killing the test player or attacking the chest during settlement.
        player.SetGhostMode(true);
        player.SetGodMode(true);
        if (player.NoCostCheat()) throw new Exception("Construction tests require normal costs.");
        var target = player.transform.position + Vector3.forward * 2.5f;
        target.y = ZoneSystem.instance.GetGroundHeight(target);
        var known = (HashSet<string>)AccessTools.Field(typeof(Player), "m_knownMaterial").GetValue(player);
        known.Add("$item_wood");
        known.Add("$item_roundlog");
        var bench = Instantiate(ZNetScene.instance.GetPrefab("piece_workbench"), target + Vector3.right * 3, Quaternion.identity);
        var station = bench.GetComponentInChildren<CraftingStation>();
        ((Dictionary<string, int>)AccessTools.Field(typeof(Player), "m_knownStations").GetValue(player))[station.m_name] = 1;
        yield return new WaitForSeconds(1f);
        var type = AccessTools.TypeByName("Homestead.ZoneBlueprintPlanAnchor");
        var adjacent = target + Vector3.right * 2;
        adjacent.y = Mathf.Max(target.y, ZoneSystem.instance.GetGroundHeight(adjacent));
        var file = AccessTools.Method(AccessTools.TypeByName("Homestead.ZoneBlueprintFileFormat"), "Deserialize")
            .Invoke(null, new object[] { "#Name:" + Name + "\n#Pieces\nwood_floor;Building;0;0;0;0;0;0;1;\"\";1;1;1\n" +
                Row("wood_floor", 2, adjacent.y - target.y), Name });
        var place = AccessTools.Method(AccessTools.TypeByName("Homestead.ZoneBlueprintPlanRpc"), "RequestPlace");
        var chestPos = player.transform.position + Vector3.right;
        var wholePos = player.transform.position - Vector3.right;
        chestPos.y = ZoneSystem.instance.GetGroundHeight(chestPos);
        wholePos.y = ZoneSystem.instance.GetGroundHeight(wholePos);
        Container At(Vector3 pos) => FindObjectsByType<Container>(FindObjectsSortMode.None)
            .SingleOrDefault(c => Vector3.Distance(c.transform.position, pos) < .15f && c.GetComponent(type));
        place.Invoke(null, new object[] { Name, file, target, Quaternion.identity, chestPos, Quaternion.identity });
        float deadline = Time.realtimeSinceStartup + 15f;
        while (!At(chestPos) && Time.realtimeSinceStartup < deadline) yield return null;
        var chest = At(chestPos);
        if (!chest) throw new Exception("No staged chest");
        var zdo = chest.GetComponent<ZNetView>().GetZDO();
        if (zdo.GetBool("hs_plan_progressive", out _) || zdo.GetLong(ZDOVars.s_creator) != player.GetPlayerID())
            throw new Exception("Unexpected mode or incorrect creator on a new chest");
        string Hover(Container box) => (string)AccessTools.Method(type, "GetPlanHoverText").Invoke(box.GetComponent(type), null);
        string LabelFor(string key) => (string)AccessTools.Method(AccessTools.TypeByName("Homestead.HomesteadLocalization"),
            "Text", new[] { typeof(string) }).Invoke(null, new object[] { key });
        void CheckHover(Container box, string balance, string progress, bool finish)
        {
            string hover = Hover(box);
            if (!hover.Contains(balance) || !hover.Contains(progress) ||
                !hover.Contains(LabelFor("hs_blueprint_open_materials")) ||
                hover.Contains(LabelFor("hs_blueprint_progress_confirm")) == finish ||
                hover.Contains(LabelFor("hs_blueprint_finish_remaining")) != finish ||
                hover.Contains(LabelFor("hs_blueprint_finish_warning")) != finish)
                throw new Exception($"Unexpected hover ({balance}, {progress}, finish={finish}): {hover}");
        }
        // Two unsupported floors must wait for a funded manual finish.
        var wholeTarget = target + Vector3.left * 4f + Vector3.up * 10f;
        place.Invoke(null, new object[] { Name, file, wholeTarget, Quaternion.identity, wholePos, Quaternion.identity });
        deadline = Time.realtimeSinceStartup + 15f;
        while (!At(wholePos) && Time.realtimeSinceStartup < deadline) yield return null;
        var whole = At(wholePos);
        if (!whole) throw new Exception("Missing second remote chest");
        // A remote chest can arrive before its plan file.
        deadline = Time.realtimeSinceStartup + 10f;
        while (whole && Time.realtimeSinceStartup < deadline && Hover(whole).Contains(LabelFor("hs_blueprint_chest_data_missing")))
            yield return new WaitForSeconds(.1f);
        CheckHover(whole, "0/4", "0/2", false);
        yield return new WaitForSeconds(1f);
        var bag = player.GetInventory();
        // Put the real workbench's range boundary halfway between the actor and the chest.
        void CoverOnly(Container box, bool coverChest)
        {
            var actor = player.transform.position;
            var center = box.transform.position;
            var axis = Vector3.ProjectOnPlane(center - actor, Vector3.up).normalized;
            var edge = (center + actor) * .5f + axis * (coverChest ? 1 : -1) * station.GetStationBuildRange();
            edge.y = ZoneSystem.instance.GetGroundHeight(edge);
            bench.transform.position += edge - station.transform.position;
            bool Covers(Vector3 p) => CraftingStation.HaveBuildStationInRange(station.m_name, p);
            if (Covers(center) != coverChest || Covers(actor) == coverChest)
                throw new Exception($"Invalid station fixture: actor={actor}, chest={center}, station={edge}");
            _stationProbe = center;
            _stationChecks = 0;
        }
        void CheckStation(string operation)
        {
            if (_stationChecks != 1) throw new Exception($"{operation}: {_stationChecks} station queries at the chest");
            SmokeHost.Log($"PASS {operation}: one workbench check at the chest");
        }
        void Add(int count, string prefab = "Wood")
        {
            var go = ObjectDB.instance.GetItemPrefab(prefab);
            var item = go.GetComponent<ItemDrop>().m_itemData.Clone();
            item.m_dropPrefab = go;
            item.m_stack = count;
            if (!bag.AddItem(item)) throw new Exception("Could not prepare materials");
        }
        IEnumerator Open(Container box)
        {
            // A newly streamed ZDO can change owners just as the open RPC is routed.
            // Retry the ordinary interaction, never force ownership or bypass the GUI.
            float until = Time.realtimeSinceStartup + 10f;
            var z = box.GetComponent<ZNetView>().GetZDO();
            float next = 0;
            while (!box.IsInUse() && Time.realtimeSinceStartup < until)
            {
                if (Time.realtimeSinceStartup >= next && z.GetOwner() != 0)
                {
                    SmokeHost.Log($"Interact owner={z.GetOwner()} local={box.IsOwner()} id={z.m_uid}");
                    box.Interact(player, false, false);
                    next = Time.realtimeSinceStartup + 2f;
                }
                yield return null;
            }
            if (!box.IsInUse() || !box.IsOwner()) throw new Exception("Remote open failed");
        }
        void StackAll() => AccessTools.Method(typeof(InventoryGui), "OnStackAll").Invoke(InventoryGui.instance, null);
        Piece[] Parts() => FindObjectsByType<Piece>(FindObjectsSortMode.None).Where(p => p.GetComponent<ZNetView>() &&
            p.GetComponent<ZNetView>().IsValid() && p.GetComponent<ZNetView>().GetZDO().GetBool("sighsorry.Homestead.blueprint_piece")).ToArray();
        Add(2);
        Confirm(whole, player);
        yield return new WaitForSeconds(2f);
        if (!whole || whole.GetComponent<ZNetView>().GetZDO().GetInt("hs_plan_material_$item_wood") != 2 || Parts().Length != 0)
            throw new Exception("An underfunded shortcut built unsupported pieces");
        CheckHover(whole, "2/4", "0/2", false);
        SmokeHost.Log("PASS partial shortcut only deposited wood for unsupported floors");
        Add(3);
        yield return Open(chest);
        if (bag.CountItems("$item_wood") != 3 || zdo.GetInt("hs_plan_material_$item_wood") != 0)
            throw new Exception("Opening the chest automatically collected wood");
        SmokeHost.Log("PASS opening leaves carried materials untouched");
        var board = chest.transform.Find("Bench/Board");
        var slide = (Behaviour)chest.GetComponentInChildren(AccessTools.TypeByName("Homestead.BlueprintChestSlide"), true);
        StackAll();
        Add(1);
        yield return new WaitForSeconds(.6f);
        if (!chest.m_open.activeSelf || chest.m_closed.activeSelf || !board.gameObject.activeInHierarchy ||
            Vector3.Dot(board.up, -chest.transform.forward) < .96f || slide.enabled)
            throw new Exception("The opened drawing board did not settle facing the player");
        if (!chest || zdo.GetInt("hs_plan_material_$item_wood") != 3 || Parts().Length != 0)
            throw new Exception("Built before closing the chest");
        CoverOnly(chest, true);
        InventoryGui.instance.Hide();
        float timeout = Time.realtimeSinceStartup + 15f;
        while (chest && zdo.GetInt("hs_plan_built_count") == 0 && Time.realtimeSinceStartup < timeout) yield return null;
        yield return new WaitForSeconds(1f);
        var parts = Parts();
        if (!chest || !chest.m_closed.activeSelf || chest.m_open.activeSelf || slide.enabled ||
            Vector3.Distance(board.position, chest.m_closed.transform.position) > .001f ||
            Quaternion.Angle(board.rotation, chest.m_closed.transform.rotation) > .1f)
            throw new Exception("The drawing board did not return to the closed rail stop");
        SmokeHost.Log("PASS the inventory opened and closed the drawing board and the animation stopped at rest");
        if (!chest || zdo.GetInt("hs_plan_built_count") != 1 || zdo.GetInt("hs_plan_material_$item_wood") != 1 ||
            parts.Length != 1 || Vector3.Distance(parts[0].transform.position, target) > 0.05f || parts[0].GetCreator() != player.GetPlayerID())
            throw new Exception($"Unexpected remote settlement, parts={parts.Length}, built={zdo.GetInt("hs_plan_built_count")}, wood={zdo.GetInt("hs_plan_material_$item_wood")}");
        if (bag.CountItems("$item_wood") != 1) throw new Exception("Close pulled unoffered wood");
        CheckStation("Closing with only the chest in range");
        SmokeHost.Log("PASS depositing then closing built only the low floor, retained credit and left player inventory alone");
        CheckHover(chest, "3/4", "1/2", false);
        yield return Open(chest);
        yield return new WaitForSeconds(.3f);
        var staged = (List<InventoryElement>)AccessTools.Field(typeof(InventoryGrid), "m_elements").GetValue(InventoryGui.instance.ContainerGrid);
        if (!Traverse.Create(staged[0]).Field("m_amount").Property("text").GetValue<string>().Contains("1/2"))
            throw new Exception("Staged chest did not show only the remaining floor");
        InventoryGui.instance.Hide();
        yield return new WaitForSeconds(.7f);
        if (!chest || zdo.GetInt("hs_plan_built_count") != 1 || bag.CountItems("$item_wood") != 1)
            throw new Exception("Closing without a deposit changed construction or inventory");
        SmokeHost.Log("PASS no deposit on reopen");
        var wear = chest.GetComponent<WearNTear>();
        wear.m_hitEffect.Create(chest.transform.position, Quaternion.identity);
        wear.m_destroyedEffect.Create(chest.transform.position, Quaternion.identity);
        var view = parts[0].GetComponent<ZNetView>();
        view.ClaimOwnership();
        yield return new WaitForSeconds(.4f);
        if (!view.IsOwner()) throw new Exception("Could not own the floor");
        var paid = zdo.GetString("hs_plan_parts");
        ZNetScene.instance.Destroy(parts[0].gameObject);
        yield return new WaitForSeconds(2f);
        if (!chest || Parts().Length != 0 || zdo.GetInt("hs_plan_built_count") != 1 ||
            zdo.GetString("hs_plan_parts") != paid || zdo.GetInt("hs_plan_material_$item_wood") != 1)
            throw new Exception("Remote destruction affected payment or progress");
        SmokeHost.Log("PASS destroying a floor leaves completion and credit unchanged");
        CoverOnly(chest, true);
        Confirm(chest, player);
        timeout = Time.realtimeSinceStartup + 15f;
        while (chest && Time.realtimeSinceStartup < timeout) yield return null;
        yield return new WaitForSeconds(1f);
        parts = Parts();
        if (chest || parts.Length != 1 || Vector3.Distance(parts[0].transform.position, adjacent) > .05f)
            throw new Exception($"Expected only the adjacent floor after confirmation, chest={chest != null}, parts={parts.Length}");
        CheckStation("Staged Alt+E with only the chest in range");
        SmokeHost.Log("PASS Alt+E pulled the last wood and completed only the adjacent floor");
        Add(2);
        yield return Open(whole);
        StackAll();
        InventoryGui.instance.Hide();
        yield return new WaitForSeconds(1f);
        if (!whole || whole.GetComponent<ZNetView>().GetZDO().GetInt("hs_plan_material_$item_wood") != 4)
            throw new Exception("Closing a fully funded chest built unsupported pieces");
        CheckHover(whole, "4/4", "0/2", true);
        SmokeHost.Log("PASS hover switched from partial to finish and warned about collapse");
        var sparePos = wholePos + Vector3.left * 4f;
        sparePos.y = ZoneSystem.instance.GetGroundHeight(sparePos);
        player.PlacePiece(ZNetScene.instance.GetPrefab("piece_workbench").GetComponent<Piece>(), sparePos,
            Quaternion.identity, doAttack: false);
        yield return new WaitForSeconds(1f);
        var spare = CraftingStation.FindClosestStationInRange(station.m_name, sparePos, 2f);
        if (!spare || !whole || whole.GetComponent<ZNetView>().GetZDO().GetInt("hs_plan_material_$item_wood") != 4)
            throw new Exception("Station placement bypassed support");
        ZNetScene.instance.Destroy(spare.GetComponentInParent<Piece>().gameObject);
        yield return new WaitForSeconds(.5f);
        SmokeHost.Log("PASS station placement kept unsupported pieces pending despite full funding");
        CoverOnly(whole, false);
        // Exercise the real camera prefix in one synchronous call, without letting
        // the next frame change tools or move the test camera.
        var activePlayer = AccessTools.Field(AccessTools.TypeByName("Homestead.ZoneBuildCamera"), "_activePlayer");
        var previousPlayer = activePlayer.GetValue(null);
        var camera = GameCamera.instance.transform;
        var cameraPosition = camera.position;
        try
        {
            camera.position = player.transform.position;
            activePlayer.SetValue(null, player);
            var explicitCheck = AccessTools.Method(AccessTools.TypeByName("Homestead.ZoneBuildCameraStationRangePatch"), "CoversPoint");
            if ((bool)explicitCheck.Invoke(null, new object[] { station.m_name, whole.transform.position }) ||
                !CraftingStation.HaveBuildStationInRange(station.m_name, whole.transform.position))
                throw new Exception("Build camera overrode the chest or lost its ordinary station check");
            SmokeHost.Log("PASS camera in range cannot cover a distant chest and still covers ordinary construction");
        }
        finally
        {
            activePlayer.SetValue(null, previousPlayer);
            camera.position = cameraPosition;
            _stationChecks = 0;
        }
        Confirm(whole, player);
        yield return new WaitForSeconds(2f);
        CheckStation("Whole Alt+E with only the player in range");
        if (!whole || whole.GetComponent<ZNetView>().GetZDO().GetInt("hs_plan_material_$item_wood") != 4 ||
            Parts().Any(p => Vector3.Distance(p.transform.position, wholeTarget) < .05f))
            throw new Exception("Out-of-range chest built or lost materials");
        CoverOnly(whole, true);
        Confirm(whole, player);
        timeout = Time.realtimeSinceStartup + 15f;
        while (whole && Time.realtimeSinceStartup < timeout) yield return null;
        yield return new WaitForSeconds(1f);
        parts = Parts();
        if (whole || parts.Count(p => Vector3.Distance(p.transform.position, wholeTarget) < .05f) != 1 ||
            parts.Count(p => Vector3.Distance(p.transform.position, wholeTarget + (adjacent - target)) < .05f) != 1)
            throw new Exception("Fully funded manual finish failed to build both unsupported pieces");
        CheckStation("Full Alt+E after restoring coverage for both floors");
        SmokeHost.Log("PASS full Alt+E finished two unsupported floors only after workbench coverage");

        const string mixed = "pair_upper_first";
        var twoMaterials = AccessTools.Method(AccessTools.TypeByName("Homestead.ZoneBlueprintFileFormat"), "Deserialize")
            .Invoke(null, new object[] { "#Name:" + mixed + "\n#Pieces\n" +
                Row("woodwall", 0, -BoundsOf("woodwall").min.y) +
                Row("wood_pole_log", 0, BoundsOf("woodwall").size.y - BoundsOf("wood_pole_log").min.y), mixed });
        var mixedTarget = target + Vector3.right * 6;
        mixedTarget.y = ZoneSystem.instance.GetGroundHeight(mixedTarget) - .04f;
        place.Invoke(null, new object[] { mixed, twoMaterials, mixedTarget, Quaternion.identity, chestPos, Quaternion.identity });
        deadline = Time.realtimeSinceStartup + 15f;
        while (!At(chestPos) && Time.realtimeSinceStartup < deadline) yield return null;
        var waiting = At(chestPos);
        if (!waiting) throw new Exception("Missing mixed-material chest");
        var state = waiting.GetComponent<ZNetView>().GetZDO();
        yield return new WaitForSeconds(1f);
        Add(1, "RoundLog");
        yield return Open(waiting);
        StackAll();
        InventoryGui.instance.Hide();
        yield return new WaitForSeconds(1f);
        if (!waiting || state.GetInt("hs_plan_built_count") != 0 || state.GetInt("hs_plan_material_$item_roundlog") != 1)
            throw new Exception("Upper material was lost or used too soon");
        SmokeHost.Log("PASS upper material stays deposited while lower band is missing");
        Add(2);
        yield return Open(waiting);
        var grid = (InventoryGrid)AccessTools.Field(typeof(InventoryGui), "m_playerGrid").GetValue(InventoryGui.instance);
        var stack = bag.GetAllItems().Single(i => i.m_shared.m_name == "$item_wood");
        AccessTools.Method(typeof(InventoryGui), "OnSelectedItem").Invoke(InventoryGui.instance,
            new object[] { grid, stack, stack.m_gridPos, InventoryGrid.Modifier.Move });
        CoverOnly(waiting, true);
        InventoryGui.instance.Hide();
        deadline = Time.realtimeSinceStartup + 15f;
        while (waiting && Time.realtimeSinceStartup < deadline) yield return null;
        yield return new WaitForSeconds(1f);
        if (waiting || Parts().Count(p => (p.transform.position - mixedTarget).sqrMagnitude < 14f) != 2)
            throw new Exception("Close failed to complete both bands from stored and new materials");
        CheckStation("Both staged bands on close");
        SmokeHost.Log("PASS closing built both bands from the prior credit and new deposit");
        if (Sounds.Count != 7) throw new Exception("Observed chest sound layers: " + string.Join(", ", Sounds));
        SmokeHost.Log("PASS all seven 3D cues including a single immediate finish impact played through SFX");

        // The first two pieces share a wood budget. The floor needs a workbench,
        // the cooking station does not. A third piece needs a different station.
        const string facilities = "pair_station_access";
        var stonePiece = ZNetScene.instance.GetPrefab("stone_wall_1x1").GetComponent<Piece>();
        var cutter = stonePiece.m_craftingStation;
        var knownStations = (Dictionary<string, int>)AccessTools.Field(typeof(Player), "m_knownStations").GetValue(player);
        knownStations[cutter.m_name] = 1;
        known.Add("$item_stone");
        int stoneCost = stonePiece.m_resources.Single().GetAmount(0);
        float floorY = -BoundsOf("wood_floor").min.y;
        var facilityTarget = target + Vector3.back * 10f;
        facilityTarget.y = ZoneSystem.instance.GetGroundHeight(facilityTarget);
        float Base(int x) => ZoneSystem.instance.GetGroundHeight(facilityTarget + Vector3.right * x) - facilityTarget.y - .05f;
        var facilityFile = AccessTools.Method(AccessTools.TypeByName("Homestead.ZoneBlueprintFileFormat"), "Deserialize")
            .Invoke(null, new object[] { "#Name:" + facilities + "\n#Pieces\n" +
                Row("wood_floor", 0, floorY) + Row("piece_cookingstation", 3, Base(3) - BoundsOf("piece_cookingstation").min.y) +
                Row("stone_wall_1x1", -3, Base(-3) - BoundsOf("stone_wall_1x1").min.y) +
                Row("wood_floor", -3, Base(-3) + BoundsOf("stone_wall_1x1").size.y + floorY), facilities });
        place.Invoke(null, new object[] { facilities, facilityFile, facilityTarget, Quaternion.identity, chestPos, Quaternion.identity });
        deadline = Time.realtimeSinceStartup + 15f;
        while (!At(chestPos) && Time.realtimeSinceStartup < deadline) yield return null;
        var workshop = At(chestPos);
        if (!workshop) throw new Exception("Missing mixed-station chest");
        var funds = workshop.GetComponent<ZNetView>().GetZDO();
        int BuiltMask() => Convert.FromBase64String(funds.GetString("hs_plan_parts").Split(':')[1])[0];
        yield return new WaitForSeconds(.8f);
        bag.RemoveAll();
        Add(2);
        Add(stoneCost, "Stone");
        yield return Open(workshop);
        StackAll();
        CoverOnly(workshop, false);
        InventoryGui.instance.Hide();
        yield return new WaitForSeconds(2f);
        if (funds.GetInt("hs_plan_built_count") != 1 || BuiltMask() != 0b0010 || _stationChecks != 2 ||
            funds.GetInt("hs_plan_material_$item_wood") != 0 || funds.GetInt("hs_plan_material_$item_stone") != stoneCost ||
            bag.CountItems("$item_stone") != 0 || bag.CountItems("$item_wood") != 0)
            throw new Exception($"Wrong station deferral: built={funds.GetInt("hs_plan_built_count")}, checks={_stationChecks}, stone={funds.GetInt("hs_plan_material_$item_stone")}");
        SmokeHost.Log("PASS two missing stations on close left wood for the cooking station and kept all deposited stone");
        Add(4);
        yield return Open(workshop);
        StackAll();
        CoverOnly(workshop, true);
        InventoryGui.instance.Hide();
        yield return new WaitForSeconds(2f);
        if (!workshop || BuiltMask() != 0b0011 || _stationChecks != 2 || funds.GetInt("hs_plan_material_$item_wood") != 2 ||
            funds.GetInt("hs_plan_material_$item_stone") != stoneCost)
            throw new Exception("Missing stonecutter blocked wood, lost credits or allowed an unsupported upper floor");
        SmokeHost.Log("PASS workbench covered the chest, stone and the unsupported upper floor remained queued");
        Confirm(workshop, player);
        yield return new WaitForSeconds(2f);
        if (!workshop || BuiltMask() != 0b0011 || funds.GetInt("hs_plan_material_$item_wood") != 2 ||
            funds.GetInt("hs_plan_material_$item_stone") != stoneCost)
            throw new Exception("Manual finish bypassed a required stonecutter or changed the balance");
        SmokeHost.Log("PASS full payment without a stonecutter did not force the unsupported floor");
        // Both chests must settle in order, even if the first disappears before
        // the server replies. The second chest only needs the missing stonecutter.
        const string secondName = "pair_station_second";
        var secondFile = AccessTools.Method(AccessTools.TypeByName("Homestead.ZoneBlueprintFileFormat"), "Deserialize")
            .Invoke(null, new object[] { "#Name:" + secondName + "\n#Pieces\n" + Row("stone_wall_1x1", 0, 0), secondName });
        var secondTarget = target + Vector3.left * 9f;
        secondTarget.y = ZoneSystem.instance.GetGroundHeight(secondTarget);
        place.Invoke(null, new object[] { secondName, secondFile, secondTarget, Quaternion.identity, wholePos, Quaternion.identity });
        deadline = Time.realtimeSinceStartup + 15f;
        while (!At(wholePos) && Time.realtimeSinceStartup < deadline) yield return null;
        var second = At(wholePos);
        if (!second) throw new Exception("Missing second station chest");
        yield return new WaitForSeconds(.8f);
        Add(stoneCost, "Stone");
        yield return Open(second);
        StackAll();
        InventoryGui.instance.Hide();
        yield return new WaitForSeconds(1.5f);
        var otherState = second.GetComponent<ZNetView>().GetZDO();
        if (otherState.GetInt("hs_plan_material_$item_stone") != stoneCost || !funds.IsOwner() || !otherState.IsOwner())
            throw new Exception("Second station fixture lost its deposit or local ownership");
        var cutterPos = chestPos + Vector3.right * 4;
        cutterPos.y = ZoneSystem.instance.GetGroundHeight(cutterPos);
        var cutterPrefab = ZNetScene.instance.GetPrefab("piece_stonecutter");
        // Like a streamed-in station, this runs Start without a player placing it.
        var streamed = Instantiate(cutterPrefab, cutterPos + Vector3.forward * 3, Quaternion.identity);
        yield return new WaitForSeconds(1f);
        if (!CraftingStation.HaveBuildStationInRange(cutter.m_name, workshop.transform.position) || !second || !workshop ||
            BuiltMask() != 0b0011 || otherState.GetInt("hs_plan_built_count") != 0)
            throw new Exception("Station initialization alone triggered construction");
        var far = cutterPos + Vector3.right * 40;
        far.y = ZoneSystem.instance.GetGroundHeight(far);
        player.PlacePiece(cutterPrefab.GetComponent<Piece>(), far, Quaternion.identity, doAttack: false);
        yield return new WaitForSeconds(1f);
        if (!second || !workshop || BuiltMask() != 0b0011 || otherState.GetInt("hs_plan_built_count") != 0)
            throw new Exception("A distant placement used the nearby station's range");
        SmokeHost.Log("PASS passive station initialization and a distant placement did not spend either chest");
        ZNetScene.instance.Destroy(streamed);
        yield return new WaitForSeconds(.5f);
        if (CraftingStation.HaveBuildStationInRange(cutter.m_name, workshop.transform.position))
            throw new Exception("Stonecutter fixture still in range");
        // Simulate an intervening open after placement, before the next-frame retry.
        player.PlacePiece(cutterPrefab.GetComponent<Piece>(), cutterPos, Quaternion.identity, doAttack: false);
        workshop.SetInUse(true);
        second.SetInUse(true);
        yield return new WaitForSeconds(1f);
        if (!workshop || !second || BuiltMask() != 0b0011 || otherState.GetInt("hs_plan_built_count") != 0)
            throw new Exception("A queued station retry spent an in-use chest");
        workshop.SetInUse(false);
        second.SetInUse(false);
        var interrupted = CraftingStation.FindClosestStationInRange(cutter.m_name, cutterPos, 2f);
        if (!interrupted) throw new Exception("Missing station after interrupted retry");
        ZNetScene.instance.Destroy(interrupted.GetComponentInParent<Piece>().gameObject);
        yield return new WaitForSeconds(.6f);
        SmokeHost.Log("PASS opening both chests while the station initialized canceled both queued retries");
        Add(5, "Stone");
        player.PlacePiece(cutterPrefab.GetComponent<Piece>(), cutterPos, Quaternion.identity, doAttack: false);
        deadline = Time.realtimeSinceStartup + 12f;
        while ((workshop || second) && Time.realtimeSinceStartup < deadline) yield return null;
        yield return new WaitForSeconds(1f);
        if (workshop || second || Parts().Count(p => (p.transform.position - facilityTarget).sqrMagnitude < 60f) != 4 ||
            Parts().Count(p => Vector3.Distance(p.transform.position, secondTarget) < .05f) != 1 || bag.CountItems("$item_stone") != 5)
            throw new Exception($"Station placement settlement failed: first={(bool)workshop}, second={(bool)second}, stone={bag.CountItems("$item_stone")}");
        SmokeHost.Log("PASS one player-placed stonecutter finished two chests in sequence, without Alt+E, another deposit or inventory pulls");

        // More than two real stacks and a second, fully funded material in the same chest.
        const string bulk = "pair_materials";
        var bulkFile = AccessTools.Method(AccessTools.TypeByName("Homestead.ZoneBlueprintFileFormat"), "Deserialize")
            .Invoke(null, new object[] { "#Name:" + bulk + "\n#Pieces\nwood_pole_log;Building;0;4;0;0;0;0;1;\"\";1;1;1\n" +
                string.Concat(Enumerable.Range(0, 178).Select(i => $"wood_floor;Building;{i%14};0;{i/14};0;0;0;1;\"\";1;1;1\n")), bulk });
        // Keep these inventory fixtures away from the ground across multiple visits.
        place.Invoke(null, new object[] { bulk, bulkFile, target + Vector3.up * 45, Quaternion.identity, chestPos, Quaternion.identity });
        deadline = Time.realtimeSinceStartup + 15f;
        while (!At(chestPos) && Time.realtimeSinceStartup < deadline) yield return null;
        var box = At(chestPos);
        if (!box) throw new Exception("Missing materials chest");
        yield return new WaitForSeconds(.7f);
        var record = box.GetComponent<ZNetView>().GetZDO();
        var gui = InventoryGui.instance;
        var storage = gui.ContainerGrid;
        void Select(InventoryGrid g, Vector2i p, InventoryGrid.Modifier mod = InventoryGrid.Modifier.Select)
            => g.m_onSelected(g, g.GetInventory().GetItemAt(p.x, p.y), p, mod);
        void Action(string method) => AccessTools.Method(typeof(InventoryGui), method).Invoke(gui, null);
        void Check(int credit, int carried)
        {
            int found = record.GetInt("hs_plan_material_$item_wood");
            int count = bag.CountItems("$item_wood");
            if (found != credit || count != carried || box.GetInventory().NrOfItems() != 0 ||
                bag.GetAllItems().Any(i => i.m_stack > i.m_shared.m_maxStackSize || i.m_stack < 1))
                throw new Exception($"Wood {found}/{count}, expected {credit}/{carried}, physical={box.GetInventory().NrOfItems()}");
        }
        bag.RemoveAll();
        Add(50); Add(50); Add(23); Add(1, "RoundLog");
        yield return Open(box);
        yield return new WaitForSeconds(.5f);
        var cells = (List<InventoryElement>)AccessTools.Field(typeof(InventoryGrid), "m_elements").GetValue(storage);
        string Label(int index) => Traverse.Create(cells[index]).Field("m_amount").Property("text").GetValue<string>();
        if (!Label(0).Contains("0/356") || !Label(1).Contains("0/1"))
            throw new Exception("Expected the largest shortage first");
        var wood = new Vector2i(0, 0);
        Select(grid, bag.GetAllItems().First().m_gridPos);
        Select(storage, wood);
        Check(50, 73);
        StackAll();
        yield return new WaitForSeconds(.4f);
        Check(123, 0);
        if (!Label(0).Contains("123/356") || !Label(1).Contains("1/1"))
            throw new Exception("Grid labels: " + Label(0) + ", " + Label(1));
        var tooltip = Traverse.Create(cells[0]).Field("m_tooltip").Field("m_text").GetValue<string>();
        if (!tooltip.Contains("233") || !tooltip.Contains("123") || !tooltip.Contains("356"))
            throw new Exception("Material tooltip: " + tooltip);
        CaptureInventory(storage.GetComponentInParent<Canvas>().rootCanvas);
        SmokeHost.Log("PASS empty, partial and full material slots after drag and Stack All");
        Select(storage, wood);
        var drag = (ItemDrop.ItemData)AccessTools.Field(typeof(InventoryGui), "m_dragItem").GetValue(gui);
        if (drag?.m_stack != 50) throw new Exception("Expected a 50 wood cursor");
        Action("OnDropOutside");
        Check(123, 0);
        Select(storage, wood, InventoryGrid.Modifier.Move);
        Check(73, 50);
        Select(storage, wood);
        gui.Hide();
        yield return new WaitForSeconds(.6f);
        yield return Open(box);
        yield return new WaitForSeconds(.4f);
        Check(73, 50);
        if (!Label(0).Contains("73/356")) throw new Exception("Wrong balance after reopening");
        SmokeHost.Log("PASS reopening leaves withdrawn wood in the player's inventory");
        Select(storage, wood, InventoryGrid.Modifier.Split);
        if (!gui.m_splitDialog.IsActive) throw new Exception("Split dialog missing");
        gui.m_splitDialog.SliderValue = 17;
        Action("OnSplitOk");
        var destination = new Vector2i(6,1);
        Select(grid, destination);
        Check(56, 67);
        if (bag.GetItemAt(6,1)?.m_stack != 17) throw new Exception("Wrong split destination");
        Select(storage, wood);
        Select(grid, destination);
        Check(23, 100);
        SmokeHost.Log("PASS cancel, quick move, split into chosen slot and partial merge");
        Select(grid, destination, InventoryGrid.Modifier.Split);
        gui.m_splitDialog.SliderValue = 9;
        Action("OnSplitOk");
        Select(storage, wood);
        Check(32, 91);
        StackAll();
        Check(123, 0);
        Add(48);
        for (int i = 1; i < bag.GetWidth()*bag.GetHeight(); ++i) Add(50, "Stone");
        Select(storage, wood);
        Select(grid, bag.GetAllItems().First(i => i.m_shared.m_name == "$item_stone").m_gridPos);
        Check(123, 48);
        gui.m_takeAllButton.onClick.Invoke();
        Check(121, 50);
        Action("OnTakeAll");
        Check(121, 50);
        bag.RemoveAll();
        Action("OnTakeAll");
        Action("OnTakeAll");
        Check(0, 121);
        if (record.GetString("hs_plan_refund_payload") != "" || bag.CountItems("$item_roundlog") != 1 ||
            bag.GetAllItems().Count(i => i.m_shared.m_name == "$item_wood") != 3)
            throw new Exception("Inconsistent refund or inventory after Take All");
        SmokeHost.Log("PASS full bag retained the excess, then Take All returned 50+50+21 and a core wood, no refund remaining");

        // Both materials are short by one. Wood wins the tie until the next visit.
        bag.RemoveAll();
        for (int i = 0; i < 7; ++i) Add(50);
        Add(5);
        StackAll();
        Check(355, 0);
        gui.Hide();
        yield return new WaitForSeconds(1f);
        yield return Open(box);
        yield return new WaitForSeconds(.4f);
        if (!Label(0).Contains("355/356") || !Label(1).Contains("0/1"))
            throw new Exception("Expected larger requirement first at equal shortage");
        Add(1);
        StackAll();
        yield return new WaitForSeconds(.4f);
        if (!Label(0).Contains("356/356")) throw new Exception("Deposit moved the open wood slot");
        gui.Hide();
        yield return new WaitForSeconds(1f);
        yield return Open(box);
        yield return new WaitForSeconds(.4f);
        if (!Label(0).Contains("0/1") || !Label(1).Contains("356/356"))
            throw new Exception("Reopening did not move the missing core wood first");
        Select(storage, new Vector2i(1, 0), InventoryGrid.Modifier.Move);
        yield return new WaitForSeconds(.4f);
        Check(306, 50);
        if (!Label(1).Contains("306/356")) throw new Exception("Withdrawal moved the open wood slot");
        Action("OnTakeAll");
        Check(0, 356);
        gui.Hide();
        SmokeHost.Log("PASS material shortage order, required amount tie-break, stable transfers and reopening");

        // A missing core-wood post should not block a floor resting on a different real post.
        // Use the installed game's colliders, including their actual pivot offsets.
        var post = BoundsOf("wood_pole2");
        var log = BoundsOf("wood_pole_log");
        var floor = BoundsOf("wood_floor");
        var site = target + Vector3.forward * 6f;
        var left = site + Vector3.left * 3f;
        site.y = left.y = ZoneSystem.instance.GetGroundHeight(left) - .05f;
        float topY = post.size.y + .02f - floor.min.y;
        var raised = left + Vector3.up * topY;
        var floating = site + Vector3.up * topY;
        const string bridgeName = "pair_supported";
        var bridge = AccessTools.Method(AccessTools.TypeByName("Homestead.ZoneBlueprintFileFormat"), "Deserialize")
            .Invoke(null, new object[] { "#Name:" + bridgeName + "\n#Pieces\n" +
                Row("wood_pole_log", 4, -log.min.y) + Row("wood_pole2", -3, -post.min.y) +
                Row("wood_floor", 0, topY) + Row("wood_floor", -3, topY), bridgeName });
        bag.RemoveAll();
        place.Invoke(null, new object[] { bridgeName, bridge, site, Quaternion.identity, wholePos, Quaternion.identity });
        deadline = Time.realtimeSinceStartup + 15f;
        while (!At(wholePos) && Time.realtimeSinceStartup < deadline) yield return null;
        var stagedBox = At(wholePos);
        if (!stagedBox) throw new Exception("Missing support test chest");
        var progress = stagedBox.GetComponent<ZNetView>().GetZDO();
        bool BuiltAt(Vector3 p) => Parts().Any(piece => Vector3.Distance(piece.transform.position, p) < .05f);
        int Paid() => progress.GetInt("hs_plan_built_count");
        int Credit() => progress.GetInt("hs_plan_material_$item_wood");
        yield return new WaitForSeconds(.8f);
        int postCost = ZNetScene.instance.GetPrefab("wood_pole2").GetComponent<Piece>().m_resources[0].GetAmount(0);
        Add(postCost);
        yield return Open(stagedBox);
        StackAll();
        CoverOnly(stagedBox, true);
        gui.Hide();
        yield return new WaitForSeconds(2f);
        if (Paid() != 1 || Credit() != 0 || !BuiltAt(left - Vector3.up * post.min.y) || BuiltAt(raised) || BuiltAt(floating))
            throw new Exception($"Post-only settlement failed: paid={Paid()}, credit={Credit()}");
        SmokeHost.Log("PASS paid only for the funded post");
        Add(2);
        CoverOnly(stagedBox, false);
        Confirm(stagedBox, player);
        yield return new WaitForSeconds(1.5f);
        if (Paid() != 1 || Credit() != 2) throw new Exception("Upper construction ignored workbench coverage");
        CheckStation("Optional floor outside station range");
        CoverOnly(stagedBox, true);
        Confirm(stagedBox, player);
        yield return new WaitForSeconds(2f);
        if (Paid() != 2 || Credit() != 0 || !BuiltAt(raised) || BuiltAt(floating))
            throw new Exception($"Upper construction on a real post failed: paid={Paid()}, credit={Credit()}, supported={BuiltAt(raised)}, floating={BuiltAt(floating)}");
        SmokeHost.Log("PASS Alt+E skipped the nearer floating floor, built the supported one and spent exactly two wood");
        // A manually placed support is just as valid as a post created by Homestead.
        var basePos = site - Vector3.up * post.min.y;
        var external = Instantiate(ZNetScene.instance.GetPrefab("wood_pole2"), basePos, Quaternion.identity);
        var extState = external.GetComponent<ZNetView>().GetZDO();
        extState.Set(ZDOVars.s_support, 11f);
        yield return new WaitForSeconds(.8f);
        Add(2);
        yield return Open(stagedBox);
        StackAll();
        gui.Hide();
        yield return new WaitForSeconds(1.5f);
        if (Paid() != 2 || Credit() != 2 || BuiltAt(floating)) throw new Exception("Weak post allowed an unsafe floor");
        SmokeHost.Log("PASS insufficient residual support retained both wood");
        extState.Set(ZDOVars.s_support, 80f);
        yield return Open(stagedBox);
        Action("OnTakeAll");
        StackAll();
        gui.Hide();
        yield return new WaitForSeconds(2f);
        if (Paid() != 3 || Credit() != 0 || !BuiltAt(floating) || bag.CountItems("$item_wood") != 0)
            throw new Exception($"Supported build on close failed: paid={Paid()}, credit={Credit()}");
        SmokeHost.Log("PASS closing after redeposit built on an existing third-party post despite the missing low log");

        // These are the seven unmodified #Pieces rows from blueprint_003, including the
        // original anchor offset and face rotations. Do not require a user's save directory.
        const string walls =
            "woodwall;Building;-1.844;0.746;-0.422;0;0.707;0;-0.707;\"\";1;1;1\n" +
            "woodwall;Building;-1.844;2.746;-0.422;0;0.707;0;-0.707;\"\";1;1;1\n" +
            "woodwall;Building;-0.844;4.746;-1.422;0;1;0;0;\"\";1;1;1\n" +
            "woodwall;Building;-0.844;6.746;-1.422;0;1;0;0;\"\";1;1;1\n" +
            "woodwall;Building;-0.844;2.746;0.578;0;0;0;1;\"\";1;1;1\n" +
            "woodwall;Building;0.156;2.746;-0.422;0;0.707;0;0.707;\"\";1;1;1\n" +
            "woodwall;Building;0.156;4.746;-0.422;0;0.707;0;0.707;\"\";1;1;1\n";
        bag.RemoveAll();
        var testChest = player.transform.position + Vector3.back * 1.8f;
        testChest.y = ZoneSystem.instance.GetGroundHeight(testChest);
        bench.transform.position += testChest + Vector3.back * 3f - station.transform.position;
        Container test = null;
        IEnumerator PlaceCase(string name, string rows, Vector3 origin, Quaternion turn)
        {
            var parsed = AccessTools.Method(AccessTools.TypeByName("Homestead.ZoneBlueprintFileFormat"), "Deserialize")
                .Invoke(null, new object[] { "#Name:" + name + "\n#Pieces\n" + rows, name });
            place.Invoke(null, new object[] { name, parsed, origin, turn, testChest, Quaternion.identity });
            float until = Time.realtimeSinceStartup + 12f;
            while (!At(testChest) && Time.realtimeSinceStartup < until) yield return null;
            test = At(testChest);
            if (!test) throw new Exception("No chest for " + name);
            yield return new WaitForSeconds(.8f);
        }
        IEnumerator Deposit(int count)
        {
            while (count > 0)
            {
                Add(Math.Min(count, 50));
                count -= 50;
            }
            yield return Open(test);
            StackAll();
            gui.Hide();
            yield return new WaitForSeconds(2f);
        }
        // Do not count a ZDO that is only surviving vanilla's initial 30 s grace period.
        IEnumerator Settle(Piece[] built, int? passes = null)
        {
            foreach (var p in built) p.GetComponent<ZNetView>().ClaimOwnership();
            yield return new WaitForSeconds(.6f);
            Physics.SyncTransforms();
            var order = built.OrderBy(p => p.transform.position.y).ToArray();
            for (int i = 0; i < (passes ?? built.Length + 1); ++i)
                foreach (var p in order)
                {
                    var net = p ? p.GetComponent<ZNetView>() : null;
                    if (!net || !net.IsValid() || !net.IsOwner()) throw new Exception("Lost or unowned support fixture");
                    p.GetComponent<WearNTear>().UpdateWear(Time.time + 60f);
                }
            yield return new WaitForSeconds(.5f);
            foreach (var p in built)
                if (!p || !p.GetComponent<ZNetView>().IsValid() ||
                    !(bool)AccessTools.Method(typeof(WearNTear), "HaveSupport").Invoke(p.GetComponent<WearNTear>(), null))
                    throw new Exception("Paid piece failed vanilla support after settling");
        }
        var basePoint = target + new Vector3(-13, 0, 6);
        basePoint.y = ZoneSystem.instance.GetGroundHeight(basePoint) + .20f;
        var origin003 = basePoint + new Vector3(1.844f, 0, .422f);
        Piece[] WallsAt(Vector3 center, float radius) => Parts().Where(p =>
            Utils.GetPrefabName(p.gameObject) == "woodwall" &&
            Vector3.ProjectOnPlane(p.transform.position - center, Vector3.up).magnitude < radius).ToArray();
        yield return PlaceCase("blueprint_003", walls, origin003, Quaternion.identity);
        var paid003 = test.GetComponent<ZNetView>().GetZDO();
        yield return Deposit(4);
        var two = WallsAt(basePoint, 4);
        if (two.Length != 2 || !test || paid003.GetInt("hs_plan_built_count") != 2 ||
            paid003.GetInt("hs_plan_material_$item_wood") != 0 ||
            (Convert.FromBase64String(paid003.GetString("hs_plan_parts").Split(':')[1])[0] & 33) != 1 ||
            BuiltAt(origin003 + new Vector3(.156f, 2.746f, -.422f)))
            throw new Exception($"blueprint_003: expected supported pair, got {two.Length}");
        yield return Settle(two);
        SmokeHost.Log("PASS blueprint_003 4 wood: 2 supported walls, no floating opposite wall after vanilla wear");
        yield return Deposit(2);
        if (WallsAt(basePoint, 4).Length != 3) throw new Exception("Next supported wall did not use the third installment");
        yield return Deposit(8);
        var all = WallsAt(basePoint, 4);
        if (test || all.Length != 7) throw new Exception("blueprint_003: incomplete 4+2+8, count=" + all.Length);
        yield return Settle(all);
        SmokeHost.Log("PASS blueprint_003 4+2+8 wood: all 7 walls survived vanilla support updates");

        // The dangling wall is in an earlier 2 m band and cannot reach the
        // post directly. A later, higher wall can carry it at the corner.
        var ledge = target + new Vector3(-4, 0, 17);
        ledge.y = ZoneSystem.instance.GetGroundHeight(ledge + Vector3.right * 2) - .05f;
        var timber = BoundsOf("wood_pole_log_4");
        float wallY = -BoundsOf("woodwall").min.y;
        yield return PlaceCase("hanging_corner",
            Row("woodwall", 0, wallY + timber.size.y - 2f) +
            Row("wood_pole_log_4", 2, -timber.min.y) +
            Row("woodwall", 2, wallY + timber.size.y), ledge, Quaternion.identity);
        Add(2, "RoundLog");
        yield return Deposit(4);
        Piece[] AtSite(Vector3 point) => Parts().Where(p =>
            Vector3.ProjectOnPlane(p.transform.position - point, Vector3.up).magnitude < 3.5f).ToArray();
        var corner = AtSite(ledge);
        if (test || corner.Length != 3 || !BuiltAt(ledge + Vector3.up * (wallY + timber.size.y - 2f)))
            throw new Exception("The upper wall did not release the lower wall in the same deposit: " + corner.Length);
        yield return Settle(corner);
        SmokeHost.Log("PASS 4 m post and higher wall released the lower wall across bands, all 3 survived wear");

        // Center floor is over open air. With only one side floor there is
        // insufficient lateral strength. Add the second, then settle all 9.
        var span = target + new Vector3(-17, 0, -2);
        float Ground(Vector3 p) => ZoneSystem.instance.GetGroundHeight(p);
        span.y = Math.Min(Ground(span + Vector3.left * 2), Ground(span + Vector3.right * 2)) - .05f;
        var stone = BoundsOf("stone_wall_1x1");
        var slab = BoundsOf("stone_floor_2x2");
        var spanRows = new System.Text.StringBuilder();
        for (int i = 0; i < 3; ++i)
            foreach (int x in new[] { -2, 2 }) spanRows.Append(Row("stone_wall_1x1", x, i * stone.size.y - stone.min.y));
        float deck = 3 * stone.size.y - slab.min.y;
        foreach (int x in new[] { 0, -2, 2 }) spanRows.Append(Row("stone_floor_2x2", x, deck));
        yield return PlaceCase("two_supports", spanRows.ToString(), span, Quaternion.identity);
        int floorCost = ZNetScene.instance.GetPrefab("stone_floor_2x2").GetComponent<Piece>().m_resources.Single().GetAmount(0);
        Add(6 * stoneCost + floorCost, "Stone");
        yield return Deposit(0);
        var partialSpan = AtSite(span);
        if (!test || partialSpan.Length != 7 || BuiltAt(span + Vector3.up * deck) ||
            test.GetComponent<ZNetView>().GetZDO().GetInt("hs_plan_material_$item_stone") != 0)
            throw new Exception("Unexpected single-sided span: " + partialSpan.Length);
        yield return Settle(partialSpan);
        Add(2 * floorCost, "Stone");
        yield return Deposit(0);
        var fullSpan = AtSite(span);
        if (test || fullSpan.Length != 9 || !BuiltAt(span + Vector3.up * deck))
            throw new Exception("Unfinished two-sided span: " + fullSpan.Length);
        yield return Settle(fullSpan);
        SmokeHost.Log("PASS stone bridge waited for the opposite side, all 9 survived vanilla wear");

        // The stair is a convex mesh. A bounding box is not a valid donor,
        // and rejecting all non-box shapes would strand this floor.
        var steps = target + new Vector3(-6, 0, -13);
        steps.y = Ground(steps) - .05f;
        var stair = BoundsOf("stone_stair");
        yield return PlaceCase("stair_support", Row("stone_stair", 0, -stair.min.y) +
            Row("wood_floor", 0, stair.size.y - floor.min.y), steps, Quaternion.identity);
        Add(ZNetScene.instance.GetPrefab("stone_stair").GetComponent<Piece>().m_resources.Single().GetAmount(0), "Stone");
        yield return Deposit(2);
        var landing = AtSite(steps);
        if (test || landing.Length != 2) throw new Exception("Missing stair landing: " + landing.Length);
        yield return Settle(landing);
        SmokeHost.Log("PASS a convex stair held the wooden landing after vanilla wear");

        // The owner closes a real chest once. Exercise multiple 128-piece
        // server batches and cross-batch dependencies over the pair connection.
        var field = target + new Vector3(8, 0, -12);
        field.y = Ground(field);
        var columns = new System.Text.StringBuilder();
        for (int x = 0; x < 16; ++x)
        for (int z = 0; z < 8; ++z)
        {
            float baseY = Ground(field + new Vector3(x, 0, -z)) - field.y - post.min.y - .05f;
            for (int level = 3; level >= 0; --level)
                columns.Append(FormattableString.Invariant($"wood_pole2;Building;{x};{baseY + post.size.y * level};{-z};0;0;0;1;\"\";1;1;1\n"));
        }
        yield return PlaceCase("four_batches", columns.ToString(), field, Quaternion.identity);
        yield return Deposit(512 * postCost);
        Piece[] Posts() => Parts().Where(p => Utils.GetPrefabName(p.gameObject) == "wood_pole2" &&
            p.transform.position.x >= field.x - .1f && p.transform.position.z <= field.z + .1f).ToArray();
        deadline = Time.realtimeSinceStartup + 15f;
        while ((test || Posts().Length < 512) && Time.realtimeSinceStartup < deadline) yield return new WaitForSeconds(.25f);
        var paidPosts = Posts();
        if (test || paidPosts.Length != 512 || bag.CountItems("$item_wood") != 0 ||
            paidPosts.Select(p => p.transform.position).Distinct().Count() != 512)
            throw new Exception($"Paid column count {paidPosts.Length}, chest={(bool)test}, wood={bag.CountItems("$item_wood")}");
        yield return Settle(paidPosts, 5);
        SmokeHost.Log("PASS one close built 512 distinct posts in four batches, all survived wear");

        // Tilt-free but rotated in yaw. A 40 m unsupported tower top, a long side
        // span and a disconnected 4-wall loop compete for the same fully funded budget.
        var extreme = target + new Vector3(18, 0, 14);
        extreme.y = ZoneSystem.instance.GetGroundHeight(extreme) - .04f;
        var yaw = Quaternion.Euler(0, 37, 0);
        var rows = new System.Text.StringBuilder();
        for (int i = 0; i < 20; ++i) rows.Append(Row("woodwall", 0, wallY + 2 * i));
        // Put the same-height walls in reverse source order.
        for (int i = 8; i >= 1; --i) rows.Append(Row("woodwall", i*2, wallY + 4));
        rows.Append(Row("woodwall", -10, wallY + 15));
        rows.Append(Row("woodwall", -10, wallY + 15).Replace(";0;0;0;0;1;", ";2;0;0;0;1;"));
        foreach (int x in new[] { -11, -9 })
            rows.Append(FormattableString.Invariant($"woodwall;Building;{x};{wallY + 15};1;0;0.707;0;0.707;\"\";1;1;1\n"));
        yield return PlaceCase("tower_and_loop", rows.ToString(), extreme, yaw);
        yield return Deposit(64);
        var towerState = test.GetComponent<ZNetView>().GetZDO();
        var tower = WallsAt(extreme, 17);
        var vertical = WallsAt(extreme, .2f);
        if (vertical.Length != 8 || tower.Length <= 8 || tower.Length >= 16 ||
            tower.Any(p => (Quaternion.Inverse(yaw) * (p.transform.position - extreme)).x < -.2f) ||
            towerState.GetInt("hs_plan_built_count") != tower.Length ||
            towerState.GetInt("hs_plan_material_$item_wood") != 64 - 2 * tower.Length)
            throw new Exception($"Tower/loop: vertical={vertical.Length}, built={tower.Length}, credit={towerState.GetInt("hs_plan_material_$item_wood")}");
        yield return Settle(tower);
        SmokeHost.Log($"PASS 37 degree tower: {vertical.Length}/20 vertical, {tower.Length - vertical.Length}/8 horizontal, 0/4 floating, {64 - 2 * tower.Length} wood held after wear");
        var fundedIds = tower.Select(p => p.GetComponent<ZNetView>().GetZDO().m_uid).ToArray();
        CheckHover(test, "64/64", $"{tower.Length}/32", true);
        Confirm(test, player);
        Confirm(test, player);
        yield return new WaitForSeconds(2f);
        var finished = WallsAt(extreme, 17);
        if (test || finished.Length != 32 || finished.Select(p => p.transform.position).Distinct().Count() != 32 ||
            fundedIds.Except(finished.Select(p => p.GetComponent<ZNetView>().GetZDO().m_uid)).Any() ||
            bag.CountItems("$item_wood") != 0)
            throw new Exception($"Expected 32 unique tower walls with original IDs intact, found {finished.Length}");
        SmokeHost.Log($"PASS repeated Alt+E created only the remaining {32 - tower.Length} walls and preserved {tower.Length} original IDs");

        // All bases float. Then plant one real support under a single independent group.
        testChest = player.transform.position + new Vector3(-1.5f, 0, 1.7f);
        testChest.y = ZoneSystem.instance.GetGroundHeight(testChest);
        var slope = target + new Vector3(-14, 0, -12);
        slope.y = ZoneSystem.instance.GetGroundHeight(slope) - .04f;
        float lift = post.size.y;
        var isolated = Row("woodwall", 0, wallY + lift) + Row("woodwall", 0, wallY + lift + 2) +
            Row("woodwall", -6, wallY + lift + 6);
        yield return PlaceCase("floating_start", isolated, slope, Quaternion.identity);
        yield return Deposit(4);
        var suspended = test.GetComponent<ZNetView>().GetZDO();
        if (suspended.GetInt("hs_plan_built_count") != 0 || suspended.GetInt("hs_plan_material_$item_wood") != 4 ||
            WallsAt(slope, 7).Length != 0) throw new Exception("Floating base was charged");
        Instantiate(ZNetScene.instance.GetPrefab("wood_pole2"), slope - Vector3.up * post.min.y, Quaternion.identity);
        yield return new WaitForSeconds(.7f);
        Confirm(test, player);
        yield return new WaitForSeconds(2f);
        var seated = WallsAt(slope, 7);
        if (seated.Length != 2 || suspended.GetInt("hs_plan_built_count") != 2 ||
            suspended.GetInt("hs_plan_material_$item_wood") != 0) throw new Exception("Support did not release just its own group");
        yield return Settle(seated);
        CheckHover(test, "4/6", "2/3", false);
        // The action shown on keydown must stay partial even if pulling fills the chest.
        Add(2);
        Confirm(test, player);
        yield return new WaitForSeconds(2f);
        if (!test || WallsAt(slope, 7).Length != 2 || suspended.GetInt("hs_plan_material_$item_wood") != 2)
            throw new Exception("Automatic pull escalated a partial action into an unsupported finish");
        CheckHover(test, "6/6", "2/3", true);
        Confirm(test, player);
        yield return new WaitForSeconds(2f);
        if (test || WallsAt(slope, 7).Length != 3 || bag.CountItems("$item_wood") != 0)
            throw new Exception("Fully paid manual finish failed to release the isolated wall");
        SmokeHost.Log("PASS pull on partial shortcut retained both wood, next explicit finish built one isolated wall");

        // Fully below the terrain mesh. No fake ground contact and no direct support.
        var buried = target + new Vector3(4, 0, -9);
        buried.y = ZoneSystem.instance.GetGroundHeight(buried) - 10f;
        yield return PlaceCase("buried_wall", Row("woodwall", 0, 0), buried, Quaternion.identity);
        yield return Deposit(2);
        if (!test || BuiltAt(buried)) throw new Exception("Auto-built a buried, unsupported wall");
        CheckHover(test, "2/2", "0/1", true);
        Confirm(test, player);
        deadline = Time.realtimeSinceStartup + 8f;
        while ((test || !BuiltAt(buried)) && Time.realtimeSinceStartup < deadline)
            yield return new WaitForSeconds(.1f);
        if (test || !BuiltAt(buried))
            throw new Exception("Manual finish did not produce the buried wall: " + (test ? Hover(test) : "chest removed"));
        var underground = Parts().Single(p => Vector3.Distance(p.transform.position, buried) < .05f);
        underground.GetComponent<ZNetView>().ClaimOwnership();
        yield return new WaitForSeconds(.6f);
        if (!underground.GetComponent<ZNetView>().IsOwner()) throw new Exception("Not the owner of the buried wall");
        Physics.SyncTransforms();
        underground.GetComponent<WearNTear>().UpdateWear(Time.time + 60f);
        yield return new WaitForSeconds(1f);
        if (BuiltAt(buried)) throw new Exception("Isolated buried wall survived vanilla support update");
        SmokeHost.Log("PASS 10 m buried wall waited on close, appeared on Alt+E and collapsed on vanilla wear");

        // Choose real terrain with a height difference of at least two bands.
        // The physically lowest wall hangs above the downhill side. The uphill
        // 4 m pole can carry a wall across bands, but the scale in the file
        // must not turn the vanilla non-scaling pole into an 8 m support.
        var land = new List<Vector3>();
        for (int x = -32; x <= 32; x += 4)
        for (int z = -32; z <= 32; z += 4)
        {
            if (Math.Abs(x) < 22 && Math.Abs(z) < 22) continue;
            var point = target + new Vector3(x, 0, z);
            point.y = ZoneSystem.instance.GetGroundHeight(point);
            land.Add(point);
        }
        var high = land.OrderByDescending(p => p.y).First();
        var low = land.Where(p => Vector3.ProjectOnPlane(p - high, Vector3.up).magnitude > 8f).OrderBy(p => p.y).First();
        if (high.y - low.y < 4f) throw new Exception("Test world has no usable slope");
        var pole = BoundsOf("wood_pole_log_4");
        string hillside = FormattableString.Invariant($"woodwall;Building;{low.x-high.x};{wallY - 2.05f};{low.z-high.z};0;0;0;1;\"\";1;1;1\n") +
            Row("wood_pole_log_4", 0, -pole.min.y).Replace(";1;1;1\n", ";1;2;1\n") +
            Row("woodwall", 0, pole.size.y + .025f + wallY) + Row("woodwall", 0, pole.size.y + 2.7f + wallY);
        testChest = player.transform.position + new Vector3(1.5f, 0, 1.7f);
        testChest.y = ZoneSystem.instance.GetGroundHeight(testChest);
        yield return PlaceCase("uphill_foundation", hillside, high - Vector3.up * .05f, Quaternion.identity);
        Add(2, "RoundLog");
        yield return Deposit(6);
        var incline = test.GetComponent<ZNetView>().GetZDO();
        var uphill = Parts().Where(p => Vector3.ProjectOnPlane(p.transform.position - high, Vector3.up).magnitude < 1f).ToArray();
        if (uphill.Length != 2 || WallsAt(low, 2).Length != 0 || incline.GetInt("hs_plan_built_count") != 2 ||
            incline.GetInt("hs_plan_material_$item_wood") != 4 || incline.GetInt("hs_plan_material_$item_roundlog") != 0 ||
            Convert.FromBase64String(incline.GetString("hs_plan_parts").Split(':')[1])[0] != 6)
            throw new Exception($"Slope settlement: uphill={uphill.Length}, paid={incline.GetInt("hs_plan_built_count")}, wood={incline.GetInt("hs_plan_material_$item_wood")}");
        yield return Settle(uphill);
        SmokeHost.Log($"PASS {high.y-low.y:F2} m slope: unsupported bottom skipped, 4 m pole and wall built across bands, no false scale support");
    }
}
