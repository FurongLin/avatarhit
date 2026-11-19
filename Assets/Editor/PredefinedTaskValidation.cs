using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

// Read-only Edit Mode checks for the current scene and the same JSON used by UserStudy.
// This verifies configuration/geometry prerequisites; it does not claim navigation, grasp or XR input passed.
public static class PredefinedTaskValidation
{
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
        public string trialId, instruction, targetToyPath, wrongToyPath, destinationBoxPath, taskSetId, toyCategory;
    }

    [Serializable]
    sealed class Check
    {
        public string name, detail;
        public bool passed;
    }

    [Serializable]
    sealed class Trial
    {
        public string trialId, target, destination, taskSetId, toyCategory;
    }

    [Serializable]
    sealed class Report
    {
        public string scope = "Edit Mode configuration and visible grasp-geometry checks only; no robot motion or XR input.";
        public string scenePath, configuration, error;
        public bool passed;
        public List<Check> checks = new List<Check>();
        public List<Trial> trials = new List<Trial>();
    }

    [MenuItem("Tools/Study/Validate Predefined Tasks (Edit Mode)")]
    public static void ValidateMenu()
    {
        string json = ValidateCurrentScene();
        Debug.Log("[Predefined task validation] " + json);
    }

    // CLI eval: return PredefinedTaskValidation.ValidateCurrentScene();
    // The caller decides where to keep the JSON evidence. No scene or participant data file is written here.
    public static string ValidateCurrentScene()
    {
        Scene scene = SceneManager.GetActiveScene();
        var report = new Report { scenePath = scene.path };
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        { report.error = "Run this configuration check in Edit Mode."; return JsonUtility.ToJson(report, true); }
        if (!scene.IsValid() || !scene.isLoaded)
        { report.error = "The active scene is not loaded."; return JsonUtility.ToJson(report, true); }
        try
        {
            UserStudy study = null;
            Transform robot = null;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (study == null) study = root.GetComponentInChildren<UserStudy>(true);
                if (robot == null)
                {
                    DroneMove drone = root.GetComponentInChildren<DroneMove>(true);
                    if (drone) robot = drone.transform;
                }
            }
            TextAsset source = study && study.predefinedTaskSequence ? study.predefinedTaskSequence
                : Resources.Load<TextAsset>("PredefinedTasks");
            if (!source)
            { report.error = "No configured task JSON or Resources/PredefinedTasks.json exists."; return JsonUtility.ToJson(report, true); }
            report.configuration = AssetDatabase.GetAssetPath(source);
            Physics.SyncTransforms();
            bool valid = PredefinedTaskSequence.TryResolve(scene, source.text, robot, out var trials, out string error);
            Add(report, "configured_sequence", valid, error ?? "All target toys and destination boxes resolve with usable geometry.");
            if (!valid) return JsonUtility.ToJson(report, true);
            foreach (var trial in trials)
            {
                report.trials.Add(new Trial { trialId = trial.Id, target = trial.TargetPath, destination = trial.DestinationPath,
                    taskSetId = trial.TaskSetId, toyCategory = trial.ToyCategory });
                Add(report, trial.Id + "_preflight", trial.IsValid(out error), error ?? "An active pickable target toy and a static destination floor.");
                Add(report, trial.Id + "_liveness", trial.IsAlive(out error), error ?? "All frozen object references are alive.");
                Add(report, trial.Id + "_no_forced_wrong", trial.WrongToy == null && string.IsNullOrEmpty(trial.WrongPath),
                    "Predefined tasks do not configure an alternative robot selection.");
            }

            Reject(report, scene, robot, "empty_configuration", string.Empty);
            Reject(report, scene, robot, "malformed_json", "{ invalid JSON");
            RejectChanged(report, scene, robot, source.text, "unsupported_schema", config => config.schemaVersion = 999);
            RejectChanged(report, scene, robot, source.text, "wrong_scene", config => config.sceneName = "__missing_predefined_scene__");
            RejectChanged(report, scene, robot, source.text, "empty_sequence", config => config.trials = new Entry[0]);
            RejectChanged(report, scene, robot, source.text, "missing_trial_id", config => config.trials[0].trialId = string.Empty);
            RejectChanged(report, scene, robot, source.text, "missing_target", config => config.trials[0].targetToyPath = "__missing_predefined_toy__");
            RejectChanged(report, scene, robot, source.text, "missing_destination", config => config.trials[0].destinationBoxPath = "__missing_predefined_box__");
            RejectChanged(report, scene, robot, source.text, "movable_destination", config => config.trials[0].destinationBoxPath = config.trials[0].targetToyPath);
            RejectChanged(report, scene, robot, source.text, "duplicate_trial_id", config =>
            {
                if (config.trials.Length > 1) config.trials[1].trialId = config.trials[0].trialId;
                else config.trials = new[] { config.trials[0], config.trials[0] };
            });

            CheckNoWrongSelection(report, scene, robot, source.text, "no_wrong_required", null);
            CheckNoWrongSelection(report, scene, robot, source.text, "legacy_missing_wrong_ignored", "__missing_predefined_wrong__");
            Configuration legacy = JsonUtility.FromJson<Configuration>(source.text);
            CheckNoWrongSelection(report, scene, robot, source.text, "legacy_same_target_wrong_ignored", legacy.trials[0].targetToyPath);
            CheckLatinSquare(report);
            CheckTaskSets(report, scene, robot, source.text, trials);

            report.passed = true;
            foreach (Check check in report.checks) report.passed &= check.passed;
        }
        catch (Exception exception) { report.error = exception.ToString(); report.passed = false; }
        return JsonUtility.ToJson(report, true);
    }

    static void RejectChanged(Report report, Scene scene, Transform robot, string original, string name, Action<Configuration> change)
    {
        Configuration configuration = JsonUtility.FromJson<Configuration>(original);
        change(configuration);
        Reject(report, scene, robot, name, JsonUtility.ToJson(configuration));
    }

    static void CheckNoWrongSelection(Report report, Scene scene, Transform robot, string original, string name, string oldWrongPath)
    {
        Configuration configuration = JsonUtility.FromJson<Configuration>(original);
        configuration.trials[0].wrongToyPath = oldWrongPath;
        bool accepted = PredefinedTaskSequence.TryResolve(scene, JsonUtility.ToJson(configuration), robot, out var trials, out string error);
        bool unused = accepted;
        if (accepted)
            foreach (var trial in trials) unused &= trial.WrongToy == null && string.IsNullOrEmpty(trial.WrongPath);
        Add(report, name, unused, error ?? "No wrong object is required or selected, including legacy configuration fields.");
    }

    static void CheckLatinSquare(Report report)
    {
        string[] expected = { "0,1,2", "2,0,1", "1,2,0", "0,1,2", "2,0,1", "1,2,0" };
        for (int participant = 1; participant <= expected.Length; participant++)
        {
            string actual = string.Join(",", StudyLatinSquare.OrderFor(participant));
            Add(report, "latin_square_participant_" + participant, actual == expected[participant - 1], actual);
        }
        foreach (string input in new[] { null, "", "0", "-1", "P1", "+1", "1.0", "3e2", "2 3", "2147483648", "１" })
            Add(report, "participant_reject_" + (input ?? "null"), !StudyLatinSquare.TryParseParticipantNumber(input, out _), "Positive ASCII integer required.");
        foreach (string input in new[] { "1", "01", " 12 ", "2147483647" })
            Add(report, "participant_accept_" + input.Trim(), StudyLatinSquare.TryParseParticipantNumber(input, out int number) && number > 0,
                "Valid participant number.");
        int[] independent = StudyLatinSquare.OrderFor(1);
        independent[0] = 99;
        Add(report, "latin_square_orders_are_independent", StudyLatinSquare.OrderFor(1)[0] == 0,
            "A caller cannot mutate future participants' sequences.");
        int[] independentSets = StudyLatinSquare.TaskSetIndicesFor(1);
        independentSets[0] = 99;
        Add(report, "task_set_assignments_are_independent", StudyLatinSquare.TaskSetIndicesFor(1)[0] == 0,
            "A caller cannot mutate future participants' task-set assignments.");
    }

    static void CheckTaskSets(Report report, Scene scene, Transform robot, string original,
        PredefinedTaskSequence.ResolvedTrial[] trials)
    {
        if (!PredefinedTaskSequence.UsesTaskSets(trials))
        {
            Add(report, "legacy_shared_sequence", PredefinedTaskSequence.SelectTaskSet(trials, 0).Length == trials.Length,
                "Schema 1 retains its existing shared sequence length.");
            return;
        }
        RejectChanged(report, scene, robot, original, "task_set_missing_id", config => config.trials[0].taskSetId = null);
        RejectChanged(report, scene, robot, original, "task_set_unknown_id", config => config.trials[0].taskSetId = "unknown");
        RejectChanged(report, scene, robot, original, "task_set_missing_category", config => config.trials[0].toyCategory = null);
        RejectChanged(report, scene, robot, original, "task_set_duplicate_category", config => config.trials[1].toyCategory = config.trials[0].toyCategory);
        RejectChanged(report, scene, robot, original, "task_set_incomplete", config => Array.Resize(ref config.trials, config.trials.Length - 1));
        RejectChanged(report, scene, robot, original, "task_set_repeated_target", config =>
        {
            foreach (Entry candidate in config.trials)
                if (candidate != config.trials[0] && candidate.toyCategory == config.trials[0].toyCategory)
                { config.trials[0].targetToyPath = candidate.targetToyPath; break; }
        });

        var schedules = new HashSet<string>();
        var balanced = new int[3, 3, 3]; // fixed condition, assigned set, experience position
        for (int participant = 1; participant <= 9; participant++)
        {
            int[] order = StudyLatinSquare.OrderFor(participant);
            int[] mapping = StudyLatinSquare.TaskSetIndicesFor(participant);
            schedules.Add(string.Join(",", order) + "/" + string.Join(",", mapping));
            var targets = new HashSet<Transform>();
            bool fivePerCondition = true;
            for (int position = 0; position < order.Length; position++)
            {
                int condition = order[position];
                var selected = PredefinedTaskSequence.SelectTaskSet(trials, mapping[condition]);
                fivePerCondition &= selected.Length == 5;
                foreach (var trial in selected) targets.Add(trial.TargetToy);
                balanced[condition, mapping[condition], position]++;
            }
            Add(report, "task_set_participant_" + participant, fivePerCondition && targets.Count == 15,
                "Five trials per condition and fifteen distinct targets; A/B/C map to " + string.Join(",", mapping) + ".");
        }
        bool allBalanced = schedules.Count == 9;
        foreach (int cell in balanced) allBalanced &= cell == 1;
        Add(report, "task_sets_independent_of_condition_order", allBalanced,
            "Nine schedules cover every condition/set/experience-position combination once.");
        Add(report, "task_set_schedule_repeats_after_nine", string.Join(",", StudyLatinSquare.OrderFor(10)) ==
            string.Join(",", StudyLatinSquare.OrderFor(1)) && string.Join(",", StudyLatinSquare.TaskSetIndicesFor(10)) ==
            string.Join(",", StudyLatinSquare.TaskSetIndicesFor(1)), "Participant 10 repeats participant 1's allocation.");

        Configuration legacy = JsonUtility.FromJson<Configuration>(original);
        legacy.schemaVersion = 1;
        string firstSet = legacy.trials[0].taskSetId;
        legacy.trials = Array.FindAll(legacy.trials, trial => trial.taskSetId == firstSet);
        bool accepted = PredefinedTaskSequence.TryResolve(scene, JsonUtility.ToJson(legacy), robot, out var shared, out string error);
        Add(report, "schema_1_remains_shared", accepted && shared.Length == 5 && !PredefinedTaskSequence.UsesTaskSets(shared),
            error ?? "Legacy five-task JSON remains a shared sequence, even if newer metadata fields are present.");
    }

    static void Reject(Report report, Scene scene, Transform robot, string name, string json)
    {
        bool accepted = PredefinedTaskSequence.TryResolve(scene, json, robot, out _, out string error);
        Add(report, name, !accepted && !string.IsNullOrEmpty(error), error ?? "Invalid configuration was accepted.");
    }

    static void Add(Report report, string name, bool passed, string detail) =>
        report.checks.Add(new Check { name = name, passed = passed, detail = detail });
}
