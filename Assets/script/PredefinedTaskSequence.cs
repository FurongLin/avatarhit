using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

// Reviewable task lists. Resolve the participant's target toy and destination before a session starts.
// These references describe the task and its outcome labels; they do not choose what the robot perceives or moves.
public static class PredefinedTaskSequence
{
    public const int TaskSetCount = 3, TrialsPerTaskSet = 5;
    static readonly string[] Categories = { "Teddy", "Car", "Flashlight", "Robot", "Duck" };

    [Serializable]
    sealed class Configuration
    {
        public int schemaVersion;
        public string sceneName;
        public Entry[] trials;
    }

    [Serializable]
    sealed class Entry
    {
        public string trialId;
        public string instruction;
        public string targetToyPath;
        public string destinationBoxPath;
        public string taskSetId;
        public string toyCategory;
    }

    public sealed class ResolvedTrial
    {
        public readonly string Id, Instruction, TargetPath, WrongPath, DestinationPath, TaskSetId, ToyCategory;
        public readonly Transform TargetToy, WrongToy, DestinationBox;

        internal ResolvedTrial(string id, string instruction, Transform target, Transform box,
            string taskSetId = "", string toyCategory = "")
        {
            Id = id.Trim();
            Instruction = string.IsNullOrWhiteSpace(instruction)
                ? "Move the highlighted toy into " + box.name + "." : instruction.Trim();
            TargetToy = target;
            // Compatibility for older readers. Legacy wrongToyPath JSON is intentionally ignored;
            // no wrong target is configured, resolved or generated for a predefined task.
            WrongToy = null;
            DestinationBox = box;
            TargetPath = ScenePath(target);
            WrongPath = string.Empty;
            DestinationPath = ScenePath(box);
            TaskSetId = taskSetId;
            ToyCategory = toyCategory;
        }

        // While a toy is held its body is intentionally kinematic and it may be parented to the claw.
        // Check object identity/liveness without reinterpreting that normal grasp state as a bad configuration.
        public bool IsAlive(out string error)
        {
            error = null;
            if (!TargetToy || !DestinationBox)
            { error = "A predefined trial object was removed: " + Id; return false; }
            if (!TargetToy.gameObject.activeInHierarchy || !DestinationBox.gameObject.activeInHierarchy)
            { error = "A predefined trial object became inactive: " + Id; return false; }
            if (TargetToy.gameObject.scene != DestinationBox.gameObject.scene)
            { error = "Trial objects no longer belong to the same scene: " + Id; return false; }
            if (DestinationBox == TargetToy || DestinationBox.IsChildOf(TargetToy))
            { error = "Destination Box belongs to the target toy: " + Id; return false; }
            return true;
        }

        // Preflight at trial start: the instructed toy must still be available to pick up.
        // Mesh readability is checked once during sequence resolution.
        public bool IsValid(out string error)
        {
            if (!IsAlive(out error)) return false;
            return ValidateToy(TargetToy, false, out error) && ValidateBox(DestinationBox, out error);
        }
    }

    public static bool TryResolve(Scene scene, string json, Transform robotRoot,
        out ResolvedTrial[] trials, out string error)
    {
        trials = null;
        error = null;
        if (!scene.IsValid() || !scene.isLoaded)
        { error = "The study scene is not loaded."; return false; }
        if (string.IsNullOrWhiteSpace(json))
        { error = "The predefined task configuration is empty."; return false; }
        Configuration configuration;
        try { configuration = JsonUtility.FromJson<Configuration>(json); }
        catch (Exception exception)
        { error = "Cannot parse predefined tasks: " + exception.Message; return false; }
        if (configuration == null || (configuration.schemaVersion != 1 && configuration.schemaVersion != 2))
        { error = "Predefined tasks require schemaVersion 1 (shared tasks) or 2 (three matched task sets)."; return false; }
        if (!string.IsNullOrEmpty(configuration.sceneName) && configuration.sceneName != scene.name)
        { error = "Predefined tasks require scene '" + configuration.sceneName + "', not '" + scene.name + "'."; return false; }
        if (configuration.trials == null || configuration.trials.Length == 0)
        { error = "Define at least one predefined trial."; return false; }

        var resolved = new List<ResolvedTrial>();
        var identifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool grouped = configuration.schemaVersion == 2;
        var setCategories = new[] { new HashSet<string>(), new HashSet<string>(), new HashSet<string>() };
        var targets = new HashSet<Transform>();
        if (grouped && configuration.trials.Length != TaskSetCount * TrialsPerTaskSet)
        { error = "Task-set configuration requires exactly three sets of five trials (15 total)."; return false; }
        foreach (Entry entry in configuration.trials)
        {
            string id = entry != null ? entry.trialId : null;
            if (string.IsNullOrWhiteSpace(id) || !identifiers.Add(id.Trim()))
            { error = "Every predefined trial needs a unique non-empty trialId."; return false; }
            if (!TryFind(scene, entry.targetToyPath, out Transform target, out error) ||
                !TryFind(scene, entry.destinationBoxPath, out Transform box, out error))
            { error = id + ": " + error; return false; }
            target = ToyRoot(target);
            if (!ValidateToy(target, true, out error) || BelongsToRobot(target, robotRoot))
            { error = id + ": " + (error ?? "Target Toy belongs to the robot."); return false; }
            if (!ValidateBox(box, out error) || BelongsToRobot(box, robotRoot))
            { error = id + ": " + (error ?? "Destination Box belongs to the robot."); return false; }

            if (box == target || box.IsChildOf(target))
            { error = id + ": Destination Box belongs to the target toy."; return false; }
            string setId = grouped ? (entry.taskSetId ?? string.Empty).Trim().ToUpperInvariant() : string.Empty;
            string category = string.Empty;
            if (grouped)
            {
                int set = TaskSetIndex(setId);
                if (set < 0)
                { error = id + ": taskSetId must be X, Y or Z."; return false; }
                foreach (string candidate in Categories)
                    if (string.Equals(candidate, (entry.toyCategory ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase))
                    { category = candidate; break; }
                if (category.Length == 0 || !setCategories[set].Add(category))
                { error = id + ": Each task set needs one Teddy, Car, Flashlight, Robot and Duck trial."; return false; }
                if (!string.Equals(target.name, category, StringComparison.Ordinal) &&
                    !target.name.StartsWith(category + " (", StringComparison.Ordinal))
                { error = id + ": toyCategory does not match the target toy name."; return false; }
                if (!targets.Add(target))
                { error = id + ": Task sets must use 15 distinct target toys."; return false; }
            }
            resolved.Add(new ResolvedTrial(entry.trialId, entry.instruction, target, box, setId, category));
        }
        if (grouped)
            for (int set = 0; set < TaskSetCount; set++)
                if (setCategories[set].Count != TrialsPerTaskSet)
                { error = "Task set " + TaskSetIdAt(set) + " must contain five different toy categories."; return false; }
        trials = resolved.ToArray();
        return true;
    }

    public static bool UsesTaskSets(ResolvedTrial[] trials) => trials != null && trials.Length > 0 &&
        !string.IsNullOrEmpty(trials[0].TaskSetId);

    public static string TaskSetIdAt(int index)
    {
        if (index < 0 || index >= TaskSetCount) throw new ArgumentOutOfRangeException(nameof(index));
        return ((char)('X' + index)).ToString();
    }

    static int TaskSetIndex(string id) => id == "X" ? 0 : id == "Y" ? 1 : id == "Z" ? 2 : -1;

    // This selects task instructions/evaluation references, never the robot's perception candidates.
    public static ResolvedTrial[] SelectTaskSet(ResolvedTrial[] trials, int setIndex)
    {
        if (trials == null) return null;
        if (!UsesTaskSets(trials)) return (ResolvedTrial[])trials.Clone();
        string id = TaskSetIdAt(setIndex);
        var selected = new List<ResolvedTrial>();
        foreach (ResolvedTrial trial in trials)
            if (trial.TaskSetId == id) selected.Add(trial);
        return selected.ToArray();
    }

    // Exact paths reject duplicate roots/siblings rather than silently choosing the first name found.
    static bool TryFind(Scene scene, string path, out Transform found, out string error)
    {
        found = null;
        error = null;
        if (string.IsNullOrWhiteSpace(path))
        { error = "Target and destination paths must be specified."; return false; }
        string[] names = path.Trim().Split('/');
        var candidates = new List<Transform>();
        foreach (GameObject root in scene.GetRootGameObjects())
            if (root.name == names[0]) candidates.Add(root.transform);
        for (int i = 1; i < names.Length; i++)
        {
            var children = new List<Transform>();
            foreach (Transform parent in candidates)
                for (int child = 0; child < parent.childCount; child++)
                    if (parent.GetChild(child).name == names[i]) children.Add(parent.GetChild(child));
            candidates = children;
        }
        if (candidates.Count != 1)
        {
            error = candidates.Count == 0 ? "Scene object not found: " + path
                : "Scene path is ambiguous (duplicate names): " + path;
            return false;
        }
        found = candidates[0];
        return true;
    }

    static Transform ToyRoot(Transform part)
    {
        Rigidbody body = part ? part.GetComponentInParent<Rigidbody>() : null;
        if (!body) return part;
        for (Transform parent = body.transform.parent; parent; parent = parent.parent)
        {
            Rigidbody outer = parent.GetComponent<Rigidbody>();
            if (outer && !outer.isKinematic && OwnsCollider(outer)) body = outer;
        }
        return body.transform;
    }

    static bool OwnsCollider(Rigidbody body)
    {
        foreach (Collider collider in body.GetComponentsInChildren<Collider>())
            if (collider.enabled && !collider.isTrigger && collider.attachedRigidbody == body) return true;
        return false;
    }

    static bool ValidateToy(Transform toy, bool checkMesh, out string error)
    {
        error = null;
        if (!toy || !toy.gameObject.activeInHierarchy)
        { error = "A toy is missing or inactive: " + (toy ? ScenePath(toy) : "<missing>"); return false; }
        Rigidbody body = toy.GetComponent<Rigidbody>();
        if (!body || body.isKinematic || !OwnsCollider(body))
        { error = "Toy needs an active, movable Rigidbody with a non-trigger collider: " + ScenePath(toy); return false; }
        if (checkMesh)
            using (var geometry = new RobotGraspGeometry(toy, body))
                if (!geometry.IsUsable)
                { error = ScenePath(toy) + ": " + geometry.Error; return false; }
        return true;
    }

    static bool ValidateBox(Transform box, out string error)
    {
        error = null;
        if (!box || !box.gameObject.activeInHierarchy)
        { error = "Destination Box is missing or inactive."; return false; }
        Rigidbody parentBody = box.GetComponentInParent<Rigidbody>();
        if (parentBody && !parentBody.isKinematic)
        { error = "Destination Box must not be a movable toy: " + ScenePath(box); return false; }
        bool found = false;
        Bounds bounds = default;
        Collider[] colliders = box.GetComponentsInChildren<Collider>();
        foreach (Collider collider in colliders)
        {
            if (!BoxCollider(collider)) continue;
            if (found) bounds.Encapsulate(collider.bounds); else bounds = collider.bounds;
            found = true;
        }
        if (found)
        {
            var ray = new Ray(new Vector3(bounds.center.x, bounds.max.y + .5f, bounds.center.z), Vector3.down);
            foreach (Collider collider in colliders)
                if (BoxCollider(collider) && collider.Raycast(ray, out RaycastHit hit, bounds.size.y + 1f) && hit.normal.y > .5f)
                    return true;
        }
        error = "Destination Box needs a static upward-facing floor collider at its centre: " + ScenePath(box);
        return false;
    }

    static bool BoxCollider(Collider collider) => collider && collider.enabled && !collider.isTrigger &&
        (!collider.attachedRigidbody || collider.attachedRigidbody.isKinematic);

    static bool BelongsToRobot(Transform item, Transform robotRoot) => item && robotRoot &&
        (item == robotRoot || item.IsChildOf(robotRoot) || robotRoot.IsChildOf(item));

    public static string ScenePath(Transform target)
    {
        if (!target) return string.Empty;
        string path = target.name;
        for (Transform parent = target.parent; parent; parent = parent.parent) path = parent.name + "/" + path;
        return path;
    }
}
