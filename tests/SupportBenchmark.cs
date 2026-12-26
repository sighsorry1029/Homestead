// Opt-in GameTest profiling. Run with -Mode Server for repeatable ground masks,
// -Mode Client for live Physics queries. Only the two named files in the optional
// HOMESTEAD_BENCH_BLUEPRINTS directory are opened (read-only).
// Optional: on a subsequent Server run, point HOMESTEAD_BENCH_REPLAY at
// that Client world.log to replay the same castle site and contact mask.
// $env:CustomAfterMicrosoftCommonTargets = (Resolve-Path tests/SupportBenchmark.targets).Path
// .\GameTest\Run.ps1 -Mode Server -Dll (Resolve-Path bin/Debug/Homestead.dll).Path
using BepInEx;
using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace ValheimGameTest;

[BepInPlugin("local.homestead.support.benchmark", "Homestead support benchmark", "1.0.0")]
[BepInDependency("local.valheimtest.smoke")]
public sealed class SupportBenchmark : BaseUnityPlugin
{
    private void Awake() => new Harmony("local.homestead.support.benchmark").Patch(
        AccessTools.Method(typeof(SmokeHost), "Run"),
        postfix: new HarmonyMethod(typeof(SupportBenchmark), nameof(Insert)));

    private static void Insert(ref IEnumerator __result) => __result = Run(__result);

    private static IEnumerator Run(IEnumerator original)
    {
        while (original.MoveNext()) yield return original.Current;
        if (SmokeHost.Pair != null) throw new InvalidOperationException("Use a single player or standalone server.");
        var samples = Environment.GetEnvironmentVariable("HOMESTEAD_BENCH_BLUEPRINTS");
        var origin = SmokeHost.Server ? new Vector3(512, 90, 512) : new Vector3(64, 0, 204);
        if (!SmokeHost.Server) origin.y = ZoneSystem.instance.GetGroundHeight(origin);
        var state = ZDOMan.instance.CreateNewZDO(new Vector3(800, 90, 800), 0);
        try
        {
            SmokeHost.Log($"SUPPORT TEST world={ZNet.World.m_seedName} origin={origin} survey={!SmokeHost.Server}");
            string Grid(string prefab, int nx, int nz, int ny, float dx, float dz, float dy)
            {
                var text = new StringBuilder("#Name:bench\n#Pieces\n");
                for (int y = 0; y < ny; ++y)
                for (int z = 0; z < nz; ++z)
                for (int x = 0; x < nx; ++x)
                {
                    var p = new Vector3(x * dx, 0, (z - nz / 2) * dz);
                    float h = SmokeHost.Server ? 0 : ZoneSystem.instance.GetGroundHeight(origin + p) - origin.y;
                    text.Append(FormattableString.Invariant($"{prefab};Building;{p.x};{h + y * dy};{p.z};0;0;0;1;\"\";1;1;1\n"));
                }
                return text.ToString();
            }
            if (!string.IsNullOrWhiteSpace(samples))
                Measure("walls003", File.ReadAllText(Path.Combine(samples, "blueprint_003.blueprint")), state,
                    origin + Vector3.up * .2f, (i, p) => i == 0);
            Measure("posts1000", Grid("wood_pole2", 25, 10, 4, 2, 2, 2), state, origin, (i, p) => i < 250);
            Measure("dense1024", Grid("stone_floor_2x2", 16, 16, 4, 2, 2, 1), state, origin, (i, p) => i < 256);
            if (SmokeHost.Server)
            {
                Measure("reverse1000", Grid("woodiron_beam", 20, 50, 1, 2, 2, 0), state, origin,
                    (i, p) => i % 20 == 19);
                Measure("hanging1000", Grid("woodwall", 25, 10, 4, 3, 3, 2), state, origin, (i, p) => i >= 750);
                Measure("floating1000", Grid("woodwall", 25, 10, 4, 3, 3, 2), state, origin, (i, p) => false);
            }
            if (!string.IsNullOrWhiteSpace(samples))
            {
                string castle = File.ReadAllText(Path.Combine(samples, "PuP_Nortthen_castle.blueprint"));
                Measure("castle", castle, state, origin + Vector3.back * 40f, (i, p) => p.y <= 2f);
                if (SmokeHost.Server)
                {
                    Measure("castleHighGround", castle, state, origin + Vector3.back * 40f, (i, p) => p.y <= 12f);
                    var client = Environment.GetEnvironmentVariable("HOMESTEAD_BENCH_REPLAY");
                    if (!string.IsNullOrWhiteSpace(client))
                    {
                        var row = File.ReadLines(client).Single(line => line.StartsWith("CASTLE_MASK ")).Split(' ');
                        if (row[2] != "0") throw new Exception("A different world cannot reproduce live support IDs");
                        var pos = new Vector3(64, float.Parse(row[1], CultureInfo.InvariantCulture), 164);
                        byte[] bits = Convert.FromBase64String(row[3]);
                        SmokeHost.Log($"Replaying terrain from {Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(client)))}");
                        Measure("castleReplay", castle, state, pos, (i, p) => (bits[i / 8] & (1 << (i % 8))) != 0);
                    }
                }
            }
        }
        finally { ZDOMan.instance.DestroyZDO(state); }
        yield return null;
    }

    // Time the unmodified client/server selector without file I/O, prefab lookup
    // during deserialization, permission round-trips, zone checks or ZDO spawning.
    // Consume iterator pauses immediately, so waiting time between frames is excluded.
    private static void Measure(string name, string text, ZDO state, Vector3 origin, Func<int, Vector3, bool> grounded)
    {
        var format = AccessTools.TypeByName("Homestead.ZoneBlueprintFileFormat");
        var file = AccessTools.Method(format, "Deserialize").Invoke(null, new object[] { text, name });
        var commands = AccessTools.TypeByName("Homestead.ZoneBlueprintCommands");
        var plan = AccessTools.Method(commands, "CreateLoadPlanForBlueprint").Invoke(null, new[] { file, origin, Quaternion.identity });
        var positions = (List<Vector3>)AccessTools.Property(plan.GetType(), "Positions").GetValue(plan);
        var costs = (IEnumerable)AccessTools.Method(commands, "CollectRequirements", new[] { plan.GetType() }).Invoke(null, new[] { plan });
        foreach (var cost in costs)
        {
            var item = (string)AccessTools.Property(cost.GetType(), "ItemName").GetValue(cost);
            state.Set("hs_plan_material_" + item, 10000000);
        }
        var terrain = new byte[(positions.Count + 7) / 8];
        if (SmokeHost.Server)
            for (int i = 0; i < positions.Count; ++i)
                if (grounded(i, positions[i] - origin)) terrain[i >> 3] |= (byte)(1 << (i & 7));
        var anchor = AccessTools.TypeByName("Homestead.ZoneBlueprintPlanAnchor");
        var select = AccessTools.Method(anchor, "SelectPieces");
        var stage = AccessTools.Inner(anchor, "StageSelection");
        var survey = AccessTools.Inner(AccessTools.TypeByName("Homestead.BlueprintPieceSupport"), "Survey");
        var ctor = AccessTools.Constructor(survey, new[] { typeof(byte[]) });
        var ready = AccessTools.Field(stage, "Ready");
        var complete = new HashSet<int>();
        // Unity Mono can stub GetAllocatedBytesForCurrentThread to zero. Use the
        // median change in total managed heap usage between GC cycles as a proxy.
        int repeats = positions.Count < 32 ? 100 : 1;
        const int samples = 25;
        long[] micros = new long[samples];
        long[] longest = new long[samples];
        int[] steps = new int[samples];
        var growth = new List<long>(samples);
        int built = -1;
        for (int run = -4; run < samples; ++run)
        {
            long elapsed = 0, peaks = 0;
            int segments = 0;
            int generation = GC.CollectionCount(0);
            long startBytes = GC.GetTotalMemory(false);
            for (int k = 0; k < repeats; ++k)
            {
                var selection = Activator.CreateInstance(stage, true);
                var scan = ctor.Invoke(new object[] { terrain.Clone() });
                var args = new object[] { plan, complete, state, origin, null, scan, selection, !SmokeHost.Server };
                long start = Stopwatch.GetTimestamp(), slice = start, peak = 0;
                foreach (var _ in (IEnumerable)select.Invoke(null, args))
                {
                    long now = Stopwatch.GetTimestamp();
                    peak = Math.Max(peak, now - slice);
                    slice = now;
                    ++segments;
                }
                long end = Stopwatch.GetTimestamp();
                ++segments;
                peaks += Math.Max(peak, end - slice);
                elapsed += end - start;
                if (!SmokeHost.Server && name == "castle" && run == -4)
                {
                    var bits = (byte[])AccessTools.Field(survey, "Terrain").GetValue(scan);
                    int live = ((IDictionary)AccessTools.Field(survey, "Neighbors").GetValue(scan)).Count;
                    SmokeHost.Log(FormattableString.Invariant($"CASTLE_MASK {origin.y:R} {live} {Convert.ToBase64String(bits)}"));
                }
                int n = ((IList)ready.GetValue(selection)).Count;
                if (built != -1 && n != built) throw new Exception($"Unstable result: {name} {built} -> {n}");
                built = n;
            }
            if (run < 0) continue;
            micros[run] = (long)Math.Round(1e6 * elapsed / Stopwatch.Frequency / repeats);
            longest[run] = (long)Math.Round(1e6 * peaks / Stopwatch.Frequency / repeats);
            steps[run] = segments / repeats;
            long change = GC.GetTotalMemory(false) - startBytes;
            if (generation == GC.CollectionCount(0) && change > 0) growth.Add(change / repeats);
        }
        growth.Sort();
        SmokeHost.Log($"BENCH {name} n={positions.Count} built={built} us={string.Join(",", micros)} heapDelta={(growth.Count < 5 ? -1 : growth[growth.Count/2])} valid={growth.Count}");
        SmokeHost.Log($"SLICES {name} peakUs={string.Join(",", longest)} steps={string.Join(",", steps)}");
    }
}
