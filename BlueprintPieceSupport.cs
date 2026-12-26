using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Entry = Homestead.ZoneBlueprintCommands.BlueprintLoadEntry;

namespace Homestead;

// A confirmation-scoped support graph. Only a grounded or measured source can start a chain.
internal sealed class BlueprintPieceSupport : IDisposable
{
    private delegate void MaterialProperties(WearNTear piece, out float max, out float min,
        out float horizontal, out float vertical);

    private static readonly MaterialProperties? ReadMaterial;
    private static readonly AccessTools.FieldRef<ZDOMan, List<ZDOID>>? PendingDestruction;
    private static readonly int SolidMask = LayerMask.GetMask("piece", "Default", "static_solid", "Default_small");
    private static readonly int TerrainMask = LayerMask.GetMask("terrain");
    private static readonly Vector3 Padding = Vector3.one * .15f; // WearNTear.SetupColliders
    private readonly Dictionary<(GameObject, Vector3), List<Box>> _boxes = [];
    private Collider[]? _hits;

    static BlueprintPieceSupport()
    {
        try
        {
            PendingDestruction = AccessTools.FieldRefAccess<ZDOMan, List<ZDOID>>("m_destroySendList");
            ReadMaterial = AccessTools.MethodDelegate<MaterialProperties>(AccessTools.Method(typeof(WearNTear), "GetMaterialProperties"));
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning($"Blueprint support checks unavailable: {ex.Message}");
        }
    }

    // Only ground contact bits and nearby live IDs cross the network. The server derives
    // the pieces, shape, material, strength, contacts and payment order itself.
    internal sealed class Survey(byte[] terrain)
    {
        internal const int MaxTerrainBytes = 65536;
        internal const int MaxNeighbors = 512;
        internal readonly byte[] Terrain = terrain;
        internal readonly Dictionary<ZDOID, bool> Neighbors = [];
    }

    // A plan usually has many copies of a few prefabs. Read each material and
    // scale contract once, with the same lifetime as the collider cache.
    internal sealed class Properties
    {
        internal readonly int Prefab;
        internal readonly bool SyncScale, Transmits, ForceCorrectCom;
        internal readonly Vector3 Scale, ComOffset;
        internal readonly float Max, Min, Horizontal, Vertical;

        internal Properties(GameObject prefab)
        {
            Prefab = StringExtensionMethods.GetStableHashCode(prefab.name);
            SyncScale = prefab.TryGetComponent(out ZNetView view) && view.m_syncInitialScale;
            Scale = prefab.transform.localScale;
            if (ReadMaterial == null || !prefab.TryGetComponent(out WearNTear wear)) return;
            Transmits = wear.m_supports;
            ForceCorrectCom = wear.m_forceCorrectCOMCalculation;
            ComOffset = wear.m_comOffset;
            ReadMaterial(wear, out Max, out Min, out Horizontal, out Vertical);
        }
    }

    private readonly Dictionary<GameObject, Properties> _properties = [];
    internal Properties Describe(GameObject prefab)
    {
        if (!_properties.TryGetValue(prefab, out var properties))
            _properties.Add(prefab, properties = new Properties(prefab));
        return properties;
    }

    internal sealed class Body
    {
        internal readonly Box[] Boxes;
        internal readonly Bounds Bounds;
        internal readonly Vector3 Com, Position, Scale;
        internal readonly Quaternion Rotation;
        internal readonly Properties Info;
        internal float Strength;
        internal Body? Parent, SecondParent;
        internal ZDOID Id;
        internal bool Grounded;
        internal int LastQuery;
        internal int WaitingOrder = -1;

        internal Body(Properties info, Vector3 position, Quaternion rotation, Vector3 scale, Box[] boxes)
        {
            Info = info;
            Position = position;
            Rotation = rotation;
            Scale = scale;
            Com = position + rotation * info.ComOffset;
            Boxes = boxes;
            var bounds = boxes[0].Bounds;
            for (int i = 1; i < boxes.Length; ++i) bounds.Encapsulate(boxes[i].Bounds);
            bounds.Expand(.3f);
            Bounds = bounds;
        }

        internal bool OnTerrain()
        {
            foreach (var box in Boxes)
                if (Physics.CheckBox(box.Center, box.Half + Padding, box.Rotation, TerrainMask, QueryTriggerInteraction.Ignore))
                    return true;
            return false;
        }

        // A remote dedicated server often has only ZDOs in this zone. Where the
        // heightmap is loaded, never substitute a client bit for the physics test.
        internal bool CheckGround() => !Heightmap.FindHeightmap(Position) || OnTerrain();

        // A two-point prediction depends on BOTH paths. Verify them bottom-up
        // once per batch. Shared ancestors may be deep, so do not recurse.
        internal bool StillSupported(int pass, Stack<Body> path)
        {
            path.Clear();
            path.Push(this);
            while (path.Count > 0)
            {
                var b = path.Peek();
                // Parents from this batch were already verified. A skipped parent
                // from an earlier batch never acquired an ID, even if its support recovered.
                if (b != this && b.Id == ZDOID.None) return false;
                if (b.Parent is { } first && first._verified != pass)
                {
                    path.Push(first);
                    continue;
                }
                if (b.SecondParent is { } second && second._verified != pass)
                {
                    path.Push(second);
                    continue;
                }
                if (b.Id != ZDOID.None)
                {
                    var zdo = Live(b.Id);
                    if (zdo == null || zdo.GetPrefab() != b.Info.Prefab || zdo.GetPosition() != b.Position ||
                        zdo.GetRotation() != b.Rotation || ReadScale(zdo, b.Info) != b.Scale ||
                        !(zdo.GetFloat(ZDOVars.s_support, b.Info.Max) >= b.Strength)) return false;
                }
                if (b.Grounded && !b.CheckGround()) return false;
                b._verified = pass;
                path.Pop();
            }
            return true;
        }
        private int _verified;
    }

    internal readonly struct Box(Vector3 center, Vector3 half, Quaternion rotation, bool solid, bool useWorldBounds = false, Shape? geometry = null)
    {
        internal readonly Vector3 Center = center;
        internal readonly Vector3 Half = half;
        internal readonly Quaternion Rotation = rotation;
        internal readonly bool Solid = solid;
        internal readonly bool UseWorldBounds = useWorldBounds;
        internal readonly Shape? Geometry = geometry;
        // Both the blueprint and collider transforms are normalized rotations.
        private Quaternion Inverse => new(-Rotation.x, -Rotation.y, -Rotation.z, Rotation.w);

        internal Bounds Bounds
        {
            get
            {
                var m = Matrix4x4.Rotate(Rotation);
                var e = new Vector3(Mathf.Abs(m.m00)*Half.x + Mathf.Abs(m.m01)*Half.y + Mathf.Abs(m.m02)*Half.z,
                    Mathf.Abs(m.m10)*Half.x + Mathf.Abs(m.m11)*Half.y + Mathf.Abs(m.m12)*Half.z,
                    Mathf.Abs(m.m20)*Half.x + Mathf.Abs(m.m21)*Half.y + Mathf.Abs(m.m22)*Half.z);
                return new Bounds(Center, 2f * e);
            }
        }

        internal Vector3 ClosestPoint(Vector3 point)
        {
            if (Rotation.Equals(Quaternion.identity))
                return Center + Vector3.Min(Half, Vector3.Max(-Half, point - Center));
            var local = Inverse * (point - Center);
            return Center + Rotation * Vector3.Min(Half, Vector3.Max(-Half, local));
        }

        internal bool Touches(in Box other)
        {
            // Separating axes of the two oriented boxes. Only the querying
            // volume is expanded, as in WearNTear's OverlapBoxNonAlloc.
            var a = Half + Padding;
            var b = other.Half;
            var delta = other.Center - Center;
            bool aligned = Rotation.Equals(Quaternion.identity);
            var t = aligned ? delta : Inverse * delta;
            if (Rotation.Equals(other.Rotation))
                return Mathf.Abs(t.x) <= a.x + b.x && Mathf.Abs(t.y) <= a.y + b.y && Mathf.Abs(t.z) <= a.z + b.z;

            var relative = Inverse * other.Rotation;
            var x = relative * Vector3.right;
            var y = relative * Vector3.up;
            var z = relative * Vector3.forward;
            if (Mathf.Abs(t.x) > a.x + Mathf.Abs(x.x)*b.x + Mathf.Abs(y.x)*b.y + Mathf.Abs(z.x)*b.z ||
                Mathf.Abs(t.y) > a.y + Mathf.Abs(x.y)*b.x + Mathf.Abs(y.y)*b.y + Mathf.Abs(z.y)*b.z ||
                Mathf.Abs(t.z) > a.z + Mathf.Abs(x.z)*b.x + Mathf.Abs(y.z)*b.y + Mathf.Abs(z.z)*b.z ||
                Mathf.Abs(Vector3.Dot(t, x)) > b.x + Radius(a, x) ||
                Mathf.Abs(Vector3.Dot(t, y)) > b.y + Radius(a, y) ||
                Mathf.Abs(Vector3.Dot(t, z)) > b.z + Radius(a, z)) return false;

            // With a shared up axis the edge tests repeat the face tests.
            if (relative.x == 0f && relative.z == 0f) return true;
            return Edges(x) && Edges(y) && Edges(z);

            bool Edges(Vector3 axis) =>
                Overlap(new Vector3(0, -axis.z, axis.y)) &&
                Overlap(new Vector3(axis.z, 0, -axis.x)) &&
                Overlap(new Vector3(-axis.y, axis.x, 0));

            bool Overlap(Vector3 n) => Mathf.Abs(Vector3.Dot(t, n)) <= Radius(a, n) +
                Mathf.Abs(Vector3.Dot(n, x))*b.x + Mathf.Abs(Vector3.Dot(n, y))*b.y + Mathf.Abs(Vector3.Dot(n, z))*b.z;

            static float Radius(Vector3 size, Vector3 axis) =>
                Mathf.Abs(axis.x)*size.x + Mathf.Abs(axis.y)*size.y + Mathf.Abs(axis.z)*size.z;
        }
    }

    // Non-box support uses the real convex shape, not the empty corners of
    // its world bounds. Unity can't query the inactive collider on a prefab.
    internal sealed class Shape(Collider source, Vector3 offset, Quaternion rotation, Vector3 scale)
    {
        internal readonly Collider Source = source;
        internal readonly Vector3 Offset = offset, Scale = scale;
        internal readonly Quaternion Rotation = rotation;
        internal readonly Dictionary<Quaternion, Bounds> BoundsByRotation = [];
    }

    private const int QueryLayer = 2; // Ignore Raycast, outside both WearNTear masks
    private GameObject? _queryRoot;
    private GameObject QueryRoot => _queryRoot ??= new GameObject("Homestead support queries")
        { hideFlags = HideFlags.HideAndDontSave, layer = QueryLayer };
    private BoxCollider? _pointBox;
    private readonly Dictionary<Shape, (Collider Collider, Quaternion Rotation)> _shapes = [];

    private Collider Geometry(Shape shape, Quaternion rotation)
    {
        if (_shapes.TryGetValue(shape, out var active))
        {
            if (!active.Rotation.Equals(rotation))
            {
                // Refresh only this proxy's physics pose, without syncing the world.
                active.Collider.enabled = false;
                active.Collider.transform.rotation = rotation;
                active.Collider.enabled = true;
                _shapes[shape] = (active.Collider, rotation);
            }
            return active.Collider;
        }
        Collider collider;
        var go = new GameObject("Support volume") { layer = QueryLayer };
        go.transform.SetParent(QueryRoot.transform, false);
        go.transform.rotation = rotation;
        go.transform.localScale = shape.Scale;
        switch (shape.Source)
        {
            case MeshCollider mesh:
                var hull = go.AddComponent<MeshCollider>();
                hull.convex = true;
                hull.sharedMesh = mesh.sharedMesh;
                collider = hull;
                break;
            case CapsuleCollider capsule:
                var tube = go.AddComponent<CapsuleCollider>();
                tube.center = capsule.center;
                tube.direction = capsule.direction;
                tube.radius = capsule.radius;
                tube.height = capsule.height;
                collider = tube;
                break;
            case SphereCollider sphere:
                var ball = go.AddComponent<SphereCollider>();
                ball.center = sphere.center;
                ball.radius = sphere.radius;
                collider = ball;
                break;
            default:
                throw new InvalidOperationException("Unsupported collider shape");
        }
        collider.isTrigger = true;
        _shapes.Add(shape, (collider, rotation));
        return collider;
    }

    // A rotated mesh's local bounding box can be much wider than the
    // actual hull. Query PhysX at the origin once per shape and orientation.
    private Bounds WorldBounds(Shape shape, Quaternion rotation)
    {
        if (shape.BoundsByRotation.TryGetValue(rotation, out var bounds)) return bounds;
        bounds = Geometry(shape, rotation).bounds;
        shape.BoundsByRotation.Add(rotation, bounds);
        return bounds;
    }

    // Keep no live physics objects between frames or after an aborted plan.
    public void Dispose() => ReleaseShapes();

    internal void ReleaseShapes()
    {
        if (_queryRoot == null) return;
        _queryRoot.SetActive(false);
        UnityEngine.Object.Destroy(_queryRoot);
        _queryRoot = null;
        _pointBox = null;
        _shapes.Clear();
    }

    private bool TryContact(Body candidate, Body donor, in Box box, out Vector3 point)
    {
        point = default;
        if (box.Geometry == null)
        {
            foreach (var receiver in candidate.Boxes)
            {
                if (!receiver.Touches(box)) continue;
                // Use PhysX for pitched/rolled faces and near-coincident
                // rotated points. A few microns can change the loss angle.
                if (box.Rotation.x == 0 && box.Rotation.z == 0)
                {
                    point = box.ClosestPoint(candidate.Com);
                    if (box.Rotation.y == 0 || (point - candidate.Com).sqrMagnitude >= .001f * .001f) return true;
                }
                if (_pointBox == null)
                {
                    _pointBox = QueryRoot.AddComponent<BoxCollider>();
                    _pointBox.isTrigger = true;
                }
                _pointBox.size = 2f * box.Half;
                point = Physics.ClosestPoint(candidate.Com, _pointBox, box.Center, box.Rotation);
                return true;
            }
            return false;
        }

        var shape = box.Geometry;
        var pos = donor.Position + donor.Rotation * shape.Offset;
        var rotation = donor.Rotation * shape.Rotation;
        var collider = Geometry(shape, rotation);
        _hits ??= new Collider[128];
        // Use the same overlap query as WearNTear. ComputePenetration can
        // report spurious contacts along the outer edges of convex arches.
        foreach (var receiver in candidate.Boxes)
        {
            int count = Physics.OverlapBoxNonAlloc(receiver.Center - pos, receiver.Half + Padding, _hits,
                receiver.Rotation, 1 << QueryLayer, QueryTriggerInteraction.Collide);
            for (int i = 0; i < count; ++i)
            {
                if (_hits[i] != collider) continue;
                point = Physics.ClosestPoint(candidate.Com, collider, pos, rotation);
                return true;
            }
        }
        return false;
    }

    private List<Box> Boxes(GameObject prefab, Vector3 scale)
    {
        if (_boxes.TryGetValue((prefab, scale), out var boxes)) return boxes;
        _boxes.Add((prefab, scale), boxes = []);
        if (!(scale.x > 0 && scale.y > 0 && scale.z > 0)) return boxes;
        var root = prefab.transform;
        var toLocal = Matrix4x4.Scale(scale) * root.worldToLocalMatrix;
        foreach (var collider in prefab.GetComponentsInChildren<Collider>())
        {
            // attachedRigidbody may still be null on an inactive prefab.
            // Doors can have a moving leaf and a fixed frame under one root.
            if (!collider.enabled || collider.isTrigger || collider.attachedRigidbody ||
                collider.GetComponentInParent<Rigidbody>(true) ||
                !HomesteadTerrainSupport.TryGetColliderLocalBounds(collider, out var bounds)) continue;
            var matrix = toLocal * collider.transform.localToWorldMatrix;
            var rotation = Quaternion.Inverse(root.rotation) * collider.transform.rotation;
            var axes = Matrix4x4.Rotate(Quaternion.Inverse(rotation)) * matrix;
            if (Mathf.Abs(axes.m01) + Mathf.Abs(axes.m02) + Mathf.Abs(axes.m10) +
                Mathf.Abs(axes.m12) + Mathf.Abs(axes.m20) + Mathf.Abs(axes.m21) > .001f) continue;
            var localScale = new Vector3(axes.m00, axes.m11, axes.m22);
            var size = Vector3.Scale(localScale, bounds.size);
            if (!(size.x > 0 && size.y > 0 && size.z > 0)) continue;
            bool solid = (SolidMask & (1 << collider.gameObject.layer)) != 0;
            Shape? shape = null;
            if (collider is MeshCollider { convex: true } or CapsuleCollider or SphereCollider)
                shape = new Shape(collider, matrix.MultiplyPoint3x4(Vector3.zero), rotation, localScale);
            else if (collider is not BoxCollider)
                solid = false;
            boxes.Add(new Box(matrix.MultiplyPoint3x4(bounds.center), size * .5f, rotation, solid, collider is not BoxCollider, shape));
        }
        return boxes;
    }

    internal Body? Candidate(Entry entry, Properties info, Vector3 scale) =>
        Create(entry.Prefab, info, entry.Position, entry.Rotation, scale);

    private Body? Create(GameObject prefab, Properties info, Vector3 pos, Quaternion rotation, Vector3 scale)
    {
        if (!(info.Max > 0f && info.Min > 0f)) return null;
        var local = Boxes(prefab, scale);
        if (local.Count == 0) return null;
        var boxes = new Box[local.Count];
        for (int i = 0; i < boxes.Length; ++i)
        {
            var b = local[i];
            var world = new Box(pos + rotation * b.Center, b.Half, rotation * b.Rotation, b.Solid);
            // WearNTear uses a world AABB for non-box receivers. Their empty
            // corners must not be assumed solid when supporting another piece.
            if (b.Geometry is { } shape)
            {
                var bounds = WorldBounds(shape, world.Rotation);
                world = new Box(pos + rotation * shape.Offset + bounds.center, bounds.extents,
                    Quaternion.identity, b.Solid, true, shape);
            }
            else if (b.UseWorldBounds)
                world = new Box(world.Center, world.Bounds.extents, Quaternion.identity, false);
            boxes[i] = world;
        }
        return new Body(info, pos, rotation, scale, boxes);
    }

    private static ZDO? Live(ZDOID id)
    {
        var zdo = ZDOMan.instance.GetZDO(id);
        if (PendingDestruction == null || zdo == null || !zdo.IsValid() || !zdo.Persistent ||
            !zdo.HasOwner() || PendingDestruction(ZDOMan.instance).Contains(id) ||
            zdo.GetPrefab() == ZoneBlueprintPlanChestPrefab.PrefabHash ||
            !(zdo.GetFloat(ZDOVars.s_health, 1f) > 0)) return null;
        return zdo;
    }

    private static Vector3 ReadScale(ZDO zdo, Properties info)
    {
        if (!info.SyncScale) return info.Scale;
        var scale = zdo.GetVec3(ZDOVars.s_scaleHash, Vector3.zero);
        if (scale != Vector3.zero) return scale;
        float uniform = zdo.GetFloat(ZDOVars.s_scaleScalarHash, float.NaN);
        return float.IsNaN(uniform) ? info.Scale : Vector3.one * uniform;
    }

    private Body? Existing(ZDOID id)
    {
        if (Live(id) is not { } zdo) return null;
        var prefab = ZNetScene.instance.GetPrefab(zdo.GetPrefab());
        if (!prefab || !prefab.TryGetComponent(out Piece _)) return null;
        var info = Describe(prefab);
        if (!info.Transmits) return null;
        var body = Create(prefab, info, zdo.GetPosition(), zdo.GetRotation(), ReadScale(zdo, info));
        if (body == null) return null;
        body.Id = id;
        body.Strength = zdo.GetFloat(ZDOVars.s_support, info.Max);
        return body.Strength >= info.Min && body.Strength <= info.Max ? body : null;
    }

    // Freshly instantiated pieces may still report maximum strength for 30 seconds.
    // Follow their actual neighbors back to terrain or an already measured support.
    private readonly Queue<Body> _unmeasured = new();
    internal void Inspect(Body candidate, int index, Survey survey)
    {
        if (candidate.OnTerrain())
        {
            survey.Terrain[index >> 3] |= (byte)(1 << (index & 7));
            return;
        }
        InspectNeighbors(candidate, survey);
        while (_unmeasured.Count != 0) InspectNeighbors(_unmeasured.Dequeue(), survey);
    }

    private void InspectNeighbors(Body candidate, Survey survey)
    {
        _hits ??= new Collider[128];
        foreach (var box in candidate.Boxes)
        {
            if (survey.Neighbors.Count >= Survey.MaxNeighbors) return;
            int count = Physics.OverlapBoxNonAlloc(box.Center, box.Half + Padding, _hits, box.Rotation,
                SolidMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count && survey.Neighbors.Count < Survey.MaxNeighbors; ++i)
            {
                var hit = _hits[i];
                if (!hit || hit.attachedRigidbody) continue;
                var wear = hit.GetComponentInParent<WearNTear>();
                if (!wear || !wear.m_supports || !wear.TryGetComponent(out ZNetView view) || !view.IsValid()) continue;
                var id = view.GetZDO().m_uid;
                if (survey.Neighbors.ContainsKey(id) || Existing(id) is not { } existing) continue;
                bool grounded = existing.Strength == existing.Info.Max && existing.OnTerrain();
                survey.Neighbors.Add(id, grounded);
                if (!grounded && existing.Strength == existing.Info.Max) _unmeasured.Enqueue(existing);
            }
        }
    }

    internal void LoadNeighbors(Survey survey)
    {
        if (survey.Neighbors.Count == 0) return;
        var pending = new List<Body>();
        foreach (var pair in survey.Neighbors)
        {
            if (Existing(pair.Key) is not { } existing) continue;
            if (existing.Strength == existing.Info.Max)
            {
                existing.Grounded = pair.Value && existing.CheckGround();
                if (!existing.Grounded)
                {
                    existing.Strength = 0;
                    pending.Add(existing);
                    continue;
                }
            }
            _supports.Add(existing);
        }
        // A ring of unmeasured neighbors cannot bootstrap itself, and a future
        // blueprint piece cannot retroactively validate an unrelated world ZDO.
        for (int i = 0; i < pending.Count; ++i) TryConnect(pending[i], i);
        while (TryRetry(out int index)) TryConnect(pending[index], index);
        _waiting = null;
        _waitingCount = 0;
    }

    // Each confirmation owns these buckets. A body spanning several 4 m cells
    // counts only once per lookup, including as a potential second support.
    private sealed class Grid
    {
        private readonly Dictionary<Vector3Int, List<Body>> _cells = [];
        private readonly List<Body> _large = [];
        private readonly List<Body> _all = [];

        private static bool Cells(Bounds b, out Vector3Int min, out Vector3Int max)
        {
            min = Vector3Int.FloorToInt(b.min * .25f);
            max = Vector3Int.FloorToInt(b.max * .25f);
            return (long)(max.x - min.x + 1) * (max.y - min.y + 1) * (max.z - min.z + 1) <= 512;
        }

        internal void Add(Body body)
        {
            _all.Add(body);
            if (!Cells(body.Bounds, out var min, out var max))
            {
                _large.Add(body);
                return;
            }
            for (int x = min.x; x <= max.x; ++x)
            for (int y = min.y; y <= max.y; ++y)
            for (int z = min.z; z <= max.z; ++z)
            {
                var key = new Vector3Int(x, y, z);
                if (!_cells.TryGetValue(key, out var list)) _cells[key] = list = [];
                list.Add(body);
            }
        }

        internal float Nearby(Body candidate, int stamp, List<Body> neighbors)
        {
            neighbors.Clear();
            float strongest = 0;
            if (_all.Count == 0) return strongest;
            if (!Cells(candidate.Bounds, out var min, out var max))
            {
                Gather(_all);
                return strongest;
            }
            if (_large.Count > 0) Gather(_large);
            for (int x = min.x; x <= max.x; ++x)
            for (int y = min.y; y <= max.y; ++y)
            for (int z = min.z; z <= max.z; ++z)
                if (_cells.TryGetValue(new Vector3Int(x, y, z), out var list)) Gather(list);
            return strongest;

            void Gather(List<Body> list)
            {
                foreach (var body in list)
                {
                    if (body.LastQuery == stamp) continue;
                    body.LastQuery = stamp;
                    if (!candidate.Bounds.Intersects(body.Bounds)) continue;
                    strongest = Mathf.Max(strongest, body.Strength);
                    neighbors.Add(body);
                }
            }
        }
    }

    private readonly Grid _supports = new();
    private Grid? _waiting;
    private readonly SortedSet<int> _retry = [];
    private readonly List<Body> _nearby = [];
    private int _query, _waitingCount;

    internal bool TryRetry(out int index)
    {
        if (_retry.Count == 0)
        {
            index = -1;
            return false;
        }
        index = _retry.Min;
        _retry.Remove(index);
        return true;
    }

    internal void StopWaiting(Body body)
    {
        if (body.WaitingOrder < 0) return;
        --_waitingCount;
        body.WaitingOrder = -1;
    }

    // A failed attempt goes to the waiting index once. Only newly accepted
    // load-bearing pieces wake nearby entries, including those in lower bands.
    internal bool TryConnect(Body body, int order)
    {
        if (body.Grounded) body.Strength = body.Info.Max;
        else if (!Connect(body))
        {
            if (body.WaitingOrder < 0)
            {
                body.WaitingOrder = order;
                (_waiting ??= new Grid()).Add(body);
                ++_waitingCount;
            }
            return false;
        }

        StopWaiting(body);
        if (!body.Info.Transmits) return true;
        _supports.Add(body);
        if (_waitingCount > 0)
        {
            _waiting!.Nearby(body, ++_query, _nearby);
            foreach (var potential in _nearby)
                if (potential.WaitingOrder >= 0) _retry.Add(potential.WaitingOrder);
        }
        return true;
    }

    private readonly List<(Body Body, Vector3 Direction, float Value)> _contacts = [];

    private bool Connect(Body candidate)
    {
        float strongest = _supports.Nearby(candidate, ++_query, _nearby);
        var info = candidate.Info;
        _contacts.Clear();
        float best = 0f, bestVertical = 0f;
        Body? parent = null, second = null;
        foreach (var donor in _nearby)
        {
            // WearNTear uses the shorter pivot distance unless the receiver
            // specifically requests the corrected center-of-mass calculation.
            float distance = Vector3.Distance(candidate.Com, donor.Com) + .1f;
            if (!info.ForceCorrectCom && !donor.Info.ComOffset.Equals(Vector3.zero))
                distance = Mathf.Min(distance, Vector3.Distance(candidate.Com, donor.Position) + .1f);
            float strength = donor.Strength;
            float lateral = strength - info.Horizontal * distance * strength;
            float vertical = strength - info.Vertical * distance * strength;
            // Nonnegative losses make the strongest neighbor an upper bound
            // for any partner. Skip geometry only when neither path can win.
            if (info.Horizontal >= 0 && info.Vertical >= 0 &&
                Mathf.Max(lateral, vertical) + .001f < best && (vertical + strongest) * .5f <= best) continue;
            foreach (var box in donor.Boxes)
            {
                if (!box.Solid || !TryContact(candidate, donor, box, out var point)) continue;
                float value = lateral;
                if (point.y < candidate.Com.y + .05f)
                {
                    var direction = point - candidate.Com;
                    if (direction.y < 0f)
                    {
                        float down = -direction.normalized.y;
                        float loss = Mathf.Lerp(info.Horizontal, info.Vertical, Mathf.Acos(1f - down) / (Mathf.PI * .5f));
                        value = Mathf.Max(value, strength - loss * distance * strength);
                    }
                    direction.y = 0f;
                    if (direction.sqrMagnitude > 0f && info.Vertical != info.Horizontal)
                    {
                        bestVertical = Mathf.Max(bestVertical, vertical);
                        _contacts.Add((donor, direction, vertical));
                    }
                }
                if (value > best)
                {
                    best = value;
                    parent = donor;
                }
            }
            if (best >= info.Max) break;
        }

        // Use the best opposing pair's average vertical support, never a sum.
        // A pair may be the only way to reach the material's minimum.
        if (best < info.Max && best < bestVertical)
        {
            for (int i = 0; i < _contacts.Count - 1; ++i)
            for (int j = i + 1; j < _contacts.Count; ++j)
            {
                var a = _contacts[i];
                var b = _contacts[j];
                float value = (a.Value + b.Value) * .5f;
                if (value <= best || Vector3.Dot(a.Direction, b.Direction) >= 0f ||
                    Vector3.Angle(a.Direction, b.Direction) < 100f) continue;
                best = value;
                parent = a.Body;
                second = b.Body;
            }
        }
        if (parent == null || best < info.Min) return false;
        candidate.Parent = parent;
        candidate.SecondParent = second != parent ? second : null;
        candidate.Strength = Mathf.Min(best, info.Max);
        return true;
    }
}
