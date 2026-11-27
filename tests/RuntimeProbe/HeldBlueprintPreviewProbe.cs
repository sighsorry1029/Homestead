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
        Material second = new Material(original);
        Material transparent = new Material(original) { renderQueue = 3000 };
        Mesh twoSlots = new Mesh { name = "HeldPreviewTwoSlots", subMeshCount = 2 };
        twoSlots.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward, Vector3.right + Vector3.forward, Vector3.up + Vector3.forward };
        twoSlots.SetTriangles(new[] { 0, 1, 2 }, 0);
        twoSlots.SetTriangles(new[] { 3, 4, 5 }, 1);
        twoSlots.RecalculateNormals();
        synthetic.AddComponent<MeshFilter>().sharedMesh = twoSlots;
        synthetic.AddComponent<MeshRenderer>().sharedMaterials = new[] { original, second };
        GameObject fallback = new GameObject("UnmergedTransparent");
        fallback.transform.SetParent(synthetic.transform, false);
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
            Check(combined.Length >= 3, "held preview combines real floor and both synthetic material slots");
            alpha.BoxedValue = 0f;
            Check(Visible(root).SelectMany(f => f.GetComponent<Renderer>().sharedMaterials).All(m => materials.SelectMany(a => a).Contains(m)),
                "placed-preview alpha zero leaves held source materials unchanged");
            for (int i = 0; i < 3; i++)
            {
                toolType.GetField("_anchor", Any).SetValue(tool, new Vector3(10 + i, 50, 20));
                toolType.GetField("_anchorRotation", Any).SetValue(tool, Quaternion.Euler(0, 90 * (i + 1), 0));
                HammerInvoke(tool, "UpdatePreviewTransform");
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
            Call("ZoneBlueprintStorePreviewTool", "ActivateListing", name, blueprint);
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
