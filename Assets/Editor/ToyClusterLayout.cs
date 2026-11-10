using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// A mixed layout for the pointing study: different colors and sizes are interleaved, while each toy
// retains one nearby toy of the same type inside the unchanged 15-degree floor region.
public static partial class ToyArranger
{
    const float ClusterHalfAngle = 15f;
    // Keep the standing strip empty without compressing the toys into the far half of the room.
    // At the saved rig pose this places the toy edge at Z = -3.484, beside the requested red line.
    const float UserStandingClearance = 0.8f;
    const string ClusterReportDirectory = "tmp/toy-natural-20261109";
    static string lastPlanFailure;

    sealed class Cluster
    {
        public string key;
        public List<Unit> units;
    }

    struct Placement
    {
        public Unit unit;
        public Footprint footprint;
        public Vector2 regionCentre;
    }

    [Serializable]
    sealed class ToyRegionRecord
    {
        public string name, type, color, hierarchy;
        public Vector3 position, boundsCenter, boundsSize;
        public Vector2 footprintCentre, footprintHalf;
        public float footprintCos, footprintSin;
        public float radiusAtRigHeight, radiusWithStandingHead;
        public int sameTypeAtRigHeight, sameTypeWithStandingHead, otherTypesInRegion, otherTypeToysInRegion;
        public bool nearestSameTypeHasSameColor;
        public string[] neighborsAtRigHeight;
    }

    [Serializable]
    sealed class ToyRegionReport
    {
        public string scene, result;
        public float halfAngleDegrees, floorHeight;
        public Vector3 rigPosition;
        public Vector2 userForward;
        public float standingClearanceDepth, minToyForwardDistance;
        public int toysInStandingClearance;
        public int toyCount, repeatedTypeToyCount, atLeastTwoCandidates, atLeastThreeCandidates;
        public float nearestSameTypeSameColorFraction, nearestToySameTypeFraction, meanOtherTypesInRegion;
        public int footprintOverlaps;
        public ToyRegionRecord[] toys;
    }

    [MenuItem("Tools/Toys/Mix Toys with Nearby Matches for Study")]
    static void ClusterMenu() => Debug.Log(GroupSimilarToys());

    [MenuItem("Tools/Toys/Check Same-Type Toy Regions")]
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
        Vector2 userForward = ClusterRigForward(scene);
        var shapes = units.ToDictionary(u => u, u => MeasureFootprint(u.root));
        var groups = MakeClusters(units);
        var offsets = new List<Vector2Int>();
        int search = Mathf.CeilToInt(2.5f / Cell);
        for (int x = -search; x <= search; x++)
            for (int z = -search; z <= search; z++) offsets.Add(new Vector2Int(x, z));
        offsets.Sort((a, b) => a.sqrMagnitude.CompareTo(b.sqrMagnitude));

        List<Placement> best = null;
        int bestQuality = -1;
        var attempts = new List<string>();
        // The smaller clearances are only retried if normal packing cannot place every toy.
        float[] clearances = { MinGap, MinGap, CrowdedGap, CrowdedGap, 0.03f, 0.03f };
        try
        {
            for (int attempt = 0; attempt < clearances.Length; attempt++)
            {
                EditorUtility.DisplayProgressBar("Mix toys with nearby matches", "Planning a complete mixed layout with one nearby match per toy", (float)attempt / clearances.Length);
                var rng = new System.Random(Seed + attempt * 7919);
                List<Placement> plan = PlanClusters(room, groups, shapes, offsets, eye, userForward, clearances[attempt], rng);
                if (plan == null) { attempts.Add(lastPlanFailure); continue; }
                int overlaps = CountFootprintOverlaps(plan);
                if (overlaps > 0) { attempts.Add("footprint overlaps=" + overlaps); continue; }
                int quality = CoverageQuality(plan, eye, room.floorY);
                if (quality > bestQuality) { best = plan; bestQuality = quality; }
                if (quality >= units.Count(u => units.Count(v => SimilarKey(v) == SimilarKey(u)) > 1)) break;
            }
        }
        finally { EditorUtility.ClearProgressBar(); }
        int required = units.Count(u => units.Count(v => SimilarKey(v) == SimilarKey(u)) > 1);
        if (best == null || bestQuality < required)
        {
            WriteClusterReport(scene, units, room.floorY, eye, "No complete non-overlapping layout with a nearby match for every repeated type found; scene unchanged. " + string.Join("; ", attempts));
            return "[Toy clusters] A complete mixed layout with nearby matches could not be found. Nothing moved; see " + ClusterReportDirectory + ".";
        }

        Undo.IncrementCurrentGroup();
        int undoGroup = Undo.GetCurrentGroup();
        Undo.SetCurrentGroupName("Mix toys with nearby matches for study");
        foreach (Placement placement in best)
        {
            Unit unit = placement.unit;
            Footprint previous = shapes[unit];
            Undo.RecordObject(unit.root, "Mix toys with nearby matches for study");
            unit.root.position += new Vector3(placement.footprint.centre.x - previous.centre.x,
                room.floorY + 0.003f - previous.minY, placement.footprint.centre.y - previous.centre.y);
            PrefabUtility.RecordPrefabInstancePropertyModifications(unit.root);
        }
        Undo.CollapseUndoOperations(undoGroup);
        Physics.SyncTransforms();
        EditorSceneManager.MarkSceneDirty(scene);
        return WriteClusterReport(scene, CollectUnits(scene), room.floorY, eye,
            "Mixed colors and sizes, with nearby same-type matches; scene remains unsaved for review. Ctrl+Z restores the prior layout.");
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

    // Color and size never define a matching category.
    static string SimilarKey(Unit unit) => unit.type.ToLowerInvariant();

    static List<Cluster> MakeClusters(List<Unit> units)
    {
        var result = new List<Cluster>();
        var rng = new System.Random(Seed + 193);
        foreach (var matching in units.GroupBy(SimilarKey))
        {
            var remaining = matching.OrderBy(_ => rng.Next()).ToList();
            while (remaining.Count > 0)
            {
                int count = remaining.Count == 3 ? 3 : Mathf.Min(2, remaining.Count);
                var paired = new List<Unit> { remaining[0] };
                remaining.RemoveAt(0);
                while (paired.Count < count)
                {
                    // Prefer a different-colored partner when available, rather than making color blocks.
                    int partner = remaining.FindIndex(u => ColorUtility.ToHtmlStringRGB(u.colour) !=
                        ColorUtility.ToHtmlStringRGB(paired[0].colour));
                    if (partner < 0) partner = 0;
                    paired.Add(remaining[partner]);
                    remaining.RemoveAt(partner);
                }
                // Larger footprints are planned first only to help packing; their locations are randomized.
                result.Add(new Cluster { key = matching.Key,
                    units = paired.OrderByDescending(u => u.bounds.size.x * u.bounds.size.z).ToList() });
            }
        }
        return result.OrderByDescending(g => g.units.Any(u => u.type.IndexOf("teddy", StringComparison.OrdinalIgnoreCase) >= 0))
            .ThenByDescending(g => g.units.Max(u => u.bounds.size.x * u.bounds.size.z))
            .ThenBy(_ => rng.Next()).ToList();
    }

    static List<Placement> PlanClusters(Room room, List<Cluster> groups, Dictionary<Unit, Footprint> shapes,
        List<Vector2Int> offsets, Vector3 eye, Vector2 userForward, float gap, System.Random rng)
    {
        var occupied = new int[room.width, room.depth];
        for (int x = 0; x < room.width; x++) for (int z = 0; z < room.depth; z++) occupied[x, z] = -1;
        var plan = new List<Placement>();
        var anchors = new List<(Vector2 centre, string type)>();
        var floorCells = room.usable.Where(c => Vector2.Dot(CellCentre(room, c) -
            new Vector2(eye.x, eye.z), userForward) >= UserStandingClearance).ToList();
        foreach (Cluster group in groups)
        {
            // Scatter the pairs across the room, leaving room for other types between their members.
            var candidates = floorCells.OrderBy(_ => rng.Next()).Take(420)
                .OrderByDescending(c => AnchorScore(room, c, anchors, group.key)).ToList();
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
                        if (!HasUserClearance(shape, eye, userForward) || !WithinTeddyStudyArea(unit, shape) ||
                            !Fits(room, occupied, shape, gap) || plan.Any(p => FootprintsOverlap(p.footprint, shape))) break;
                        pending.Add(PlannedPlacement(unit, shape, shapes[unit]));
                        continue;
                    }
                    bool found = false;
                    float anchorRadius = RegionRadius(eye, pending[0].regionCentre, room.floorY);
                    float searchRadius = Mathf.Min(2.5f, anchorRadius);
                    float desiredDistance = 0.72f * anchorRadius;
                    var orderedOffsets = offsets.Where(o => o.sqrMagnitude * Cell * Cell <= searchRadius * searchRadius)
                        .OrderBy(o => Mathf.Abs(o.magnitude * Cell - desiredDistance) + 0.10f * (float)rng.NextDouble());
                    foreach (Vector2Int offset in orderedOffsets)
                    {
                        Vector2Int cell = candidate + offset;
                        if (cell.x < 0 || cell.y < 0 || cell.x >= room.width || cell.y >= room.depth || !room.reachable[cell.x, cell.y]) continue;
                        shape.centre = CellCentre(room, cell);
                        if (!HasUserClearance(shape, eye, userForward) || !WithinTeddyStudyArea(unit, shape) ||
                            !Fits(room, occupied, shape, gap) ||
                            plan.Any(p => FootprintsOverlap(p.footprint, shape)) ||
                            pending.Any(p => FootprintsOverlap(p.footprint, shape, gap))) continue;
                        Placement candidatePlacement = PlannedPlacement(unit, shape, shapes[unit]);
                        if (!HasRegionBuddy(candidatePlacement, pending, eye, room.floorY)) continue;
                        pending.Add(candidatePlacement);
                        found = true;
                        break;
                    }
                    if (!found) break;
                }
                if (pending.Count != group.units.Count) continue;
                if (group.units.Count > 1 && pending.Any(p => !HasRegionBuddy(p, pending, eye, room.floorY))) continue;
                chosen = pending;
                anchors.Add((anchor, group.key));
                break;
            }
            // On the denser forward floor, a late pair may not fit as one local group. Its members can
            // use separate gaps beside already placed copies, while retaining the same mutual circle check.
            if (chosen == null)
            {
                var pending = new List<Placement>();
                foreach (Unit unit in group.units)
                {
                    var buddies = plan.Concat(pending).Where(p => SimilarKey(p.unit) == SimilarKey(unit)).ToList();
                    if (buddies.Count == 0) break;
                    bool found = false;
                    foreach (Vector2Int cell in floorCells.OrderBy(_ => rng.Next()))
                    {
                        Footprint shape = shapes[unit];
                        shape.centre = CellCentre(room, cell);
                        if (!HasUserClearance(shape, eye, userForward) || !WithinTeddyStudyArea(unit, shape) ||
                            !Fits(room, occupied, shape, gap) || plan.Any(p => FootprintsOverlap(p.footprint, shape)) ||
                            pending.Any(p => FootprintsOverlap(p.footprint, shape, gap))) continue;
                        Placement candidatePlacement = PlannedPlacement(unit, shape, shapes[unit]);
                        if (!HasRegionBuddy(candidatePlacement, buddies, eye, room.floorY)) continue;
                        pending.Add(candidatePlacement);
                        found = true;
                        break;
                    }
                    if (!found) break;
                }
                if (pending.Count == group.units.Count) chosen = pending;
            }
            if (chosen == null)
            {
                lastPlanFailure = group.key + ": placed " + plan.Count + "/" + shapes.Count +
                    ", forward floor " + (floorCells.Count * Cell * Cell).ToString("F2") + " m2";
                return null;
            }
            foreach (Placement placement in chosen)
            {
                Mark(room, occupied, placement.footprint, plan.Count);
                plan.Add(placement);
            }
        }
        return plan;
    }

    static Vector2 CellCentre(Room room, Vector2Int cell) => room.origin + new Vector2((cell.x + 0.5f) * Cell, (cell.y + 0.5f) * Cell);

    // Use the same renderer-centre convention as the final report, including asymmetric toy meshes.
    static Placement PlannedPlacement(Unit unit, Footprint planned, Footprint original) => new Placement
    {
        unit = unit, footprint = planned,
        regionCentre = new Vector2(unit.bounds.center.x, unit.bounds.center.z) + planned.centre - original.centre
    };

    static bool HasRegionBuddy(Placement toy, List<Placement> others, Vector3 eye, float floorY)
    {
        float radius = RegionRadius(eye, toy.regionCentre, floorY);
        return others.Any(other => other.unit != toy.unit && SimilarKey(other.unit) == SimilarKey(toy.unit) &&
            Vector2.Distance(other.regionCentre, toy.regionCentre) <= 0.95f *
                Mathf.Min(radius, RegionRadius(eye, other.regionCentre, floorY)));
    }

    // Keep the bears on the open central floor, in front of the surrounding boxes. A reachable drone
    // column alone does not stop a box from hiding a bear from the participant's lower viewpoint.
    static bool WithinTeddyStudyArea(Unit unit, Footprint shape)
    {
        if (unit.type.IndexOf("teddy", StringComparison.OrdinalIgnoreCase) < 0) return true;
        Vector2 reach = shape.Reach;
        return shape.centre.x - reach.x >= -2.30f && shape.centre.x + reach.x <= 2.30f &&
            shape.centre.y - reach.y >= -3.40f && shape.centre.y + reach.y <= 1.70f;
    }

    static float AnchorScore(Room room, Vector2Int cell, List<(Vector2 centre, string type)> anchors, string type)
    {
        Vector2 point = CellCentre(room, cell);
        float nearest = anchors.Count == 0 ? 1.2f : Mathf.Min(1.2f, anchors.Min(a => Vector2.Distance(a.centre, point)));
        var same = anchors.Where(a => a.type == type).ToArray();
        float nearestSame = same.Length == 0 ? 2.5f : Mathf.Min(2.5f, same.Min(a => Vector2.Distance(a.centre, point)));
        // No distance-from-user or color/size preference. Push successive same-type pairs apart.
        return 0.25f * nearest + 0.8f * nearestSame;
    }

    static float RegionRadius(Vector3 eye, Vector2 point, float floorY) =>
        Mathf.Max(0.015f, Vector3.Distance(eye, new Vector3(point.x, floorY, point.y)) * Mathf.Tan(ClusterHalfAngle * Mathf.Deg2Rad));

    // The whole toy footprint stays ahead of the standing area, including asymmetric meshes and colliders.
    static float ToyForwardDistance(Footprint shape, Vector3 eye, Vector2 forward)
    {
        Vector2 right = new Vector2(shape.cos, -shape.sin), front = new Vector2(shape.sin, shape.cos);
        float reach = shape.half.x * Mathf.Abs(Vector2.Dot(right, forward)) +
            shape.half.y * Mathf.Abs(Vector2.Dot(front, forward));
        return Vector2.Dot(shape.centre - new Vector2(eye.x, eye.z), forward) - reach;
    }

    static bool HasUserClearance(Footprint shape, Vector3 eye, Vector2 forward) =>
        ToyForwardDistance(shape, eye, forward) >= UserStandingClearance;

    static Vector2 ClusterRigForward(Scene scene)
    {
        OVRCameraRig rig = UnityEngine.Object.FindObjectsByType<OVRCameraRig>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .FirstOrDefault(r => r.gameObject.scene == scene);
        Vector3 direction = rig != null ? rig.transform.forward : Vector3.forward;
        Vector2 flat = new Vector2(direction.x, direction.z);
        return flat.sqrMagnitude > 0.0001f ? flat.normalized : Vector2.up;
    }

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
        Vector2 reach = a.Reach + b.Reach + Vector2.one * gap;
        if (Mathf.Abs(delta.x) >= reach.x || Mathf.Abs(delta.y) >= reach.y) return false;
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
            float radius = RegionRadius(eye, toy.regionCentre, floorY);
            int inside = plan.Count(p => SimilarKey(p.unit) == key && Vector2.Distance(p.regionCentre, toy.regionCentre) <= radius);
            if (inside >= 2) score++;
        }
        return score;
    }

    static string WriteClusterReport(Scene scene, List<Unit> units, float floorY, Vector3 eye, string result)
    {
        Vector2 userForward = ClusterRigForward(scene);
        var report = new ToyRegionReport { scene = scene.path, result = result, halfAngleDegrees = ClusterHalfAngle,
            floorHeight = floorY, rigPosition = eye, toyCount = units.Count, userForward = userForward,
            standingClearanceDepth = UserStandingClearance, minToyForwardDistance = float.PositiveInfinity };
        var records = new List<ToyRegionRecord>();
        var plans = units.Select(u => new Placement { unit = u, footprint = MeasureFootprint(u.root) }).ToList();
        report.footprintOverlaps = CountFootprintOverlaps(plans);
        foreach (Placement toy in plans)
        {
            float distance = ToyForwardDistance(toy.footprint, eye, userForward);
            report.minToyForwardDistance = Mathf.Min(report.minToyForwardDistance, distance);
            if (distance < UserStandingClearance - 0.0001f) report.toysInStandingClearance++;
        }
        int nearestSameColor = 0, hasMatchingPeer = 0, nearestAnySameType = 0;
        foreach (Unit unit in units)
        {
            Footprint footprint = plans.First(p => p.unit == unit).footprint;
            Bounds bounds = WorldBounds(unit.root.gameObject);
            Vector2 point = new Vector2(bounds.center.x, bounds.center.z);
            float radius = RegionRadius(eye, point, floorY), standingRadius = RegionRadius(eye + Vector3.up * 1.65f, point, floorY);
            var matching = units.Where(u => SimilarKey(u) == SimilarKey(unit)).ToArray();
            Unit[] inside = matching.Where(u => Vector2.Distance(point, new Vector2(u.bounds.center.x, u.bounds.center.z)) <= radius).ToArray();
            int standingCount = matching.Count(u => Vector2.Distance(point, new Vector2(u.bounds.center.x, u.bounds.center.z)) <= standingRadius);
            Unit closestSame = matching.Where(u => u != unit)
                .OrderBy(u => Vector2.Distance(point, new Vector2(u.bounds.center.x, u.bounds.center.z))).FirstOrDefault();
            bool sameColor = closestSame != null && ColorUtility.ToHtmlStringRGB(closestSame.colour) == ColorUtility.ToHtmlStringRGB(unit.colour);
            if (closestSame != null) { hasMatchingPeer++; if (sameColor) nearestSameColor++; }
            Unit closestAny = units.Where(u => u != unit)
                .OrderBy(u => Vector2.Distance(point, new Vector2(u.bounds.center.x, u.bounds.center.z))).FirstOrDefault();
            if (closestAny != null && SimilarKey(closestAny) == SimilarKey(unit)) nearestAnySameType++;
            Unit[] otherTypes = units.Where(u => SimilarKey(u) != SimilarKey(unit) &&
                Vector2.Distance(point, new Vector2(u.bounds.center.x, u.bounds.center.z)) <= radius).ToArray();
            int distinctOtherTypes = otherTypes.Select(SimilarKey).Distinct().Count();
            report.meanOtherTypesInRegion += distinctOtherTypes;
            if (matching.Length > 1)
            {
                report.repeatedTypeToyCount++;
                if (inside.Length >= 2) report.atLeastTwoCandidates++;
                if (inside.Length >= 3) report.atLeastThreeCandidates++;
            }
            records.Add(new ToyRegionRecord { name = unit.root.name, type = unit.type, color = ColorUtility.ToHtmlStringRGB(unit.colour),
                hierarchy = HierarchyPath(unit.root), position = unit.root.position, boundsCenter = bounds.center, boundsSize = bounds.size,
                footprintCentre = footprint.centre, footprintHalf = footprint.half, footprintCos = footprint.cos, footprintSin = footprint.sin,
                radiusAtRigHeight = radius, radiusWithStandingHead = standingRadius, sameTypeAtRigHeight = inside.Length,
                sameTypeWithStandingHead = standingCount, neighborsAtRigHeight = inside.Select(u => u.root.name).ToArray(),
                otherTypesInRegion = distinctOtherTypes, otherTypeToysInRegion = otherTypes.Length,
                nearestSameTypeHasSameColor = sameColor });
        }
        report.nearestSameTypeSameColorFraction = hasMatchingPeer > 0 ? (float)nearestSameColor / hasMatchingPeer : 0f;
        report.nearestToySameTypeFraction = units.Count > 0 ? (float)nearestAnySameType / units.Count : 0f;
        report.meanOtherTypesInRegion /= Mathf.Max(1, units.Count);
        report.toys = records.ToArray();
        string directory = Path.Combine(Directory.GetCurrentDirectory(), ClusterReportDirectory);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "report.json"), JsonUtility.ToJson(report, true));
        var text = new StringBuilder("[Toy clusters] " + result + "\n");
        text.AppendLine("15-degree half-angle; matching uses type only, regardless of color or size. Counts include the pointed toy. Heights: rig root, and rig root + 1.65 m.");
        text.AppendLine("Repeated-type toys: " + report.repeatedTypeToyCount + "; at least 2 candidates: " + report.atLeastTwoCandidates +
            "; at least 3: " + report.atLeastThreeCandidates + "; footprint overlaps: " + report.footprintOverlaps + ".");
        text.AppendLine("Nearest same-type neighbor has same color: " + report.nearestSameTypeSameColorFraction.ToString("P1") +
            "; nearest toy has same type: " + report.nearestToySameTypeFraction.ToString("P1") +
            "; mean distinct other types in a circle: " + report.meanOtherTypesInRegion.ToString("F2") + ".");
        text.AppendLine("User standing area: keep full toy footprints at least " + UserStandingClearance.ToString("F2") +
            " m forward; nearest footprint " + report.minToyForwardDistance.ToString("F3") +
            " m; violations: " + report.toysInStandingClearance + ".");
        foreach (ToyRegionRecord toy in records)
            text.AppendLine(toy.name + " [" + toy.type + "/#" + toy.color + "] at " + toy.position.ToString("F3") + ": " +
                toy.sameTypeAtRigHeight + " / " + toy.sameTypeWithStandingHead + " same-type candidates, radius " + toy.radiusAtRigHeight.ToString("F3") +
                " / " + toy.radiusWithStandingHead.ToString("F3") + " m; other types: " + toy.otherTypesInRegion +
                " (" + toy.otherTypeToysInRegion + " toys); " + string.Join(", ", toy.neighborsAtRigHeight));
        File.WriteAllText(Path.Combine(directory, "report.txt"), text.ToString());
        return text.ToString().Split('\n').Take(3).Aggregate((a, b) => a + "\n" + b) + "\nFull report: " + ClusterReportDirectory;
    }
}
