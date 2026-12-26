using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Homestead;

// Owns the combined meshes and individual renderers of one held, plan or store preview.
internal sealed class ZoneBlueprintPlanPreview : MonoBehaviour
{
    private const int MinimumBatchSize = 8;
    private const int MaxVertices = 65534;
    private static readonly int PieceDither = Shader.PropertyToID("_PieceDither");
    private readonly List<Entry> _entries = new();
    private readonly List<Batch> _batches = new();
    private readonly HashSet<Batch> _dirty = new();
    private readonly Dictionary<Material, Material> _ghosts = new();
    private readonly Dictionary<Material, Material> _ditheredGhosts = new();
    // Scratch storage shared by the batches of this preview while rebuilding on the main thread.
    private readonly List<Vector2> _inputOffsets = new();
    private readonly List<Vector2> _vertexOffsets = new();
    private MaterialPropertyBlock? _ditherProperties;
    private Material? _missingSourceGhost;
    private Color _color;
    private bool _meshMergeEnabled;
    private bool _placementPreview;
    private bool _movingStorePreview;
    private bool _watchingMergeSetting;
    internal bool SettingsMatch => _meshMergeEnabled == BlueprintConfig.PlanPreviewMeshMerge;

    internal void Initialize(List<ZoneBlueprintCommands.BlueprintLoadEntry> entries, HashSet<int> ready, Color color, HashSet<int> built)
    {
        _color = color;
        var layouts = new Dictionary<(Vector3Int, Material), List<Batch>>();
        var lods = new ZoneBlueprintVisuals.PreviewLods();
        for (int i = 0; i < entries.Count; i++)
        {
            // Keep the original index without recreating completed meshes on zone reload.
            var load = entries[i];
            CollectEntry(built.Contains(i) ? null : ZoneBlueprintVisuals.CreateEntryVisual(load.Entry, load.Prefab, transform, lods), layouts);
        }

        foreach (Batch batch in _batches) batch.Prepare(hasOriginalPieces: true, hasPendingPieces: true);
        SetReady(ready, built);
    }

    internal static GameObject CreateStorePreview(ZoneBlueprintFile blueprint, string objectName)
        => CreatePreview(blueprint, objectName, placement: false);

    internal static GameObject CreatePlacementPreview(ZoneBlueprintFile blueprint, string objectName)
        => CreatePreview(blueprint, objectName, placement: true);

    private static GameObject CreatePreview(ZoneBlueprintFile blueprint, string objectName, bool placement)
    {
        GameObject root = ZoneBlueprintVisuals.CreateBlueprintVisualRoot(blueprint, objectName);
        var preview = root.AddComponent<ZoneBlueprintPlanPreview>();
        preview._placementPreview = placement;
        preview._movingStorePreview = !placement;
        preview._color = Color.white;
        var layouts = new Dictionary<(Vector3Int, Material), List<Batch>>();
        foreach (Transform child in root.transform)
            preview.CollectEntry(child.gameObject, layouts);
        foreach (Batch batch in preview._batches)
            batch.Prepare(hasOriginalPieces: placement, hasPendingPieces: !placement);
        preview.Refresh(null);
        BlueprintConfig.PlanPreviewMeshMergeChanged += preview.OnMergeChanged;
        preview._watchingMergeSetting = true;
        return root;
    }

    private void OnMergeChanged(object sender, EventArgs args)
    {
        if (!SettingsMatch) Refresh(null);
    }

    private void CollectEntry(GameObject? visual, Dictionary<(Vector3Int, Material), List<Batch>> layouts)
    {
        Entry entry = new(_entries.Count);
        _entries.Add(entry);
        if (!visual) return;

        Vector3 pos = visual!.transform.localPosition;
        Vector3Int cell = new(Mathf.FloorToInt(pos.x / 16f), Mathf.FloorToInt(pos.y / 8f), Mathf.FloorToInt(pos.z / 16f));
        foreach (Renderer renderer in visual.GetComponentsInChildren<Renderer>(true))
        {
            Part part = new(entry, renderer);
            entry.Parts.Add(part);
            if (renderer is not MeshRenderer || !renderer.TryGetComponent<MeshFilter>(out var filter)) continue;
            Mesh mesh = filter.sharedMesh;
            Matrix4x4 sourceMatrix = renderer.transform.localToWorldMatrix;
            if (!CanMerge(mesh, part.Materials, transform.worldToLocalMatrix * sourceMatrix)) continue;

            var key = (cell, part.Materials[0]);
            if (!layouts.TryGetValue(key, out var batches)) layouts.Add(key, batches = new());
            Batch? batch = null;
            for (int i = batches.Count - 1; i >= 0; i--)
            {
                if (!batches[i].CanAdd(mesh, part.Materials, sourceMatrix)) continue;
                batch = batches[i];
                break;
            }
            if (batch == null)
            {
                batch = new Batch(part.Materials, renderer.transform.worldToLocalMatrix, !_placementPreview && !_movingStorePreview);
                batches.Add(batch);
                _batches.Add(batch);
            }
            batch.Add(part, mesh);
        }
    }

    internal void SetReady(HashSet<int> ready, HashSet<int> built) => Refresh(ready, built);

    private void Refresh(HashSet<int>? ready, HashSet<int>? built = null)
    {
        bool merge = BlueprintConfig.PlanPreviewMeshMerge;
        bool mergeChanged = merge != _meshMergeEnabled;
        // A held blueprint has no funding state: always retain the source materials and opacity.
        Shader? shader = merge && !_placementPreview ? ZoneBlueprintDitherShader.Get() : null;
        _meshMergeEnabled = merge;
        for (int i = 0; i < _entries.Count; i++)
        {
            Entry entry = _entries[i];
            if (entry.Hidden) continue;
            bool hidden = built?.Contains(i) == true;
            bool next = _placementPreview || (_movingStorePreview && !merge) || ready?.Contains(i) == true;
            bool changed = entry.Ready != next || hidden;
            if (!changed && (next || !mergeChanged)) continue;
            bool restoreOriginal = next && entry.Ready == false;
            entry.Ready = next;
            entry.Hidden = hidden;
            foreach (Part part in entry.Parts)
            {
                if (changed && merge && !mergeChanged && part.Batch != null) _dirty.Add(part.Batch);
                if (hidden)
                {
                    // Combined outputs for other slots may still be parented here.
                    part.Renderer.enabled = false;
                    continue;
                }
                if (restoreOriginal)
                    part.Renderer.sharedMaterials = part.Materials;
                else if (!next && (changed || part.Batch != null))
                {
                    if (part.Batch != null)
                    {
                        part.Renderer.sharedMaterials = part.Batch.GetPendingMaterials(this, shader);
                        if (shader && !part.Batch.HasOutputs) part.ApplyDitherOffset(this);
                    }
                    else
                        part.Renderer.sharedMaterials = part.Pending ??= Array.ConvertAll(part.Materials, GhostFor);
                }
            }
        }
        IEnumerable<Batch> changedBatches = mergeChanged ? _batches : _dirty;
        foreach (Batch batch in changedBatches) batch.Refresh(this, merge, shader);
        _dirty.Clear();
    }

    private Material GhostFor(Material source)
    {
        if (!source) return _missingSourceGhost ??= ZoneBlueprintGhostOwner.CreateGhostMaterial(null, _color);
        if (!_ghosts.TryGetValue(source, out var ghost))
            _ghosts.Add(source, ghost = ZoneBlueprintGhostOwner.CreateGhostMaterial(source, _color));
        return ghost;
    }

    private Material DitherFor(Material source, Shader shader)
    {
        if (_ditheredGhosts.TryGetValue(source, out var ghost)) return ghost;
        ghost = new Material(shader) { name = $"HomesteadDither_{source.name}", color = _color };
        // Combined renderers read UV4. A visible individual renderer overrides this with its entry offset.
        ghost.SetVector(PieceDither, new Vector4(0, 0, 1, 0));
        ZoneBlueprintGhostOwner.CopyGhostAlbedo(source, ghost);
        _ditheredGhosts.Add(source, ghost);
        return ghost;
    }

    internal void SetColor(Color color)
    {
        if (_color.Equals(color)) return;
        _color = color;
        foreach (var ghost in _ghosts.Values) ghost.color = color;
        foreach (var ghost in _ditheredGhosts.Values) ghost.color = color;
        if (_missingSourceGhost) _missingSourceGhost!.color = color;
    }

    private void OnDestroy()
    {
        if (_watchingMergeSetting) BlueprintConfig.PlanPreviewMeshMergeChanged -= OnMergeChanged;
        foreach (Batch batch in _batches) batch.ReleaseMeshes();
        foreach (var ghost in _ghosts.Values) Object.Destroy(ghost);
        foreach (var ghost in _ditheredGhosts.Values) Object.Destroy(ghost);
        if (_missingSourceGhost) Object.Destroy(_missingSourceGhost);
    }

    private static bool CanMerge(Mesh mesh, Material[] materials, Matrix4x4 matrix)
    {
        if (!mesh || !mesh.isReadable || mesh.vertexCount == 0 || mesh.vertexCount > MaxVertices ||
            materials.Length == 0 || mesh.subMeshCount != materials.Length) return false;
        // A reflected or sheared basis can change winding or lighting after baking.
        if (!matrix.ValidTRS() || !(matrix.determinant > 0f)) return false;
        for (int i = 0; i < materials.Length; i++)
        {
            Material mat = materials[i];
            if (!mat || !mat.shader || mat.renderQueue > 2500 || mesh.GetTopology(i) != MeshTopology.Triangles ||
                mesh.GetIndexCount(i) == 0) return false;
            // Keep a narrow allowlist. Other custom vertex shaders can move the silhouette
            // when the per-object transform changes.
            string shader = mat.shader.name;
            if (shader != "Custom/Piece" && shader != "Custom/StaticRock" &&
                !(shader == "Standard" && mat.GetFloat("_Mode") == 0f)) return false;
        }
        return true;
    }

    private sealed class Entry
    {
        internal bool? Ready;
        internal bool Hidden;
        internal readonly List<Part> Parts = new();
        internal readonly Vector2 DitherOffset;

        internal Entry(int index)
        {
            // Spread stable blueprint indices over the 16 translations of the 4x4 Bayer tile.
            int phase = (int)(unchecked((uint)index * 0x9E3779B9u) >> 28);
            DitherOffset = new Vector2(phase & 3, phase >> 2);
        }
    }

    private sealed class Part
    {
        internal readonly Entry Entry;
        internal readonly Renderer Renderer;
        internal readonly Material[] Materials;
        internal Material[]? Pending;
        internal Batch? Batch;
        private bool _hasDitherOffset;

        internal Part(Entry entry, Renderer renderer)
        {
            Entry = entry;
            Renderer = renderer;
            Materials = renderer.sharedMaterials;
        }

        internal void ApplyDitherOffset(ZoneBlueprintPlanPreview preview)
        {
            if (_hasDitherOffset) return;
            var block = preview._ditherProperties ??= new MaterialPropertyBlock();
            Renderer.GetPropertyBlock(block);
            Vector2 offset = Entry.DitherOffset;
            block.SetVector(PieceDither, new Vector4(offset.x, offset.y, 0, 0));
            Renderer.SetPropertyBlock(block);
            _hasDitherOffset = true;
        }
    }

    private sealed class Batch
    {
        // A funding or construction change rebuilds the affected meshes. Limit how many
        // dense rocks a single change can invalidate, while leaving static previews alone.
        private const int PlanRockLimit = 12;
        private readonly int _memberLimit;
        private readonly Material[] _materials;
        private readonly Matrix4x4 _worldToOutput;
        private readonly List<(Part Part, Mesh Mesh)> _members = new();
        private readonly List<CombineInstance> _inputs = new();
        private Material[]? _transparentMaterials;
        private Material[]? _ditheredMaterials;
        private Outputs? _readyOutputs;
        private Outputs? _pendingOutputs;
        private Matrix4x4[] _transforms = Array.Empty<Matrix4x4>();
        private int _vertices;
        internal bool HasOutputs => _pendingOutputs != null;

        internal Batch(Material[] materials, Matrix4x4 worldToOutput, bool isWorldPlan)
        {
            _materials = materials;
            _worldToOutput = worldToOutput;
            _memberLimit = isWorldPlan && Array.Exists(materials, m => m.shader.name == "Custom/StaticRock")
                ? PlanRockLimit : int.MaxValue;
        }

        internal bool CanAdd(Mesh mesh, Material[] materials, Matrix4x4 sourceMatrix)
        {
            if (_members.Count >= _memberLimit || _vertices + mesh.vertexCount > MaxVertices || _materials.Length != materials.Length) return false;
            for (int i = 0; i < materials.Length; i++)
                if (_materials[i] != materials[i]) return false;
            // The first source's scale stays on the output renderer. Only bake a rotation and
            // uniform positive scale into vertices, normals and tangents, even for stretched beams.
            Matrix4x4 relative = _worldToOutput * sourceMatrix;
            Vector3 x = relative.GetColumn(0), y = relative.GetColumn(1), z = relative.GetColumn(2);
            float length = x.sqrMagnitude;
            float tolerance = length * 0.0001f;
            return length > 0f && ZoneTransformPayload.IsFinite(length) && relative.determinant > 0f &&
                Mathf.Abs(y.sqrMagnitude - length) <= tolerance && Mathf.Abs(z.sqrMagnitude - length) <= tolerance &&
                Mathf.Abs(Vector3.Dot(x, y)) <= tolerance && Mathf.Abs(Vector3.Dot(x, z)) <= tolerance &&
                Mathf.Abs(Vector3.Dot(y, z)) <= tolerance;
        }

        internal void Add(Part part, Mesh mesh)
        {
            _members.Add((part, mesh));
            part.Batch = this;
            _vertices += mesh.vertexCount;
        }

        internal Material[] GetPendingMaterials(ZoneBlueprintPlanPreview preview, Shader? shader)
        {
            if (!shader) return _transparentMaterials ??= Array.ConvertAll(_materials, preview.GhostFor);
            return _ditheredMaterials ??= Array.ConvertAll(_materials, material => preview.DitherFor(material, shader!));
        }

        internal void Prepare(bool hasOriginalPieces, bool hasPendingPieces)
        {
            if (_members.Count < MinimumBatchSize) return;
            // Allocate the renderer set once. This also preserves per-renderer visibility overrides
            // (including the diagnostics add-on) when funding changes in either direction.
            Transform parent = _members[0].Part.Renderer.transform;
            _transforms = new Matrix4x4[_members.Count];
            for (int i = 0; i < _members.Count; i++)
            {
                var part = _members[i].Part;
                _transforms[i] = _worldToOutput * part.Renderer.transform.localToWorldMatrix;
            }
            if (hasOriginalPieces) _readyOutputs = new Outputs(parent, _materials, "HomesteadPlanBatch");
            if (hasPendingPieces) _pendingOutputs = new Outputs(parent, _materials, "HomesteadPendingBatch");
        }

        internal void Refresh(ZoneBlueprintPlanPreview preview, bool mergeEnabled, bool dither)
        {
            if (_readyOutputs == null && _pendingOutputs == null) return;
            if (_readyOutputs != null) RefreshOutputs(_readyOutputs, mergeEnabled, true, _materials);
            if (_pendingOutputs != null) RefreshOutputs(_pendingOutputs, dither, false, _ditheredMaterials, preview);
            foreach (var member in _members)
            {
                var part = member.Part;
                bool ready = part.Entry.Ready == true;
                part.Renderer.enabled = !part.Entry.Hidden && (ready ? _readyOutputs?.Active != true : _pendingOutputs?.Active != true);
                if (!ready && dither && _pendingOutputs?.Active != true) part.ApplyDitherOffset(preview);
            }
        }

        private void RefreshOutputs(Outputs outputs, bool enabled, bool ready, Material[]? materials,
                                    ZoneBlueprintPlanPreview? dither = null)
        {
            _inputs.Clear();
            dither?._inputOffsets.Clear();
            if (enabled && materials != null && !outputs.Failed)
            {
                for (int i = 0; i < _members.Count; i++)
                {
                    var member = _members[i];
                    if (member.Part.Entry.Hidden || member.Part.Entry.Ready != ready) continue;
                    _inputs.Add(new CombineInstance { mesh = member.Mesh, transform = _transforms[i] });
                    dither?._inputOffsets.Add(member.Part.Entry.DitherOffset);
                }
            }
            outputs.Replace(_inputs, materials, dither);
        }

        internal void ReleaseMeshes()
        {
            _readyOutputs?.ReleaseMeshes();
            _pendingOutputs?.ReleaseMeshes();
        }
    }

    private sealed class Outputs
    {
        private readonly MeshFilter[] _filters;
        private readonly MeshRenderer[] _renderers;
        private readonly Mesh?[] _meshes;
        internal bool Active { get; private set; }
        internal bool Failed { get; private set; }

        internal Outputs(Transform parent, Material[] materials, string name)
        {
            _filters = new MeshFilter[materials.Length];
            _renderers = new MeshRenderer[materials.Length];
            _meshes = new Mesh?[materials.Length];
            for (int i = 0; i < materials.Length; i++)
            {
                GameObject output = new(name);
                output.transform.SetParent(parent, false);
                _filters[i] = output.AddComponent<MeshFilter>();
                var renderer = _renderers[i] = output.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = materials[i];
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.enabled = false;
            }
        }

        internal void Replace(List<CombineInstance> sources, Material[]? materials, ZoneBlueprintPlanPreview? dither)
        {
            if (Active) ReleaseMeshes();
            if (sources.Count < MinimumBatchSize || materials == null) return;
            try
            {
                var inputs = sources.ToArray();
                for (int slot = 0; slot < _filters.Length; slot++)
                {
                    ulong expected = 0;
                    for (int i = 0; i < inputs.Length; i++)
                    {
                        inputs[i].subMeshIndex = slot;
                        expected += inputs[i].mesh.GetIndexCount(slot);
                    }
                    var mesh = new Mesh { name = "Homestead plan preview" };
                    _meshes[slot] = mesh;
                    mesh.CombineMeshes(inputs, true, true, false);
                    if (mesh.subMeshCount != 1 || mesh.GetIndexCount(0) != expected)
                        throw new InvalidOperationException("The combined preview mesh has missing indices.");
                    dither?.WriteDitherOffsets(mesh, inputs, slot);
                    _filters[slot].sharedMesh = mesh;
                }
                for (int slot = 0; slot < _renderers.Length; slot++)
                {
                    _renderers[slot].sharedMaterial = materials[slot];
                    _renderers[slot].enabled = true;
                }
                Active = true;
            }
            catch (Exception ex)
            {
                Failed = true;
                ReleaseMeshes();
                HomesteadPlugin.HomesteadLogger?.LogWarning($"Keeping original plan preview renderers: {ex.Message}");
            }
        }

        internal void ReleaseMeshes()
        {
            for (int i = 0; i < _meshes.Length; i++)
            {
                if (_renderers[i]) _renderers[i].enabled = false;
                var mesh = _meshes[i];
                if (!mesh) continue;
                if (_filters[i]) _filters[i].sharedMesh = null;
                Object.Destroy(mesh);
                _meshes[i] = null;
            }
            Active = false;
        }
    }

    private void WriteDitherOffsets(Mesh output, CombineInstance[] sources, int slot)
    {
        _vertexOffsets.Clear();
        // CombineMeshes appends the selected submesh's vertex range, including any unused vertices
        // within that range. A source mesh can have several slots with different ranges.
        for (int i = 0; i < sources.Length; i++)
        {
            int count = sources[i].mesh.GetSubMesh(slot).vertexCount;
            Vector2 offset = _inputOffsets[i];
            for (int vertex = 0; vertex < count; vertex++) _vertexOffsets.Add(offset);
        }
        if (_vertexOffsets.Count != output.vertexCount)
            throw new InvalidOperationException("The combined preview mesh has unexpected vertex ranges.");
        output.SetUVs(3, _vertexOffsets);
    }
}
