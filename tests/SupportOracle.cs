// ConstructionPair's isolated server test. Run real, uncached WearNTear.UpdateSupport
// on a fresh receiver for each case, before any automatic wear tick can change a donor.
using HarmonyLib;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace ValheimGameTest;

internal static class SupportOracle
{
    private static readonly Type Probe = AccessTools.TypeByName("Homestead.BlueprintPieceSupport");
    private static readonly Type Entry = AccessTools.Inner(AccessTools.TypeByName("Homestead.ZoneBlueprintCommands"), "BlueprintLoadEntry");
    private static readonly Type Survey = AccessTools.Inner(Probe, "Survey");
    private static readonly Type Wear = typeof(WearNTear);

    internal static void Run()
    {
        int tested = 0, failures = 0, supported = 0, missed = 0, unsafeCount = 0;
        float maxError = 0;
        void Compare(string name, string receiver, Quaternion rotation,
            params (string Name, Vector3 Position, Quaternion Rotation, float Support)[] donors)
        {
            var origin = new Vector3(100 + tested % 16 * 8, 300, 100 + tested / 16 * 8);
            using var probe = (IDisposable)Activator.CreateInstance(Probe, true);
            var survey = Activator.CreateInstance(Survey, new object[] { new byte[1] });
            var neighbors = (Dictionary<ZDOID, bool>)AccessTools.Field(Survey, "Neighbors").GetValue(survey);
            var objects = new List<GameObject>();
            var prefab = ZNetScene.instance.GetPrefab(receiver);
            var piece = UnityEngine.Object.Instantiate(prefab, origin, rotation);
            objects.Add(piece);
            var wear = piece.GetComponent<WearNTear>();
            foreach (var donor in donors)
            {
                var block = UnityEngine.Object.Instantiate(ZNetScene.instance.GetPrefab(donor.Name),
                    origin + donor.Position, donor.Rotation);
                objects.Add(block);
                var zdo = block.GetComponent<ZNetView>().GetZDO();
                zdo.Set(ZDOVars.s_support, donor.Support);
                AccessTools.Field(Wear, "m_support").SetValue(block.GetComponent<WearNTear>(), donor.Support);
                neighbors.Add(zdo.m_uid, false);
            }
            Physics.SyncTransforms();
            AccessTools.Method(Wear, "UpdateSupport").Invoke(wear, null);
            float vanilla = (float)AccessTools.Method(Wear, "GetSupport").Invoke(wear, null);
            bool survives = (bool)AccessTools.Method(Wear, "HaveSupport").Invoke(wear, null);
            object Call(string method, params object[] args) => AccessTools.Method(Probe, method).Invoke(probe, args);
            var entry = Activator.CreateInstance(Entry, new object[] { null, prefab, origin, rotation, prefab.transform.localScale });
            var body = Call("Candidate", entry, Call("Describe", prefab), prefab.transform.localScale);
            Call("LoadNeighbors", survey);
            bool accepted = body != null && (bool)Call("TryConnect", body, 0);
            float value = accepted ? (float)AccessTools.Field(body.GetType(), "Strength").GetValue(body) : 0;
            if (accepted && name.StartsWith("mesh"))
            {
                foreach (var c in piece.GetComponentsInChildren<Collider>()) c.enabled = false;
                var observed = Activator.CreateInstance(Survey, new object[] { new byte[1] });
                Call("Inspect", body, 0, observed);
                var ids = (Dictionary<ZDOID, bool>)AccessTools.Field(Survey, "Neighbors").GetValue(observed);
                if (!new HashSet<ZDOID>(ids.Keys).SetEquals(neighbors.Keys))
                    throw new Exception("Survey missed the supporting mesh for " + name);
            }
            ++tested;
            if (survives) ++supported;
            if (!accepted && survives) ++missed;
            if (accepted && !survives) ++unsafeCount;
            if (survives && accepted) maxError = Math.Max(maxError, Math.Abs(vanilla - value));
            if (name.StartsWith("angle")) SmokeHost.Log($"{name}: vanilla={vanilla} plan={value}");
            if (survives != accepted || (accepted && Math.Abs(vanilla - value) > .01f))
            {
                ++failures;
                if (failures <= 10) SmokeHost.Log($"Mismatch {name}: vanilla {vanilla} ({survives}), plan {value} ({accepted})");
            }
            foreach (var item in objects) ZNetScene.instance.Destroy(item);
        }

        var zero = Quaternion.identity;
        var left = ("stone_wall_1x1", Vector3.left * 1.4f, zero, 600f);
        var right = ("stone_wall_1x1", Vector3.right * 1.4f, zero, 800f);
        Compare("unsupported", "stone_floor_2x2", zero);
        Compare("single", "stone_floor_2x2", zero, left);
        Compare("opposing", "stone_floor_2x2", zero, left, right);
        Compare("best pair", "stone_floor_2x2", zero, left, ("stone_wall_1x1", Vector3.right * 1.45f, zero, 200f), right);
        foreach (float height in new[] { .4f, .54f, .56f, .7f })
            Compare($"height {height}", "stone_floor_2x2", zero, left, ("stone_wall_1x1", new Vector3(1.4f, height, 0), zero, 760f));
        foreach (float strength in new[] { 101f, 121f, 124f, 130f, 999f })
            Compare($"minimum {strength}", "stone_floor_2x2", zero, ("stone_wall_1x1", Vector3.left * 1.4f, zero, strength),
                ("stone_wall_1x1", Vector3.right * 1.4f, zero, strength));
        foreach (float angle in new[] { 86f, 95f, 99.5f, 100.5f, 105f, 122f, 150f })
        {
            float delta = (angle - 90f) * Mathf.Deg2Rad;
            Vector3 offset = new(.5f + .9f * Mathf.Sin(delta), 0, .5f + .9f * Mathf.Cos(delta));
            Compare($"angle {angle}", "stone_floor_2x2", zero, left, ("stone_wall_1x1", offset, zero, 800f));
        }
        foreach (float angle in new[] { 0f, 15f, 37f, 90f, 137f })
        {
            var turn = Quaternion.Euler(0, angle, 0);
            Compare($"rotated {angle}", "stone_floor_2x2", turn,
                ("stone_wall_1x1", turn * Vector3.left * 1.4f, turn, 600f),
                ("stone_wall_1x1", turn * Vector3.right * 1.4f, turn, 800f));
            foreach (float gap in new[] { -.12f, .07f, .14f, .16f, .33f })
                Compare($"tilt {angle}/{gap}", "wood_floor", Quaternion.Euler(11, 23, 7),
                    ("woodwall", turn * new Vector3(1.3f + gap, -.45f, .82f), Quaternion.Euler(0, angle, 21), 82f));
            Compare($"offset {angle}", "woodwall", zero, ("wood_pole2", new Vector3(.35f, -1.7f, 0), turn, 75f));
        }
        foreach (string block in new[] { "blackmarble_column_1", "blackmarble_column_2", "stone_stair", "Piece_grausten_pillar_arch_small" })
        {
            foreach (float a in new[] { 0f, 27f, -33f, 90f })
            {
                foreach (float x in new[] { 0f, .65f, 1.2f, 1.75f, 2.45f })
                    Compare($"mesh {block}/{a}/{x}", "wood_floor", Quaternion.Euler(0, 10, 0),
                        (block, new Vector3(x, -.7f, .45f), Quaternion.Euler(0, a, 0), 120f));
                foreach (float x in new[] { 0f, 1f, 2f })
                    Compare($"receiver {block}/{a}/{x}", block, Quaternion.Euler(0, a, 0),
                        ("stone_wall_1x1", new Vector3(x, -.8f, .2f), zero, 850f));
            }
        }
        // Reduced from a large build. A door leaf has a Rigidbody, a barrel's
        // hull is narrower than its rotated local bounds, and the curved arch
        // just misses the fence. None should supply a false second contact.
        var quarterTurn = Quaternion.Euler(0, -90, 0);
        Compare("gate leaf", "stone_fence", quarterTurn,
            ("stone_fence", Vector3.back * 2, quarterTurn, 900f), ("wood_gate", Vector3.forward * 2, quarterTurn, 90f));
        Compare("barrel", "piece_chest_barrel", Quaternion.Euler(0, -34, 0),
            ("stave_beam_4m", new Vector3(.88379f, .140915f, .35547f), quarterTurn, 120f));
        Compare("arch edge", "stone_fence", Quaternion.Euler(0, -157.5f, 0),
            ("Piece_grausten_pillar_arch_small", new Vector3(-.88623f, -.99517f, .47266f), zero, 350f),
            ("iron_wall_1x1", new Vector3(1.46875f, -.99035f, -.67089f), new Quaternion(0, .9255405f, 0, -.3786486f), 390f));
        var rng = new System.Random(2291);
        float RandomFloat(float range) => (float)(2 * rng.NextDouble() - 1) * range;
        Quaternion Turn() => Quaternion.Euler(RandomFloat(30), RandomFloat(180), RandomFloat(30));
        for (int i = 0; i < 250; ++i)
            Compare($"skew {i}", "wood_floor", Turn(), ("woodwall", new Vector3(RandomFloat(2), RandomFloat(1.3f), RandomFloat(2)), Turn(), 82f));
        if (GameObject.Find("Homestead support queries")) throw new Exception("Query collider was left active");
        SmokeHost.Log($"WearNTear reference {tested} cases, {supported} survive, {failures} differences, missed={missed}, unsafe={unsafeCount}, max strength error={maxError}");
        if (failures != 0 || supported < 10 || supported >= tested - 3)
            throw new Exception("Support prediction differs from WearNTear.UpdateSupport or fixture lacks positive/negative cases");
    }
}
