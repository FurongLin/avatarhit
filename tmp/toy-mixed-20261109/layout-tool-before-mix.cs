using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// A second layout option for the pointing study. Unlike Scatter, this keeps similar-looking copies
// close enough to share the unchanged 15-degree floor region. Only loose toy positions are changed.
public static partial class ToyArranger
{
    const float ClusterHalfAngle = 15f;
    const string ClusterReportDirectory = "tmp/toy-cluster-20261109";

    sealed class Cluster
    {
        public string key;
        public List<Unit> units;
    }

    struct Placement
    {
        public Unit unit;
        public Footprint footprint;
    }

    [Serializable]
    sealed class ToyRegionRecord
    {
        public string name, type, color, hierarchy;
        public Vector3 position, boundsCenter, boundsSize;
        public float radiusAtRigHeight, radiusWithStandingHead;
        public int sameTypeColorAtRigHeight, sameTypeColorWithStandingHead;
        public string[] neighborsAtRigHeight;
    }

    [Serializable]
    sealed class ToyRegionReport
    {
        public string scene, result;
        public float halfAngleDegrees, floorHeight;
        public Vector3 rigPosition;
        public int toyCount, repeatedColorTypeToyCount, atLeastTwoCandidates, atLeastThreeCandidates;
        public int footprintOverlaps;
        public ToyRegionRecord[] toys;
    }

    [MenuItem("Tools/Toys/Group Similar Toys for Study")]
    static void ClusterMenu() => Debug.Log(GroupSimilarToys());

    [MenuItem("Tools/Toys/Check Similar Toy Regions")]
    static void CheckClusterMenu() => Debug.Log(CheckSimilarToyRegions());

    // Preflight the entire layout before moving anything. A failed packing leaves every toy in place.
    public static string GroupSimilarToys()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            return "[Toy clusters] Exit Play Mode before arranging toys.";
        Scene scene = SceneManager.GetActiveScene();
        List<Unit> units = CollectUnits(scene);
        if (units.Count == 0) return "[Toy clusters] No loose toys found.";
        if (units.SelectMany(u => u.bodies).Any(b => DetachedOffset(b, out _)))
            return "[Toy clusters] Re-attach detached toy parts before arranging; no positions changed.";

        var moving = new HashSet<Rigidbody>(units.SelectMany(u => u.bodies));
        Room room = MeasureRoom(scene, moving, units.Max(u => u.bounds.size.y));
        if (room == null || room.usable.Count == 0)
            return "[Toy clusters] No drone-reachable floor found; no positions changed.";
        Vector3 eye = ClusterRigPosition(scene);
        var shapes = units.ToDictionary(u => u, u => MeasureFootprint(u.root));
        var groups = MakeClusters(units);
        var offsets = new List<Vector2Int>();
        int search = Mathf.CeilToInt(2.5f / Cell);
        for (int x = -search; x <= search; x++)
            for (int z = -search; z <= search; z++) offsets.Add(new Vector2Int(x, z));
        offsets.Sort((a, b) => a.sqrMagnitude.CompareTo(b.sqrMagnitude));

        List<Placement> best = null;
        int bestQuality = -1;
        // The smaller clearances are only retried if normal packing cannot place every toy.
        float[] clearances = { MinGap, MinGap, CrowdedGap, CrowdedGap, 0.03f, 0.03f };
        try
        {
            for (int attempt = 0; attempt < clearances.Length; attempt++)
            {
                EditorUtility.DisplayProgressBar("Group similar toys", "Planning a complete collision-free layout", (float)attempt / clearances.Length);
                var rng = new System.Random(Seed + attempt * 7919);
                List<Placement> plan = PlanClusters(room, groups, shapes, offsets, eye, clearances[attempt], rng);
                if (plan == null || CountFootprintOverlaps(plan) > 0) continue;
                int quality = CoverageQuality(plan, eye, room.floorY);
                if (quality > bestQuality) { best = plan; bestQuality = quality; }
                // Three candidates around every repeated toy is the preferred target; four-copy groups may
                // contain all four. A later check reports actual candidates instead of asserting a guarantee.
                if (quality >= units.Count(u => units.Count(v => SimilarKey(v) == SimilarKey(u)) > 1) * 3) break;
            }
        }
        finally { EditorUtility.ClearProgressBar(); }
        if (best == null)
        {
            WriteClusterReport(scene, units, room.floorY, eye, "No complete non-overlapping layout found; scene unchanged.");
            return "[Toy clusters] The available floor could not fit a complete grouped layout. Nothing moved; see " + ClusterReportDirectory + ".";
        }

        Undo.IncrementCurrentGroup();
        int undoGroup = Undo.GetCurrentGroup();
        Undo.SetCurrentGroupName("Group similar toys for study");
        foreach (Placement placement in best)
        {
            Unit unit = placement.unit;
            Footprint previous = shapes[unit];
            Undo.RecordObject(unit.root, "Group similar toys for study");
            unit.root.position += new Vector3(placement.footprint.centre.x - previous.centre.x,
                room.floorY + 0.003f - previous.minY, placement.footprint.centre.y - previous.centre.y);
            PrefabUtility.RecordPrefabInstancePropertyModifications(unit.root);
        }
        Undo.CollapseUndoOperations(undoGroup);
        Physics.SyncTransforms();
        EditorSceneManager.MarkSceneDirty(scene);
        return WriteClusterReport(scene, CollectUnits(scene), room.floorY, eye,
            "Grouped similar toys; scene remains unsaved for review. Ctrl+Z restores the prior layout.");
    }

    public static string CheckSimilarToyRegions()
    {
        Scene scene = SceneManager.GetActiveScene();
        List<Unit> units = CollectUnits(scene);
        Collider floor = UnityEngine.Object.FindObjectsByType<Collider>(FindObjectsSortMode.None)
            .Where(c => c.gameObject.scene == scene && c.name == "Floor" && c.enabled && !c.isTrigger)
            .OrderByDescending(c => c.bounds.size.x * c.bounds.size.z).FirstOrDefault();
        if (floor == null) return "[Toy clusters] Floor collider not found.";
        return WriteClusterReport(scene, units, floor.bounds.max.y, ClusterRigPosition(scene), "Read-only region check.");
    }

    static string SimilarKey(Unit unit) => unit.type.ToLowerInvariant() + ":" + ColorUtility.ToHtmlStringRGB(unit.colour);

    static List<Cluster> MakeClusters(List<Unit> units)
    {
        var result = new List<Cluster>();
        foreach (var matching in units.GroupBy(SimilarKey))
        {
            var remaining = matching.OrderByDescending(u => u.bounds.size.x * u.bounds.size.z).ToList();
            while (remaining.Count > 0)
            {
                int count = remaining.Count <= 4 ? remaining.Count : remaining.Count == 5 ? 3 : remaining.Count == 8 ? 4 : 3;
                result.Add(new Cluster { key = matching.Key, units = remaining.Take(count).ToList() });
                remaining.RemoveRange(0, count);
            }
        }
        return result.OrderByDescending(g => g.units.Any(u => u.type.IndexOf("teddy", StringComparison.OrdinalIgnoreCase) >= 0))
            .ThenByDescending(g => g.units.Max(u => u.bounds.size.x * u.bounds.size.z))
            .ThenBy(g => g.key, StringComparer.Ordinal).ToList();
    }

    static List<Placement> PlanClusters(Room room, List<Cluster> groups, Dictionary<Unit, Footprint> shapes,
        List<Vector2Int> offsets, Vector3 eye, float gap, System.Random rng)
    {
        var occupied = new int[room.width, room.depth];
        for (int x = 0; x < room.width; x++) for (int z = 0; z < room.depth; z++) occupied[x, z] = -1;
        var plan = new List<Placement>();
        var anchors = new List<Vector2>();
        foreach (Cluster group in groups)
        {
            // Spacing between groups leaves heterogeneous distractors, while spacing within a group stays small.
            var candidates = room.usable.OrderBy(_ => rng.Next()).Take(140)
                .OrderByDescending(c => AnchorScore(room, c, anchors, eye, group.units.Count > 1)).ToList();
            List<Placement> chosen = null;
            foreach (Vector2Int candidate in candidates)
            {
                Vector2 anchor = CellCentre(room, candidate);
                var pending = new List<Placement>();
                foreach (Unit unit in group.units)
                {
                    Footprint shape = shapes[unit];
                    if (pending.Count == 0)
                    {
                        shape.centre = anchor;
                        if (!WithinTeddyStudyArea(unit, shape) || !Fits(room, occupied, shape, gap)) break;
                        pending.Add(new Placement { unit = unit, footprint = shape });
                        continue;
                    }
                    bool found = false;
                    float searchRadius = Mathf.Min(2.5f, Mathf.Max(0.8f, RegionRadius(eye, anchor, room.floorY) * 1.3f));
                    foreach (Vector2Int offset in offsets)
                    {
                        if (offset.sqrMagnitude * Cell * Cell > searchRadius * searchRadius) break;
                        Vector2Int cell = candidate + offset;
                        if (cell.x < 0 || cell.y < 0 || cell.x >= room.width || cell.y >= room.depth || !room.reachable[cell.x, cell.y]) continue;
                        shape.centre = CellCentre(room, cell);
                        if (!WithinTeddyStudyArea(unit, shape) || !Fits(room, occupied, shape, gap) ||
                            pending.Any(p => FootprintsOverlap(p.footprint, shape, gap))) continue;
                        pending.Add(new Placement { unit = unit, footprint = shape });
                        found = true;
                        break;
                    }
                    if (!found) break;
                }
                if (pending.Count != group.units.Count) continue;
                // Favor a complete compact group; reject a group spread over the room by an obstruction.
                float radius = RegionRadius(eye, anchor, room.floorY);
                if (group.units.Count > 1 && pending.Max(p => Vector2.Distance(p.footprint.centre, anchor)) > Mathf.Max(0.8f, radius * 1.3f)) continue;
                chosen = pending;
                anchors.Add(anchor);
                break;
            }
            if (chosen == null) return null;
            foreach (Placement placement in chosen)
            {
                Mark(room, occupied, placement.footprint, plan.Count);
                plan.Add(placement);
            }
        }
        return plan;
    }

    static Vector2 CellCentre(Room room, Vector2Int cell) => room.origin + new Vector2((cell.x + 0.5f) * Cell, (cell.y + 0.5f) * Cell);

    // Keep the bears on the open central floor, in front of the surrounding boxes. A reachable drone
    // column alone does not stop a box from hiding a bear from the participant's lower viewpoint.
    static bool WithinTeddyStudyArea(Unit unit, Footprint shape)
    {
        if (unit.type.IndexOf("teddy", StringComparison.OrdinalIgnoreCase) < 0) return true;
        Vector2 reach = shape.Reach;
        return shape.centre.x - reach.x >= -2.30f && shape.centre.x + reach.x <= 2.30f &&
            shape.centre.y - reach.y >= -1.90f && shape.centre.y + reach.y <= 1.70f;
    }

    static float AnchorScore(Room room, Vector2Int cell, List<Vector2> anchors, Vector3 eye, bool repeated)
    {
        Vector2 point = CellCentre(room, cell);
        float nearest = anchors.Count == 0 ? 2f : Mathf.Min(2f, anchors.Min(a => Vector2.Distance(a, point)));
        // Farther floor gives a large enough 15-degree circle for large teddy copies without enlarging the angle.
        return nearest + (repeated ? 0.65f : 0.1f) * RegionRadius(eye, point, room.floorY);
    }

    static float RegionRadius(Vector3 eye, Vector2 point, float floorY) =>
        Mathf.Max(0.015f, Vector3.Distance(eye, new Vector3(point.x, floorY, point.y)) * Mathf.Tan(ClusterHalfAngle * Mathf.Deg2Rad));

    static Vector3 ClusterRigPosition(Scene scene)
    {
        OVRCameraRig rig = UnityEngine.Object.FindObjectsByType<OVRCameraRig>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .FirstOrDefault(r => r.gameObject.scene == scene);
        if (rig != null) return rig.transform.position;
        Camera camera = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Camera>(true)).FirstOrDefault();
        return camera != null ? camera.transform.position : new Vector3(0f, 1.5f, -4f);
    }

    static bool FootprintsOverlap(Footprint a, Footprint b, float gap = 0f)
    {
        Vector2 ar = new Vector2(a.cos, -a.sin), af = new Vector2(a.sin, a.cos);
        Vector2 br = new Vector2(b.cos, -b.sin), bf = new Vector2(b.sin, b.cos);
        Vector2 delta = b.centre - a.centre;
        foreach (Vector2 axis in new[] { ar, af, br, bf })
        {
            float radiusA = a.half.x * Mathf.Abs(Vector2.Dot(ar, axis)) + a.half.y * Mathf.Abs(Vector2.Dot(af, axis));
            float radiusB = b.half.x * Mathf.Abs(Vector2.Dot(br, axis)) + b.half.y * Mathf.Abs(Vector2.Dot(bf, axis));
            if (Mathf.Abs(Vector2.Dot(delta, axis)) >= radiusA + radiusB + gap) return false;
        }
        return true;
    }

    static int CountFootprintOverlaps(List<Placement> plan)
    {
        int overlaps = 0;
        for (int i = 0; i < plan.Count; i++) for (int j = i + 1; j < plan.Count; j++)
            if (FootprintsOverlap(plan[i].footprint, plan[j].footprint)) overlaps++;
        return overlaps;
    }

    static int CoverageQuality(List<Placement> plan, Vector3 eye, float floorY)
    {
        int score = 0;
        foreach (Placement toy in plan)
        {
            string key = SimilarKey(toy.unit);
            int matching = plan.Count(p => SimilarKey(p.unit) == key);
            if (matching < 2) continue;
            float radius = RegionRadius(eye, toy.footprint.centre, floorY);
            int inside = plan.Count(p => SimilarKey(p.unit) == key && Vector2.Distance(p.footprint.centre, toy.footprint.centre) <= radius);
            score += Mathf.Min(3, inside);
        }
        return score;
    }

    static string WriteClusterReport(Scene scene, List<Unit> units, float floorY, Vector3 eye, string result)
    {
        var report = new ToyRegionReport { scene = scene.path, result = result, halfAngleDegrees = ClusterHalfAngle,
            floorHeight = floorY, rigPosition = eye, toyCount = units.Count };
        var records = new List<ToyRegionRecord>();
        var plans = units.Select(u => new Placement { unit = u, footprint = MeasureFootprint(u.root) }).ToList();
        report.footprintOverlaps = CountFootprintOverlaps(plans);
        foreach (Unit unit in units)
        {
            Bounds bounds = WorldBounds(unit.root.gameObject);
            Vector2 point = new Vector2(bounds.center.x, bounds.center.z);
            float radius = RegionRadius(eye, point, floorY), standingRadius = RegionRadius(eye + Vector3.up * 1.65f, point, floorY);
            var matching = units.Where(u => SimilarKey(u) == SimilarKey(unit)).ToArray();
            Unit[] inside = matching.Where(u => Vector2.Distance(point, new Vector2(u.bounds.center.x, u.bounds.center.z)) <= radius).ToArray();
            int standingCount = matching.Count(u => Vector2.Distance(point, new Vector2(u.bounds.center.x, u.bounds.center.z)) <= standingRadius);
            if (matching.Length > 1)
            {
                report.repeatedColorTypeToyCount++;
                if (inside.Length >= 2) report.atLeastTwoCandidates++;
                if (inside.Length >= 3) report.atLeastThreeCandidates++;
            }
            records.Add(new ToyRegionRecord { name = unit.root.name, type = unit.type, color = ColorUtility.ToHtmlStringRGB(unit.colour),
                hierarchy = HierarchyPath(unit.root), position = unit.root.position, boundsCenter = bounds.center, boundsSize = bounds.size,
                radiusAtRigHeight = radius, radiusWithStandingHead = standingRadius, sameTypeColorAtRigHeight = inside.Length,
                sameTypeColorWithStandingHead = standingCount, neighborsAtRigHeight = inside.Select(u => u.root.name).ToArray() });
        }
        report.toys = records.ToArray();
        string directory = Path.Combine(Directory.GetCurrentDirectory(), ClusterReportDirectory);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "report.json"), JsonUtility.ToJson(report, true));
        var text = new StringBuilder("[Toy clusters] " + result + "\n");
        text.AppendLine("15-degree half-angle; candidate counts include the toy at the circle centre. Heights: rig root, and rig root + 1.65 m.");
        text.AppendLine("Repeated-color/type toys: " + report.repeatedColorTypeToyCount + "; at least 2 candidates: " + report.atLeastTwoCandidates +
            "; at least 3: " + report.atLeastThreeCandidates + "; footprint overlaps: " + report.footprintOverlaps + ".");
        foreach (ToyRegionRecord toy in records)
            text.AppendLine(toy.name + " [" + toy.type + "/#" + toy.color + "] at " + toy.position.ToString("F3") + ": " +
                toy.sameTypeColorAtRigHeight + " / " + toy.sameTypeColorWithStandingHead + " candidates, radius " + toy.radiusAtRigHeight.ToString("F3") +
                " / " + toy.radiusWithStandingHead.ToString("F3") + " m; " + string.Join(", ", toy.neighborsAtRigHeight));
        File.WriteAllText(Path.Combine(directory, "report.txt"), text.ToString());
        return text.ToString().Split('\n').Take(3).Aggregate((a, b) => a + "\n" + b) + "\nFull report: " + ClusterReportDirectory;
    }
}
