using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    private IEnumerator CheckHeldBlueprintPreview()
    {
        PreparePlacementPlayer();
        Player player = Player.m_localPlayer;
        Type toolType = HammerType("ZoneBlueprintPlacementTool");
        Type previewType = HammerType("ZoneBlueprintPlanPreview");
        ConfigEntryBase merge = (ConfigEntryBase)HammerType("BlueprintConfig").GetField("_planPreviewMeshMerge", Any).GetValue(null);
        ConfigEntryBase alpha = (ConfigEntryBase)HammerType("BlueprintConfig").GetField("_previewGhostAlpha", Any).GetValue(null);
        object oldMerge = merge.BoxedValue, oldAlpha = alpha.BoxedValue;
        FieldInfo rightItem = AccessTools.Field(typeof(Humanoid), "m_rightItem");
        FieldInfo buildPieces = AccessTools.Field(typeof(Player), "m_buildPieces");
        object oldItem = rightItem.GetValue(player), oldPieces = buildPieces.GetValue(player);
        var tool = (MonoBehaviour)toolType.GetField("_instance", Any).GetValue(null);
        bool wasEnabled = tool.enabled;
        var prefabs = (Dictionary<int, GameObject>)AccessTools.Field(typeof(ZNetScene), "m_namedPrefabs").GetValue(ZNetScene.instance);
        string name = "held_preview_probe_" + Guid.NewGuid().ToString("N");
        int prefabHash = name.GetStableHashCode();
        GameObject fixtureParent = new GameObject("HeldPreviewFixturePrefabs");
        fixtureParent.SetActive(false);
        GameObject synthetic = new GameObject(name);
        synthetic.transform.SetParent(fixtureParent.transform, false);
        // Inactive hierarchy prevents gameplay lifecycle callbacks on this test-only prefab.
        Piece floor = ZNetScene.instance.GetPrefab("wood_floor").GetComponent<Piece>();
        synthetic.AddComponent<Piece>().m_resources = floor.m_resources;
        synthetic.AddComponent<WearNTear>();
        Material original = floor.GetComponentsInChildren<MeshRenderer>(true)
            .SelectMany(r => r.sharedMaterials).First(m => m && m.shader.name == "Custom/Piece");
        Material second = new Material(ZNetScene.instance.GetPrefab("stone_fence").GetComponentsInChildren<MeshRenderer>(true)
            .SelectMany(r => r.sharedMaterials).First(m => m && m.shader.name == "Custom/StaticRock"));
        Material transparent = new Material(original) { renderQueue = 3000 };
        Mesh twoSlots = new Mesh { name = "HeldPreviewTwoSlots", subMeshCount = 2 };
        twoSlots.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward, Vector3.right + Vector3.forward, Vector3.up + Vector3.forward };
        twoSlots.SetTriangles(new[] { 0, 1, 2 }, 0);
        twoSlots.SetTriangles(new[] { 3, 4, 5 }, 1);
        twoSlots.RecalculateNormals();
        synthetic.AddComponent<MeshFilter>().sharedMesh = twoSlots;
        MeshRenderer shared = synthetic.AddComponent<MeshRenderer>();
        shared.sharedMaterials = new[] { original, second };
        GameObject low = new GameObject("LowerOnly");
        low.transform.SetParent(synthetic.transform, false);
        low.AddComponent<MeshFilter>().sharedMesh = twoSlots;
        MeshRenderer lower = low.AddComponent<MeshRenderer>();
        lower.sharedMaterials = shared.sharedMaterials;
        synthetic.AddComponent<LODGroup>().SetLODs(new[]
        {
            new LOD(0.5f, new Renderer[] { shared }),
            new LOD(0.01f, new Renderer[] { shared, lower })
        });
        GameObject fallback = new GameObject("UnmergedTransparent");
        fallback.transform.SetParent(low.transform, false);
        fallback.AddComponent<MeshFilter>().sharedMesh = twoSlots;
        fallback.AddComponent<MeshRenderer>().sharedMaterials = new[] { transparent, transparent };
        prefabs.Add(prefabHash, synthetic);
        PieceTable hammerTable = ObjectDB.instance.GetItemPrefab("Hammer").GetComponent<ItemDrop>().m_itemData.m_shared.m_buildPieces;
        hammerTable.m_pieces.Add(synthetic);

        GameObject Root() => (GameObject)toolType.GetField("_previewRoot", Any).GetValue(tool);
        MeshFilter[] Visible(GameObject root) => root.GetComponentsInChildren<MeshFilter>(true)
            .Where(f => f.sharedMesh && f.GetComponent<MeshRenderer>().enabled).ToArray();
        long Indices(GameObject root) => Visible(root).Sum(f => Enumerable.Range(0, f.sharedMesh.subMeshCount)
            .Sum(slot => (long)f.sharedMesh.GetIndexCount(slot)));
        string[] Geometry(GameObject root) => Visible(root).SelectMany(f =>
        {
            Vector3[] vertices = f.sharedMesh.vertices;
            return Enumerable.Range(0, f.sharedMesh.subMeshCount).SelectMany(slot => f.sharedMesh.GetIndices(slot)
                .Select(i => f.transform.TransformPoint(vertices[i])));
        }).Select(v => $"{Mathf.RoundToInt(v.x * 1000)},{Mathf.RoundToInt(v.y * 1000)},{Mathf.RoundToInt(v.z * 1000)}")
            .OrderBy(v => v, StringComparer.Ordinal).ToArray();
        int runtimeErrors = 0;
        Application.LogCallback onError = (message, stack, type) =>
        {
            if (type == LogType.Exception || type == LogType.Error || type == LogType.Assert) runtimeErrors++;
        };
        Application.logMessageReceived += onError;
        try
        {
            // Keep the real placement tool's frame update out of this deterministic rendering fixture.
            tool.enabled = false;
            GameObject hammerPrefab = ObjectDB.instance.GetItemPrefab("Hammer");
            ItemDrop.ItemData hammer = hammerPrefab.GetComponent<ItemDrop>().m_itemData.Clone();
            hammer.m_dropPrefab = hammerPrefab;
            hammer.m_durability = hammer.GetMaxDurability();
            rightItem.SetValue(player, hammer);
            buildPieces.SetValue(player, hammer.m_shared.m_buildPieces);
            AccessTools.Method(typeof(Player), "UpdateAvailablePiecesList").Invoke(player, null);
            string text = "#Name:" + name + "\n#Pieces\n";
            for (int i = 0; i < 16; i++) text += $"wood_floor;Building;{i % 4 * 2};0;{i / 4 * 2};0;0;0;1;\"\";1;1;1\n";
            for (int i = 0; i < 8; i++) text += $"{name};Building;{i};0;10;0;0;0;1;\"\";1;1;1\n";
            object blueprint = Call("ZoneBlueprintFileFormat", "Deserialize", text, name);
            string path = (string)Call("ZoneBlueprintCommands", "GetBlueprintPath", name);
            HammerInvoke(HammerType("ZoneBlueprintFileFormat"), "WriteFile", path, blueprint);
            string otherPath = (string)Call("ZoneBlueprintCommands", "GetBlueprintPath", name + "_other");
            HammerInvoke(HammerType("ZoneBlueprintFileFormat"), "WriteFile", otherPath, blueprint);
            merge.SetSerializedValue("Off");
            Call("ZoneBlueprintPlacementTool", "Activate", player, name);
            GameObject root = Root();
            Check(root && root.GetComponent(previewType), "held blueprint uses the shared preview owner before placing any chest");
            Check(root.transform.childCount == 24, "held fixture includes all real floors and registered multi-slot test pieces");
            Renderer[] sources = root.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled).ToArray();
            Check(lower.enabled && sources.All(r => r.name != "LowerOnly") &&
                sources.Count(r => r.sharedMaterials.Contains(second)) == 8 &&
                sources.Count(r => r.name == "UnmergedTransparent") == 8,
                "held LOD filtering keeps shared and unlisted child renderers without changing the prefab");
            Material[][] materials = sources.Select(r => r.sharedMaterials).ToArray();
            Mesh[] sourceMeshes = Visible(root).Select(f => f.sharedMesh).Distinct().ToArray();
            long originalIndices = Indices(root);
            string[] originalGeometry = Geometry(root);
            int unmerged = Visible(root).Length;
            merge.SetSerializedValue("On");
            int merged = Visible(root).Length;
            Check(merged < unmerged, $"held preview reduces enabled renderers from {unmerged} to {merged}");
            Check(Indices(root) == originalIndices && Geometry(root).SequenceEqual(originalGeometry),
                "held merge preserves every triangle position including both material slots");
            Check(Visible(root).SelectMany(f => f.GetComponent<Renderer>().sharedMaterials)
                    .All(m => materials.SelectMany(a => a).Contains(m)) &&
                sources.Select((r, i) => r.sharedMaterials.SequenceEqual(materials[i])).All(ok => ok),
                "held merge borrows original materials without ghost/dither replacements");
            Check(sources.Where(r => r.name == "UnmergedTransparent").Count(r => r.enabled) == 8,
                "unsupported transparent sources remain individual renderers");
            Check(root.GetComponentsInChildren<Collider>(true).Length == 0 && root.GetComponentsInChildren<ZNetView>(true).Length == 0,
                "held merge introduces no collision or network object");
            Mesh[] combined = Visible(root).Select(f => f.sharedMesh).Except(sourceMeshes).ToArray();
            Check(combined.Length >= 3 && Visible(root).Any(f => combined.Contains(f.sharedMesh) &&
                f.GetComponent<Renderer>().sharedMaterial == second), "held preview combines the Custom/StaticRock slot");
            alpha.BoxedValue = 0f;
            Check(Visible(root).SelectMany(f => f.GetComponent<Renderer>().sharedMaterials).All(m => materials.SelectMany(a => a).Contains(m)),
                "placed-preview alpha zero leaves held source materials unchanged");
            void CheckChest(int i, string change)
            {
                var anchor = new Vector3(10 + i, 50, 20);
                var rotation = Quaternion.Euler(0, i < 2 ? 90 : 180, 0);
                var chestRotation = Quaternion.Euler(0, i < 3 ? 0 : i == 3 ? 33 : 33.02f, 0);
                toolType.GetField("_anchor", Any).SetValue(tool, anchor);
                toolType.GetField("_anchorRotation", Any).SetValue(tool, rotation);
                toolType.GetField("_chestRotation", Any).SetValue(tool, chestRotation);
                HammerInvoke(tool, "UpdatePreviewTransform");
                var chest = (GameObject)toolType.GetField("_chestPreviewRoot", Any).GetValue(tool);
                var expected = (Vector3)HammerInvoke(HammerType("ZoneBlueprintCommands"), "GetPlanChestPosition",
                    blueprint, anchor, rotation, chestRotation);
                if (!chest || (chest.transform.position - expected).sqrMagnitude >= 1e-8f)
                    System.IO.File.AppendAllText(report, $"Held chest {change}: preview={(chest ? chest.transform.position.ToString("F6") : "missing")}, " +
                        $"placement={expected.ToString("F6")} anchor={anchor} tool={tool.transform.position}\n");
                Check(chest && (chest.transform.position - expected).sqrMagnitude < 1e-8f,
                    $"held chest matches placement after {change}");
            }
            CheckChest(0, "first activation");
            prefabs.Remove(prefabHash);
            try { CheckChest(0, "prefab removal"); }
            finally { prefabs.Add(prefabHash, synthetic); }
            CheckChest(0, "prefab registration");
            for (int i = 1; i < 5; i++)
            {
                CheckChest(i, $"translation and independent rotations ({i})");
                yield return null;
            }
            Check(combined.All(mesh => mesh && Visible(root).Any(f => f.sharedMesh == mesh)),
                "held move/rotation across frames reuses the same combined meshes");
            string[] movedGeometry = Geometry(root);
            merge.SetSerializedValue("Off");
            Check(Visible(root).Length == unmerged && Geometry(root).SequenceEqual(movedGeometry) &&
                sources.Select((r, i) => r.enabled && r.sharedMaterials.SequenceEqual(materials[i])).All(ok => ok),
                "live merge Off restores original renderers at the moved and rotated placement");
            yield return null;
            Check(combined.All(mesh => !mesh), "merge Off releases generated meshes after Unity destruction");
            merge.SetSerializedValue("On");
            Check(Visible(root).Length == merged && Geometry(root).SequenceEqual(movedGeometry),
                "live merge On rebuilds in the correct frame after movement");
            combined = Visible(root).Select(f => f.sharedMesh).Except(sourceMeshes).ToArray();
            Call("ZoneBlueprintPlacementTool", "Activate", player, name + "_other");
            yield return null;
            Check(!root && combined.All(mesh => !mesh) && Root() && Visible(Root()).Length == merged,
                "selecting another held blueprint replaces and disposes the previous batch");
            root = Root();
            combined = Visible(root).Select(f => f.sharedMesh).Except(sourceMeshes).ToArray();
            Call("ZoneBlueprintStorePreviewTool", "Activate", name, blueprint);
            yield return null;
            Check(!root && combined.All(mesh => !mesh) && !Root(), "switching held blueprint to Alt listing releases held root and meshes");
            Call("ZoneBlueprintPlacementTool", "Activate", player, name);
            root = Root();
            Check(root && Visible(root).Length == merged && !IsStorePreviewActive(HammerType("ZoneBlueprintStorePreviewTool")),
                "normal selection replaces listing with the merged original-material preview");
            combined = Visible(root).Select(f => f.sharedMesh).Except(sourceMeshes).ToArray();
            Call("ZoneBlueprintPlacementTool", "Deactivate");
            yield return null;
            Check(!root && combined.All(mesh => !mesh) && sourceMeshes.All(mesh => mesh),
                "deactivation destroys owned meshes while preserving borrowed source meshes");
            merge.SetSerializedValue("Off");
            merge.SetSerializedValue("On");
            Check(!Root(), "changing merge after deactivation does not recreate the held visual");
            // The same two-slot rock fixture now spans a world batch and a few individual pieces.
            var worldRoot = new GameObject("PlanRockProbe");
            try
            {
                string rocks = "#Name:" + name + "\n#Pieces\n" + string.Concat(Enumerable.Range(0, 16)
                    .Select(i => $"{name};Building;{i};0;0;0;0;0;1;\"\";1;1;1\n"));
                var file = Call("ZoneBlueprintFileFormat", "Deserialize", rocks, name);
                var plan = HammerInvoke(HammerType("ZoneBlueprintCommands"), "CreateLoadPlan", file, Vector3.zero, Quaternion.identity);
                var entries = plan.GetType().GetProperty("Entries").GetValue(plan);
                var worldPreview = worldRoot.AddComponent(previewType);
                var ready = new HashSet<int>(Enumerable.Range(0, 16));
                HammerInvoke(worldPreview, "Initialize", entries, ready, Color.white, new HashSet<int>());
                Check(Indices(worldRoot) == 16 * 12 && Visible(worldRoot).Count(f => f.name == "HomesteadPlanBatch") == 2 &&
                    Visible(worldRoot).Count(f => f.GetComponent<Renderer>().sharedMaterials.Contains(second)) == 5,
                    "world rock batches retain the unmerged tail and both material slots");
                HammerInvoke(worldPreview, "SetReady", ready, new HashSet<int>(Enumerable.Range(0, 5)));
                Check(Indices(worldRoot) == 11 * 12 && Visible(worldRoot).All(f => f.sharedMesh == twoSlots),
                    "partial construction restores remaining individual rocks below the merge threshold");
            }
            finally { Destroy(worldRoot); }
            Check(runtimeErrors == 0, "held preview checks log no Unity errors or exceptions");
        }
        finally
        {
            Application.logMessageReceived -= onError;
            Call("ZoneBlueprintPlacementTool", "Deactivate");
            Call("ZoneBlueprintStorePreviewTool", "DeactivateActive");
            tool.enabled = wasEnabled;
            rightItem.SetValue(player, oldItem);
            buildPieces.SetValue(player, oldPieces);
            merge.BoxedValue = oldMerge;
            alpha.BoxedValue = oldAlpha;
            hammerTable.m_pieces.Remove(synthetic);
            prefabs.Remove(prefabHash);
            ((Dictionary<string, bool>)HammerType("ZoneBlueprintCommands").GetField("BuildRecipeCache", Any).GetValue(null)).Remove(name);
            Destroy(fixtureParent);
            Destroy(twoSlots);
            Destroy(second);
            Destroy(transparent);
        }
    }
}
