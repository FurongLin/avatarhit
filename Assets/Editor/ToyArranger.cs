using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// Scatters the loose toys over the open floor for the user study. Types are mixed, copies of the same
// toy are kept far apart (so "the brown bear next to box 4" is a usable description), every toy gets a
// random heading, and every toy stays reachable by the claw drone (nothing overhead, clear of walls).
// The layout is reproducible from Seed. Optionally caps the copies per type: extra copies are
// deactivated, preferring to keep differently coloured copies, and are restored on the next run.
public static partial class ToyArranger
{
    public static int Seed = 7;
    public static float MinGap = 0.08f;     // clearance between any two toys
    public static int MaxPerType = 0;       // 0 keeps every toy

    const float Cell = 0.05f;               // occupancy raster resolution
    const float EdgeMargin = 0.05f;
    const float ObstacleClearance = 0.05f;
    const float CrowdedGap = 0.05f;         // fallback clearance when the floor is full
    const float CompactGroup = 0.6f;        // a set (e.g. dominos) moves as one only while it spans at most this
    const float TouchingGap = 0.02f;        // last resort: almost touching, never overlapping
    const float DroneHalfWidth = 0.55f;     // ClawDrone.bodyHalfExtents (0.52) + margin
    const float DroneColumnTop = 1.9f;      // height above the floor the drone flies down from
    const int Samples = 60;                 // candidate spots scored per toy
    const float JammedCoverage = 0.5f;      // typical floor coverage of a random scatter at its limit
    const string HiddenKeyPrefix = "ToyArranger.Hidden.";

    class Unit
    {
        public Transform root;
        public string type;
        public Bounds bounds;
        public Color colour;
        public readonly List<Rigidbody> bodies = new List<Rigidbody>();
    }

    class Room
    {
        public Collider floor;
        public float floorY;
        public Vector2 origin;
        public int width, depth;
        public bool[,] blocked, reachable;
        public readonly List<Vector2Int> usable = new List<Vector2Int>();   // drone can hover over a toy centred here
        public readonly List<Vector2Int> free = new List<Vector2Int>();     // any open floor, including next to walls
        public float UsableArea => usable.Count * Cell * Cell;
        public bool IsReachable(Vector2 point)
        {
            int x = Mathf.FloorToInt((point.x - origin.x) / Cell), z = Mathf.FloorToInt((point.y - origin.y) / Cell);
            return x >= 0 && z >= 0 && x < width && z < depth && reachable[x, z];
        }
    }

    [MenuItem("Tools/Toys/Scatter Toys for Study (mixed, random)")]
    static void ScatterMenu() => Debug.Log(Scatter(Seed, MinGap, MaxPerType));

    [MenuItem("Tools/Toys/Survey Floor Capacity")]
    static void SurveyMenu() => Debug.Log(Survey());

    // A toy whose visible parts were dragged away from its root (Rigidbody + collider) leaves an invisible
    // collider behind and confuses grasping and layout. Move such parts back onto the root.
    [MenuItem("Tools/Toys/Re-attach Detached Toy Parts")]
    static void ReattachMenu()
    {
        List<string> fixedToys = ReattachDetachedParts(SceneManager.GetActiveScene());
        Debug.Log("[ToyArranger] Re-attached " + fixedToys.Count + " toys" + (fixedToys.Count > 0 ? ": " + string.Join(", ", fixedToys) : "") + ".");
    }

    public static List<string> ReattachDetachedParts(Scene scene)
    {
        var fixedToys = new List<string>();
        foreach (Rigidbody body in Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None))
        {
            if (body.gameObject.scene != scene || body.isKinematic || !DetachedOffset(body, out Vector3 offset)) continue;
            foreach (Transform part in body.transform)
            {
                Undo.RecordObject(part, "Re-attach toy parts");
                part.position += offset;
                PrefabUtility.RecordPrefabInstancePropertyModifications(part);
            }
            fixedToys.Add(body.name);
        }
        if (fixedToys.Count > 0) EditorSceneManager.MarkSceneDirty(scene);
        return fixedToys;
    }

    // Horizontal offset from the visible parts to the root's own colliders, when they are clearly apart.
    static bool DetachedOffset(Rigidbody body, out Vector3 offset)
    {
        offset = Vector3.zero;
        Collider[] own = body.GetComponents<Collider>();
        Renderer[] parts = body.GetComponentsInChildren<Renderer>();
        if (own.Length == 0 || parts.Length == 0) return false;
        Bounds anchor = own[0].bounds, visible = parts[0].bounds;
        foreach (Collider shape in own) anchor.Encapsulate(shape.bounds);
        foreach (Renderer part in parts) visible.Encapsulate(part.bounds);
        offset = new Vector3(anchor.center.x - visible.center.x, 0f, anchor.center.z - visible.center.z);
        return offset.magnitude > Mathf.Max(0.15f, 0.25f * Mathf.Max(visible.size.x, visible.size.z));
    }

    [MenuItem("Tools/Toys/Re-activate Copies Hidden by Scatter")]
    static void RestoreMenu()
    {
        Scene scene = SceneManager.GetActiveScene();
        int restored = RestoreHidden(scene);
        EditorSceneManager.MarkSceneDirty(scene);
        Debug.Log("[ToyArranger] Re-activated " + restored + " hidden toy copies (they keep their old positions).");
    }

    public static string Scatter(int seed, float minGap, int maxPerType, bool keepToysInBoxes = true)
    {
        Scene scene = SceneManager.GetActiveScene();
        int undoGroup = Undo.GetCurrentGroup();
        int restored = RestoreHidden(scene);
        List<Unit> units = CollectUnits(scene, keepToysInBoxes);
        if (units.Count == 0) return "[ToyArranger] No loose toys (non-kinematic Rigidbody roots) found.";
        var split = units.SelectMany(u => u.bodies).Where(body => DetachedOffset(body, out _)).Select(body => body.name).ToList();
        var rng = new System.Random(seed);

        List<Unit> kept = maxPerType > 0 ? Cap(units, maxPerType, rng) : units;
        var hidden = new List<string>();
        foreach (Unit unit in units.Except(kept))
        {
            Undo.RecordObject(unit.root.gameObject, "Scatter toys");
            unit.root.gameObject.SetActive(false);
            hidden.Add(GlobalObjectId.GetGlobalObjectIdSlow(unit.root.gameObject).ToString());
        }
        if (hidden.Count > 0) EditorPrefs.SetString(HiddenKeyPrefix + scene.path, string.Join("\n", hidden));

        var moving = new HashSet<Rigidbody>(units.SelectMany(u => u.bodies));
        Room room = MeasureRoom(scene, moving, kept.Max(u => u.bounds.size.y));
        if (room == null) return "[ToyArranger] No collider named Floor found.";
        // Typical centre-to-centre spacing if the kept toys covered the usable floor evenly.
        float spacing = Mathf.Sqrt(room.UsableArea / Mathf.Max(1, kept.Count));

        var occupied = new int[room.width, room.depth];
        for (int x = 0; x < room.width; x++) for (int z = 0; z < room.depth; z++) occupied[x, z] = -1;
        var placed = new List<(Vector2 centre, string type)>();
        var leftovers = new List<string>();
        var nearWalls = new List<string>();
        // Normal clearance on drone-reachable floor, then tighter, then any open floor (next to the walls the
        // drone cannot hover, so those are distractors), and finally almost touching.
        var passes = new[] { (cells: room.usable, gap: minGap), (cells: room.usable, gap: Mathf.Min(minGap, CrowdedGap)),
            (cells: room.free, gap: Mathf.Min(minGap, CrowdedGap)), (cells: room.free, gap: TouchingGap) };
        var footprints = kept.ToDictionary(u => u, u => MeasureFootprint(u.root));
        bool TryPlace(Unit unit, float yaw, (List<Vector2Int> cells, float gap)[] tryPasses)
        {
            Undo.RecordObject(unit.root, "Scatter toys");
            Footprint before = MeasureFootprint(unit.root);
            Vector3 pivot = new Vector3(before.centre.x, unit.root.position.y, before.centre.y);
            unit.root.RotateAround(pivot, Vector3.up, yaw);
            Footprint turned = MeasureFootprint(unit.root);
            foreach (var pass in tryPasses)
            {
                if (!FindSpot(room, pass.cells, occupied, placed, turned, unit.type, pass.gap, spacing, rng, out Vector2 spot)) continue;
                if (!room.IsReachable(spot)) nearWalls.Add(unit.root.name);
                unit.root.position += new Vector3(spot.x - turned.centre.x, room.floorY + 0.003f - turned.minY, spot.y - turned.centre.y);
                PrefabUtility.RecordPrefabInstancePropertyModifications(unit.root);
                turned.centre = spot;
                Mark(room, occupied, turned, placed.Count);
                placed.Add((spot, unit.type));
                return true;
            }
            unit.root.RotateAround(pivot, Vector3.up, -yaw);
            return false;
        }
        var retry = new List<Unit>();
        // Large toys first so they still find room; random order within similar sizes.
        foreach (Unit unit in kept.OrderByDescending(u => Mathf.Round(footprints[u].half.x * footprints[u].half.y / 0.0025f)).ThenBy(_ => rng.Next()))
            if (!TryPlace(unit, (float)rng.NextDouble() * 360f, passes)) retry.Add(unit);
        // A long toy that did not fit may still fit at another heading.
        var crowded = passes.Skip(1).ToArray();
        foreach (Unit unit in retry)
        {
            bool done = false;
            for (int attempt = 0; attempt < 16 && !done; attempt++)
                done = TryPlace(unit, (float)rng.NextDouble() * 360f, crowded);
            if (!done) leftovers.Add(unit.root.name);
        }
        Undo.CollapseUndoOperations(undoGroup);
        Undo.SetCurrentGroupName("Scatter toys");
        EditorSceneManager.MarkSceneDirty(scene);

        var report = new StringBuilder("[ToyArranger] Scattered " + placed.Count + " toys (seed " + seed + ", gap " + minGap.ToString("F2") +
            " m, typical spacing " + spacing.ToString("F2") + " m) over " + room.UsableArea.ToString("F1") + " m2 of drone-reachable floor.");
        if (maxPerType > 0) report.Append(" Max " + maxPerType + " per type: " + hidden.Count + " extra copies deactivated.");
        if (restored > 0) report.Append(" Re-activated " + restored + " copies hidden by the previous run.");
        if (nearWalls.Count > 0) report.Append(" " + nearWalls.Count + " had to go next to the walls, where the drone cannot hover (distractors only): " +
            string.Join(", ", nearWalls.Take(10)) + (nearWalls.Count > 10 ? ", ..." : "") + ".");
        if (leftovers.Count > 0) report.Append(" No room for " + leftovers.Count + " (left where they were): " + string.Join(", ", leftovers.Take(10)) + ".");
        if (split.Count > 0) report.Append(" Warning: " + split.Count + " toys have visible parts away from their root collider (" +
            string.Join(", ", split.Take(5)) + "); run Tools/Toys/Re-attach Detached Toy Parts.");
        report.Append(" Ctrl+Z undoes everything; save the scene to keep.");
        return report.ToString();
    }

    // Usable floor and how many toys fit at a few spacings, with every toy or a cap per type.
    public static string Survey()
    {
        Scene scene = SceneManager.GetActiveScene();
        List<Unit> units = CollectUnits(scene);
        if (units.Count == 0) return "[ToyArranger] No loose toys found.";
        Room room = MeasureRoom(scene, new HashSet<Rigidbody>(units.SelectMany(u => u.bodies)), units.Max(u => u.bounds.size.y));
        if (room == null) return "[ToyArranger] No collider named Floor found.";
        var report = new StringBuilder("[ToyArranger] Drone-reachable floor: " + room.UsableArea.ToString("F1") + " m2; toy units: " + units.Count + "\n");
        foreach (var type in units.GroupBy(u => u.type).OrderByDescending(g => g.Count()))
            report.Append(type.Key + " x" + type.Count() + ", ");
        report.Append("\n");
        foreach (int cap in new[] { 0, 3, 5, 8 })
        {
            List<Unit> set = cap > 0 ? Cap(units, cap, new System.Random(Seed)) : units;
            report.Append((cap > 0 ? "max " + cap + " per type" : "all toys") + " (" + set.Count + "): ");
            foreach (float gap in new[] { 0.1f, 0.15f, 0.25f, 0.35f })
            {
                float need = set.Sum(u => (u.bounds.size.x + gap) * (u.bounds.size.z + gap)) / JammedCoverage;
                report.Append("gap " + gap.ToString("F2") + " -> needs " + need.ToString("F0") + " m2" + (need <= room.UsableArea ? " ok" : " too many") + "; ");
            }
            report.Append("typical spacing " + Mathf.Sqrt(room.UsableArea / set.Count).ToString("F2") + " m\n");
        }
        return report.ToString();
    }

    // Best of several random spots: far from copies of the same toy, evenly spread, never closer than minGap.
    static bool FindSpot(Room room, List<Vector2Int> cells, int[,] occupied, List<(Vector2 centre, string type)> placed, Footprint shape,
        string type, float minGap, float spacing, System.Random rng, out Vector2 spot)
    {
        spot = Vector2.zero;
        float best = float.NegativeInfinity;
        int tries = 0, valid = 0;
        while (tries < cells.Count && (valid < Samples && tries < Samples * 20))
        {
            tries++;
            Vector2Int cell = cells[rng.Next(cells.Count)];
            shape.centre = room.origin + new Vector2((cell.x + 0.5f) * Cell, (cell.y + 0.5f) * Cell);
            if (!Fits(room, occupied, shape, minGap)) continue;
            valid++;
            float nearestSame = 4f, nearestAny = spacing;
            foreach (var other in placed)
            {
                float distance = Vector2.Distance(other.centre, shape.centre);
                if (other.type == type) nearestSame = Mathf.Min(nearestSame, distance);
                nearestAny = Mathf.Min(nearestAny, distance);
            }
            float score = nearestSame + 0.6f * nearestAny + 0.15f * (float)rng.NextDouble();
            if (score > best) { best = score; spot = shape.centre; }
        }
        if (valid > 0) return true;
        // Crowded floor: take the first spot that fits anywhere.
        foreach (Vector2Int cell in cells.OrderBy(_ => rng.Next()))
        {
            shape.centre = room.origin + new Vector2((cell.x + 0.5f) * Cell, (cell.y + 0.5f) * Cell);
            if (Fits(room, occupied, shape, minGap)) { spot = shape.centre; return true; }
        }
        return false;
    }

    static bool Fits(Room room, int[,] occupied, Footprint shape, float minGap)
    {
        Vector2 reach = shape.Reach + Vector2.one * Mathf.Max(minGap, ObstacleClearance);
        int x0 = Mathf.FloorToInt((shape.centre.x - reach.x - room.origin.x) / Cell), x1 = Mathf.FloorToInt((shape.centre.x + reach.x - room.origin.x) / Cell);
        int z0 = Mathf.FloorToInt((shape.centre.y - reach.y - room.origin.y) / Cell), z1 = Mathf.FloorToInt((shape.centre.y + reach.y - room.origin.y) / Cell);
        for (int x = x0; x <= x1; x++)
            for (int z = z0; z <= z1; z++)
            {
                Vector2 local = shape.Local(room.origin + new Vector2((x + 0.5f) * Cell, (z + 0.5f) * Cell));
                float dx = Mathf.Abs(local.x) - shape.half.x, dz = Mathf.Abs(local.y) - shape.half.y;
                bool inside = x >= 0 && z >= 0 && x < room.width && z < room.depth;
                if (dx <= ObstacleClearance && dz <= ObstacleClearance && (!inside || room.blocked[x, z])) return false;
                if (dx <= minGap && dz <= minGap && inside && occupied[x, z] >= 0) return false;
            }
        return true;
    }

    static void Mark(Room room, int[,] occupied, Footprint shape, int index)
    {
        Vector2 reach = shape.Reach;
        int x0 = Mathf.Max(0, Mathf.FloorToInt((shape.centre.x - reach.x - room.origin.x) / Cell));
        int x1 = Mathf.Min(room.width - 1, Mathf.FloorToInt((shape.centre.x + reach.x - room.origin.x) / Cell));
        int z0 = Mathf.Max(0, Mathf.FloorToInt((shape.centre.y - reach.y - room.origin.y) / Cell));
        int z1 = Mathf.Min(room.depth - 1, Mathf.FloorToInt((shape.centre.y + reach.y - room.origin.y) / Cell));
        for (int x = x0; x <= x1; x++)
            for (int z = z0; z <= z1; z++)
            {
                Vector2 local = shape.Local(room.origin + new Vector2((x + 0.5f) * Cell, (z + 0.5f) * Cell));
                if (Mathf.Abs(local.x) <= shape.half.x && Mathf.Abs(local.y) <= shape.half.y) occupied[x, z] = index;
            }
    }

    // Floor footprint of a toy: a rectangle in the toy heading, so a long toy turned at an angle does not
    // claim the whole axis-aligned box around it.
    struct Footprint
    {
        public Vector2 centre, half;
        public float cos, sin;      // heading of the rectangle
        public float minY;
        public Vector2 Reach => new Vector2(half.x * Mathf.Abs(cos) + half.y * Mathf.Abs(sin), half.x * Mathf.Abs(sin) + half.y * Mathf.Abs(cos));
        public Vector2 Local(Vector2 point)
        {
            Vector2 d = point - centre;
            return new Vector2(d.x * cos - d.y * sin, d.x * sin + d.y * cos);
        }
    }

    // The rectangle covers both the visible meshes and the colliders (a fitted box on the toy root can be
    // larger than the meshes); the toy stands on its visible bottom.
    static Footprint MeasureFootprint(Transform root)
    {
        float yaw = root.eulerAngles.y * Mathf.Deg2Rad, cos = Mathf.Cos(yaw), sin = Mathf.Sin(yaw);
        Vector2 right = new Vector2(cos, -sin), forward = new Vector2(sin, cos);
        float minX = float.PositiveInfinity, maxX = float.NegativeInfinity, minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
        float minY = float.PositiveInfinity;
        void Add(Matrix4x4 toWorld, Bounds local, bool visible)
        {
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 sign = new Vector3((corner & 1) == 0 ? -1f : 1f, (corner & 2) == 0 ? -1f : 1f, (corner & 4) == 0 ? -1f : 1f);
                Vector3 world = toWorld.MultiplyPoint3x4(local.center + Vector3.Scale(local.extents, sign));
                Vector2 flat = new Vector2(world.x, world.z);
                float x = Vector2.Dot(flat, right), z = Vector2.Dot(flat, forward);
                minX = Mathf.Min(minX, x); maxX = Mathf.Max(maxX, x);
                minZ = Mathf.Min(minZ, z); maxZ = Mathf.Max(maxZ, z);
                if (visible) minY = Mathf.Min(minY, world.y);
            }
        }
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>())
            if (renderer.enabled && !(renderer is ParticleSystemRenderer))
                Add(renderer.transform.localToWorldMatrix, renderer.localBounds, true);
        foreach (Collider shape in root.GetComponentsInChildren<Collider>())
        {
            if (!shape.enabled || shape.isTrigger) continue;
            if (shape is BoxCollider box) Add(box.transform.localToWorldMatrix, new Bounds(box.center, box.size), false);
            else Add(Matrix4x4.identity, shape.bounds, false);
        }
        if (float.IsPositiveInfinity(minY) && !float.IsPositiveInfinity(minX)) minY = WorldBounds(root.gameObject).min.y;
        if (float.IsPositiveInfinity(minX))
        {
            Bounds box = WorldBounds(root.gameObject);
            return new Footprint { centre = new Vector2(box.center.x, box.center.z), half = new Vector2(box.extents.x, box.extents.z), cos = 1f, sin = 0f, minY = box.min.y };
        }
        return new Footprint
        {
            centre = right * ((minX + maxX) / 2f) + forward * ((minZ + maxZ) / 2f),
            half = new Vector2((maxX - minX) / 2f, (maxZ - minZ) / 2f), cos = cos, sin = sin, minY = minY
        };
    }

    static Room MeasureRoom(Scene scene, HashSet<Rigidbody> moving, float tallest)
    {
        Physics.SyncTransforms();
        Collider floor = Object.FindObjectsByType<Collider>(FindObjectsSortMode.None)
            .Where(c => c.gameObject.scene == scene && c.name == "Floor" && c.enabled && !c.isTrigger)
            .OrderByDescending(c => c.bounds.size.x * c.bounds.size.z).FirstOrDefault();
        if (floor == null) return null;
        Bounds area = floor.bounds;
        var room = new Room
        {
            floor = floor, floorY = area.max.y, origin = new Vector2(area.min.x + EdgeMargin, area.min.z + EdgeMargin),
            width = Mathf.FloorToInt((area.size.x - 2f * EdgeMargin) / Cell), depth = Mathf.FloorToInt((area.size.z - 2f * EdgeMargin) / Cell)
        };
        room.blocked = new bool[room.width, room.depth];
        room.reachable = new bool[room.width, room.depth];
        for (int x = 0; x < room.width; x++)
            for (int z = 0; z < room.depth; z++)
            {
                Vector3 centre = new Vector3(room.origin.x + (x + 0.5f) * Cell, room.floorY, room.origin.y + (z + 0.5f) * Cell);
                // Anything solid in this floor cell up to the tallest toy's height (walls, boxes, furniture).
                room.blocked[x, z] = Blocked(centre + Vector3.up * (0.02f + tallest / 2f), new Vector3(Cell / 2f, tallest / 2f, Cell / 2f), moving, floor);
                if (room.blocked[x, z]) continue;
                room.free.Add(new Vector2Int(x, z));
                // The drone descends until something stops it and makes up the rest with its winch, so a toy centred
                // here only needs nothing overhead (desk top, shelf) and room for the drone body near cruise height.
                bool reachable =
                    !Blocked(centre + Vector3.up * (DroneColumnTop / 2f + 0.01f), new Vector3(0.04f, DroneColumnTop / 2f, 0.04f), moving, floor) &&
                    !Blocked(centre + Vector3.up * DroneColumnTop, new Vector3(DroneHalfWidth, 0.25f, DroneHalfWidth), moving, floor);
                room.reachable[x, z] = reachable;
                if (reachable) room.usable.Add(new Vector2Int(x, z));
            }
        return room;
    }

    // Loose toys are movable Rigidbody roots outside the boxes. Toys sharing a folder below the main toy
    // container (e.g. "Dominos (3)") move together while the set is still compact; a scattered set moves piece by piece.
    static List<Unit> CollectUnits(Scene scene, bool keepToysInBoxes = true)
    {
        var bodies = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)
            .Where(body => body.gameObject.scene == scene && !body.isKinematic && body.GetComponentInParent<ClawDrone>() == null)
            .ToList();
        foreach (Rigidbody container in bodies.Where(IsContainer))
            Debug.LogWarning("[ToyArranger] " + container.name + " is a non-kinematic Rigidbody without colliders of its own; in Play Mode it " +
                "free-falls and drags its children's local positions with it. Tick Is Kinematic on it.", container);
        var roots = bodies.Where(body => !IsContainer(body) && !HasToyAncestor(body)).ToList();
        var boxes = Object.FindObjectsByType<Transform>(FindObjectsSortMode.None)
            .Where(t => t.gameObject.scene == scene && t.name.StartsWith("Grid_Unit_"))
            .Select(t => (grid: t, inside: LocalBoxBounds(t))).Where(b => b.inside.size != Vector3.zero).ToList();
        Transform main = roots.Where(b => b.transform.parent != null).GroupBy(b => b.transform.parent)
            .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        var units = new Dictionary<Transform, Unit>();
        var compact = new Dictionary<Transform, bool>();
        foreach (Rigidbody body in roots)
        {
            Transform root = body.transform;
            Transform set = root.parent;
            if (main != null && set != null && set != main && set.parent == main && set.GetComponent<Renderer>() == null)
            {
                if (!compact.TryGetValue(set, out bool together))
                {
                    Bounds span = WorldBounds(set.gameObject);
                    compact[set] = together = Mathf.Max(span.size.x, span.size.z) <= CompactGroup;
                }
                if (together) root = set;
            }
            if (!units.TryGetValue(root, out Unit unit))
                units[root] = unit = new Unit { root = root, type = Regex.Replace(root.name, @"\s*\(\d+\)$", "") };
            unit.bodies.Add(body);
        }
        foreach (Unit unit in units.Values)
        {
            unit.bounds = WorldBounds(unit.root.gameObject);
            unit.colour = MainColour(unit.root.gameObject);
        }
        // Toys already sitting in a box stay where they are. A stable order keeps a seed's layout reproducible.
        return units.Values.Where(u => u.bounds.size != Vector3.zero && (!keepToysInBoxes ||
                !boxes.Any(b => b.inside.Contains(b.grid.InverseTransformPoint(u.bounds.center)))))
            .OrderBy(u => HierarchyPath(u.root), System.StringComparer.Ordinal).ToList();
    }

    // Keep up to cap copies per type, cycling through colours so different-looking copies survive.
    static List<Unit> Cap(List<Unit> units, int cap, System.Random rng)
    {
        var kept = new List<Unit>();
        foreach (var type in units.GroupBy(u => u.type))
        {
            var byColour = type.GroupBy(u => ColourKey(u.colour)).Select(g => g.OrderBy(_ => rng.Next()).ToList())
                .OrderBy(_ => rng.Next()).ToList();
            var chosen = new List<Unit>();
            for (int round = 0; chosen.Count < Mathf.Min(cap, type.Count()); round++)
                foreach (List<Unit> copies in byColour)
                    if (round < copies.Count && chosen.Count < cap) chosen.Add(copies[round]);
            kept.AddRange(chosen);
        }
        return kept;
    }

    static int RestoreHidden(Scene scene)
    {
        string key = HiddenKeyPrefix + scene.path;
        string stored = EditorPrefs.GetString(key, "");
        int restored = 0;
        foreach (string id in stored.Split('\n'))
        {
            if (!GlobalObjectId.TryParse(id, out GlobalObjectId globalId)) continue;
            if (GlobalObjectId.GlobalObjectIdentifierToObjectSlow(globalId) is GameObject toy && !toy.activeSelf)
            {
                Undo.RecordObject(toy, "Scatter toys");
                toy.SetActive(true);
                restored++;
            }
        }
        EditorPrefs.DeleteKey(key);
        return restored;
    }

    // Space enclosed by a box's boards, in the box's own coordinates (boards are unrotated cubes under the root).
    static Bounds LocalBoxBounds(Transform grid)
    {
        Bounds bounds = new Bounds();
        bool found = false;
        foreach (Transform board in grid)
        {
            if (board.GetComponent<Collider>() == null) continue;
            var part = new Bounds(board.localPosition, board.localScale);
            if (found) bounds.Encapsulate(part); else bounds = part;
            found = true;
        }
        return bounds;
    }

    static string HierarchyPath(Transform t) => t.parent == null ? t.name : HierarchyPath(t.parent) + "/" + t.name + "#" + t.GetSiblingIndex();

    static Color MainColour(GameObject root)
    {
        Renderer biggest = root.GetComponentsInChildren<Renderer>(true)
            .OrderByDescending(r => r.bounds.size.x * r.bounds.size.y * r.bounds.size.z).FirstOrDefault();
        Material material = biggest != null ? biggest.sharedMaterial : null;
        if (material == null) return Color.gray;
        if (material.HasProperty("_BaseColor")) return material.GetColor("_BaseColor");
        return material.HasProperty("_Color") ? material.color : Color.gray;
    }

    static string ColourKey(Color colour)
    {
        Color.RGBToHSV(colour, out float h, out float s, out float v);
        if (s < 0.2f) return "grey" + Mathf.RoundToInt(v * 3f);
        return "hue" + Mathf.RoundToInt(h * 12f) % 12 + "-" + Mathf.RoundToInt(v * 2f);
    }

    static bool Blocked(Vector3 centre, Vector3 halfExtents, HashSet<Rigidbody> moving, Collider floor)
    {
        foreach (Collider shape in Physics.OverlapBox(centre, halfExtents, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore))
        {
            if (shape == floor) continue;
            Rigidbody owner = shape.attachedRigidbody;
            if (owner != null && moving.Contains(owner)) continue;
            if (shape.GetComponentInParent<ClawDrone>() != null) continue;
            return true;
        }
        return false;
    }

    // A Rigidbody with no colliders of its own that only groups other bodies (e.g. the "Toys" folder object).
    public static bool IsContainer(Rigidbody body)
    {
        if (body.GetComponentsInChildren<Rigidbody>(true).Length <= 1) return false;
        foreach (Collider shape in body.GetComponentsInChildren<Collider>(true))
            if (shape.attachedRigidbody == body) return false;
        return true;
    }

    static bool HasToyAncestor(Rigidbody body)
    {
        for (Transform t = body.transform.parent; t != null; t = t.parent)
        {
            Rigidbody owner = t.GetComponent<Rigidbody>();
            if (owner != null && !owner.isKinematic && !IsContainer(owner)) return true;
        }
        return false;
    }

    static Bounds WorldBounds(GameObject root)
    {
        Bounds bounds = new Bounds();
        bool found = false;
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>())
        {
            if (!renderer.enabled || renderer is ParticleSystemRenderer) continue;
            if (found) bounds.Encapsulate(renderer.bounds); else bounds = renderer.bounds;
            found = true;
        }
        if (!found)
            foreach (Collider shape in root.GetComponentsInChildren<Collider>())
            {
                if (found) bounds.Encapsulate(shape.bounds); else bounds = shape.bounds;
                found = true;
            }
        return found ? bounds : new Bounds(root.transform.position, Vector3.zero);
    }
}
