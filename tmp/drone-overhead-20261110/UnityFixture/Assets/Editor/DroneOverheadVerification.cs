using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// A local, deterministic transfer regression. It never invokes speech or a vision model, and runs
// only in a disposable copy of a saved scene. Exiting Play Mode restores the original editor scene.
[InitializeOnLoad]
public static class DroneOverheadVerification
{
    const string Prefix = "DroneOverheadVerification.";
    const string RootFolder = "tmp/drone-overhead-20261110";
    const float RootTolerance = .035f;
    static readonly BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly FieldInfo StateField = typeof(DroneMove).GetField("state", PrivateInstance);
    static readonly PropertyInfo CruiseProperty = typeof(DroneMove).GetProperty("CruiseAltitude", PrivateInstance);
    static DroneMove mover;
    static ClawDrone drone;
    static Transform wrongToy, wantedToy, box, returnSurface;
    static Vector3 returnPoint;
    static RunReport report;
    static PhaseReport phase;
    static StreamWriter samples;
    static readonly Dictionary<string, StateRange> ranges = new Dictionary<string, StateRange>();
    static int phaseIndex;
    static float readyAt, nextSampleAt, phaseFinishedAt = -1f;
    static double wallStarted;
    static bool running, finished;

    [Serializable]
    sealed class StateRange
    {
        public string state;
        public int samples;
        public float minRootY = float.PositiveInfinity, maxRootY = float.NegativeInfinity;
        public float minCable = float.PositiveInfinity, maxCable = float.NegativeInfinity;
        public float rootVerticalRange, cableRange;
        public Vector3 firstRootPosition;
        public float maxRootDisplacement;
    }

    [Serializable]
    sealed class PhaseReport
    {
        public string name, source, destination, result, error;
        public Vector3 destinationPoint, finalToyCentre;
        public float startedAt, elapsedSeconds, requiredOverheadAltitude;
        public float minFlightRootY = float.PositiveInfinity, minWinchWorkRootY = float.PositiveInfinity;
        public float maxWinchWorkRootDrift, planarPlacementError, finalBottomOffset;
        public bool taskCompleted, overheadFlightPassed, stationaryWinchWorkPassed, extendedForPick, extendedForPlace;
        public List<StateRange> states = new List<StateRange>();
        public List<string> events = new List<string>();
    }

    [Serializable]
    sealed class RunReport
    {
        public string projectRoot = Directory.GetCurrentDirectory();
        public string sourceScene, disposableScene, startedUtc, completedUtc, result, error;
        public string scope = "Direct DroneMove regression: wrong Teddy (2) to box 1, return it, then Teddy (14) to box 1. No speech/VLM calls.";
        public bool sourceSceneUnchanged, originalSceneRestored;
        public string sourceSceneSha256;
        public Vector3 replayDronePosition = new Vector3(.7f, 2.303447f, 2.9625f);
        public Quaternion replayDroneRotation = new Quaternion(0f, .997842f, 0f, -.06566f);
        public Quaternion replayReturnRotation = new Quaternion(0f, .994824f, 0f, .101612f);
        public List<PhaseReport> phases = new List<PhaseReport>();
    }

    static DroneOverheadVerification()
    {
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
        EditorApplication.update += Update;
    }

    [MenuItem("Tools/Robots/Check Overhead Transfer Setup")]
    public static void CheckSetup()
    {
        try
        {
            Scene scene = SceneManager.GetActiveScene();
            DroneMove candidate = SceneObjects<DroneMove>(scene).Single(d => d.gameObject.activeInHierarchy);
            ClawDrone hardware = candidate.GetComponent<ClawDrone>();
            Transform first = Named(scene, "Teddy (2)");
            Transform second = Named(scene, "Teddy (14)");
            Transform targetBox = Named(scene, "Grid_Unit_01");
            Collider floor = SceneObjects<Collider>(scene).Where(c => c.name == "Floor" && c.enabled && !c.isTrigger && c.gameObject.activeInHierarchy)
                .OrderByDescending(c => c.bounds.size.x * c.bounds.size.z).First();
            var text = new StringBuilder();
            text.AppendLine("Overhead transfer setup: " + scene.path);
            text.AppendLine("Floor height: " + floor.bounds.max.y.ToString("F4", CultureInfo.InvariantCulture));
            text.AppendLine("Preferred root height: " + (floor.bounds.max.y + candidate.cruiseHeight).ToString("F4", CultureInfo.InvariantCulture));
            text.AppendLine("Maximum cable length: " + hardware.maxCableLength.ToString("F3", CultureInfo.InvariantCulture));
            text.AppendLine("First toy: " + Hierarchy(first) + " | " + VisualBounds(first));
            text.AppendLine("Corrected toy: " + Hierarchy(second) + " | " + VisualBounds(second));
            text.AppendLine("Destination: " + Hierarchy(targetBox));
            text.AppendLine("Read-only setup inspection. Run the Play Mode regression for motion and collision validation.");
            Directory.CreateDirectory(RootFolder);
            File.WriteAllText(Path.Combine(RootFolder, "setup.txt"), text.ToString());
            Debug.Log("[Overhead verification] Setup found. Report: " + RootFolder + "/setup.txt");
        }
        catch (Exception e) { Debug.LogError("[Overhead verification] Setup check failed: " + e); }
    }

    [MenuItem("Tools/Robots/Verify Overhead Transfer (Play Mode)")]
    public static void RunRegression()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
        { FailToStart("Finish Play Mode and compilation first."); return; }
        Scene scene = SceneManager.GetActiveScene();
        if (SceneManager.sceneCount != 1 || !scene.IsValid() || string.IsNullOrEmpty(scene.path) || scene.isDirty)
        { FailToStart("Use one saved scene with no unsaved changes. The source will not be saved or overwritten by this test."); return; }
        string original = scene.path;
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        string directory = Path.Combine(RootFolder, stamp);
        string copy = "Assets/_Recovery/DroneOverheadVerification_" + stamp + ".unity";
        try
        {
            // Fail before changing the open scene if the required project objects are missing.
            Named(scene, "Teddy (2)"); Named(scene, "Teddy (14)"); Named(scene, "Grid_Unit_01");
            SceneObjects<DroneMove>(scene).Single(d => d.gameObject.activeInHierarchy);
            Directory.CreateDirectory(directory);
            Directory.CreateDirectory("Assets/_Recovery");
            SessionState.SetString(Prefix + "source", original);
            SessionState.SetString(Prefix + "copy", copy);
            SessionState.SetString(Prefix + "directory", directory);
            SessionState.SetString(Prefix + "sourceHash", Sha256(original));
            if (!EditorSceneManager.SaveScene(scene, copy, true)) throw new InvalidOperationException("Could not create the disposable scene copy.");
            Scene bench = EditorSceneManager.OpenScene(copy, OpenSceneMode.Single);
            PrepareBench(bench);
            if (!EditorSceneManager.SaveScene(bench)) throw new InvalidOperationException("Could not save the disposable verification scene.");
            SessionState.SetBool(Prefix + "restore", true);
            SessionState.SetBool(Prefix + "pending", true);
            SessionState.SetFloat(Prefix + "launchStarted", (float)EditorApplication.timeSinceStartup);
            finished = false;
            running = false;
            report = null;
            phase = null;
            EditorApplication.isPlaying = true;
            Debug.Log("[Overhead verification] Starting the isolated three-transfer regression. Output: " + directory);
        }
        catch (Exception e)
        {
            SessionState.SetBool(Prefix + "pending", false);
            SessionState.SetBool(Prefix + "running", false);
            if (SceneManager.GetActiveScene().path != original) EditorSceneManager.OpenScene(original, OpenSceneMode.Single);
            SessionState.SetBool(Prefix + "restore", false);
            Debug.LogError("[Overhead verification] Could not start: " + e);
            if (SessionState.GetBool(Prefix + "batch", false)) EditorApplication.Exit(1);
        }
    }

    // For an isolated project copy: Unity -batchmode -projectPath <copy> -executeMethod
    // DroneOverheadVerification.RunBatch -logFile <log>. Do not pass -quit: this asynchronous
    // regression exits itself after Play Mode completes and the saved source scene is restored.
    public static void RunBatch()
    {
        if (!Application.isBatchMode)
        { Debug.LogError("[Overhead verification] RunBatch is reserved for an isolated batch-mode editor."); return; }
        SessionState.SetBool(Prefix + "batch", true);
        try
        {
            string scenePath = "Assets/Scenes/1.unity";
            string[] arguments = Environment.GetCommandLineArgs();
            for (int i = 0; i < arguments.Length - 1; i++)
                if (arguments[i] == "-droneVerifyScene") scenePath = arguments[i + 1];
            if (!File.Exists(scenePath)) throw new FileNotFoundException("Verification scene was not found.", scenePath);
            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            RunRegression();
        }
        catch (Exception e)
        {
            Debug.LogError("[Overhead verification] Batch initialization failed: " + e);
            EditorApplication.Exit(1);
        }
    }

    static void FailToStart(string message)
    {
        Debug.LogWarning("[Overhead verification] " + message);
        if (SessionState.GetBool(Prefix + "batch", false)) EditorApplication.Exit(1);
    }

    static void PrepareBench(Scene scene)
    {
        // Remove service/interaction roots entirely so Awake cannot start audio, XR rig scripts or model work.
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            if (root.GetComponentInChildren<DroneMove>(true)) continue;
            if (IntegrationRoot(root))
                UnityEngine.Object.DestroyImmediate(root);
        }
        foreach (Transform target in SceneObjects<Transform>(scene))
            GameObjectUtility.RemoveMonoBehavioursWithMissingScript(target.gameObject);
        foreach (MonoBehaviour behaviour in SceneObjects<MonoBehaviour>(scene).ToArray())
            if (behaviour && !(behaviour is DroneMove) && !(behaviour is ClawDrone)) behaviour.enabled = false;
        foreach (Camera oldCamera in SceneObjects<Camera>(scene)) oldCamera.enabled = false;
        var view = new GameObject("Overhead Verification Camera");
        SceneManager.MoveGameObjectToScene(view, scene);
        Camera camera = view.AddComponent<Camera>();
        camera.stereoTargetEye = StereoTargetEyeMask.None;
        camera.transform.position = new Vector3(0f, 2.4f, -4.7f);
        camera.transform.LookAt(new Vector3(0f, .4f, .5f));
        camera.nearClipPlane = .03f;
        camera.farClipPlane = 50f;
        camera.fieldOfView = 65f;
        DroneMove testMover = SceneObjects<DroneMove>(scene).Single(d => d.gameObject.activeInHierarchy);
        testMover.transform.SetPositionAndRotation(new Vector3(.7f, 2.303447f, 2.9625f),
            new Quaternion(0f, .997842f, 0f, -.06566f));
        testMover.manualControl = false;
        testMover.gazeDwellSeconds = 0f;
        testMover.showGazeMeter = false;
        testMover.GetComponent<ClawDrone>().lookAtUser = false;
    }

    static bool IntegrationRoot(GameObject root)
    {
        if (root.name.IndexOf("Camera Rig", StringComparison.OrdinalIgnoreCase) >= 0 ||
            root.name == "VisionManager" || root.name == "VoiceManager" || root.name == "UserStudy" ||
            root.name == "Headset UI Wall" || root.name == "Study UI Settings") return true;
        // Names avoid dependencies on XR, speech and VLM assemblies in a minimal isolated fixture.
        return root.GetComponentsInChildren<MonoBehaviour>(true).Any(b => b &&
            (b.GetType().Name == "SceneVision" || b.GetType().Name == "VoiceManager" ||
             b.GetType().Name == "UserStudy" || b.GetType().Name == "OVRCameraRig"));
    }

    static void OnPlayModeChanged(PlayModeStateChange state)
    {
        if (state == PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(Prefix + "pending", false))
        {
            SessionState.SetBool(Prefix + "pending", false);
            SessionState.SetBool(Prefix + "running", true);
            // Update starts the runner on its next tick. An unrelated editor delayCall exception
            // must not strand a batch process before BeginRuntime runs.
        }
        else if (state == PlayModeStateChange.ExitingPlayMode && running && !finished)
            Finish(false, "Verification was interrupted before all three transfers completed.", false);
        // Update also restores the source after EnteredEditMode; no delayCall dependency.
    }

    static void BeginRuntime()
    {
        if (!EditorApplication.isPlaying || running) return;
        try
        {
            Scene scene = SceneManager.GetActiveScene();
            if (scene.path != SessionState.GetString(Prefix + "copy", "")) throw new InvalidOperationException("The disposable scene is not active.");
            mover = SceneObjects<DroneMove>(scene).Single(d => d.gameObject.activeInHierarchy);
            drone = mover.GetComponent<ClawDrone>();
            wrongToy = Named(scene, "Teddy (2)"); wantedToy = Named(scene, "Teddy (14)"); box = Named(scene, "Grid_Unit_01");
            returnSurface = SceneObjects<Collider>(scene).Where(c => c.name == "Floor" && c.enabled && !c.isTrigger && c.gameObject.activeInHierarchy)
                .OrderByDescending(c => c.bounds.size.x * c.bounds.size.z).First().transform;
            mover.StopsOnStare = false;
            mover.WaitsAfterTask = true;
            mover.TaskStatusChanged += OnStatus;
            report = new RunReport
            {
                sourceScene = SessionState.GetString(Prefix + "source", ""),
                disposableScene = scene.path,
                startedUtc = DateTime.UtcNow.ToString("O"),
                sourceSceneSha256 = SessionState.GetString(Prefix + "sourceHash", "")
            };
            string dir = SessionState.GetString(Prefix + "directory", RootFolder);
            samples = new StreamWriter(Path.Combine(dir, "motion.csv"), false, new UTF8Encoding(true)) { AutoFlush = true };
            samples.WriteLine("elapsed_s,phase,state,root_x,root_y,root_z,cable_length,cable_target,claw_hub_y,held,source_y,source_min_y");
            phaseIndex = -1; phase = null; phaseFinishedAt = -1f; finished = false; running = true;
            wallStarted = EditorApplication.timeSinceStartup;
            readyAt = Time.realtimeSinceStartup + 1.5f;
            nextSampleAt = 0f;
        }
        catch (Exception e) { Finish(false, "Runtime initialization failed: " + e); }
    }

    static void Update()
    {
        bool launchPending = SessionState.GetBool(Prefix + "pending", false) || SessionState.GetBool(Prefix + "running", false);
        if (!running && !finished && launchPending)
        {
            if (EditorApplication.isPlaying && !EditorApplication.isCompiling)
            {
                SessionState.SetBool(Prefix + "pending", false);
                SessionState.SetBool(Prefix + "running", true);
                BeginRuntime();
            }
            else if (EditorApplication.timeSinceStartup - SessionState.GetFloat(Prefix + "launchStarted", 0f) > 90d)
                Finish(false, "Play Mode startup exceeded 90 seconds; no runtime samples were produced.");
        }
        if (!EditorApplication.isPlayingOrWillChangePlaymode && SessionState.GetBool(Prefix + "restore", false) &&
            !SessionState.GetBool(Prefix + "pending", false) && !SessionState.GetBool(Prefix + "running", false))
        {
            RestoreEditorScene();
            return;
        }
        if (!running || finished || !EditorApplication.isPlaying || EditorApplication.isPaused) return;
        try
        {
            if (EditorApplication.timeSinceStartup - wallStarted > 240d)
            { Finish(false, "Regression exceeded 240 seconds."); return; }
            if (Time.realtimeSinceStartup < readyAt) return;
            if (phaseIndex < 0)
            {
                Bounds rest = ColliderBounds(wrongToy);
                returnPoint = new Vector3(rest.center.x, rest.min.y, rest.center.z);
                StartNextPhase();
            }
            if (finished || phase == null) return;
            if (Time.realtimeSinceStartup >= nextSampleAt)
            { Sample(); nextSampleAt = Time.realtimeSinceStartup + .05f; }
            if (phaseFinishedAt >= 0f && Time.realtimeSinceStartup >= phaseFinishedAt + .75f)
            {
                FinalizePhase();
                if (finished) return;
                StartNextPhase();
            }
        }
        catch (Exception e) { Finish(false, "Verification exception: " + e); }
    }

    static void StartNextPhase()
    {
        phaseIndex++;
        if (phaseIndex >= 3) { Finish(true, "All three overhead transfers completed with stationary winch pick/place."); return; }
        Transform toy = phaseIndex == 2 ? wantedToy : wrongToy;
        Transform place = phaseIndex == 1 ? returnSurface : box;
        Vector3 point = phaseIndex == 1 ? returnPoint : BoxFloor(box, toy);
        phase = new PhaseReport
        {
            name = new[] { "wrong_teddy_to_box_1", "return_wrong_teddy", "corrected_teddy_to_box_1" }[phaseIndex],
            source = toy.name, destination = place.name, destinationPoint = point, startedAt = Time.realtimeSinceStartup
        };
        report.phases.Add(phase);
        phaseFinishedAt = -1f;
        ranges.Clear();
        if (phaseIndex == 1)
        {
            // Replay the logged start-of-return heading, since this isolated fixture has no user
            // head for the preceding task's FaceUser action. This changes the fixture only.
            drone.transform.rotation = report.replayReturnRotation;
            Physics.SyncTransforms();
            phase.events.Add("Fixture replay: drone return heading from incident event 1281.");
        }
        // Match the correction flow: finishing the return immediately starts the corrected task.
        mover.WaitsAfterTask = phaseIndex != 1;
        if (!mover.TryStartTask(toy, place, point))
        { if (!finished) Finish(false, phase.name + " refused: " + mover.LastTaskError); return; }
        phase.requiredOverheadAltitude = CruiseProperty != null ? (float)CruiseProperty.GetValue(mover)
            : returnSurface.GetComponent<Collider>().bounds.max.y + mover.cruiseHeight;
        Debug.Log("[Overhead verification] " + phase.name + "; root must remain >= " + phase.requiredOverheadAltitude.ToString("F3") + " m.");
    }

    static void OnStatus(string status)
    {
        if (!running || finished || phase == null) return;
        phase.events.Add((Time.realtimeSinceStartup - phase.startedAt).ToString("F3", CultureInfo.InvariantCulture) + " s: " + status);
        if (status.StartsWith("Task failed:", StringComparison.Ordinal))
        { phase.error = status; Finish(false, phase.name + ": " + status); }
        else if (status == "Task completed")
        { phase.taskCompleted = true; phaseFinishedAt = Time.realtimeSinceStartup; }
    }

    static void Sample()
    {
        string state = StateField != null ? StateField.GetValue(mover).ToString() : "Unknown";
        Vector3 p = mover.transform.position;
        Transform toy = phaseIndex == 2 ? wantedToy : wrongToy;
        Bounds bounds = VisualBounds(toy);
        if (!ranges.TryGetValue(state, out StateRange range))
        { range = new StateRange { state = state }; ranges[state] = range; }
        if (range.samples == 0) range.firstRootPosition = p;
        range.maxRootDisplacement = Mathf.Max(range.maxRootDisplacement, Vector3.Distance(range.firstRootPosition, p));
        range.samples++;
        range.minRootY = Mathf.Min(range.minRootY, p.y); range.maxRootY = Mathf.Max(range.maxRootY, p.y);
        range.minCable = Mathf.Min(range.minCable, drone.CableLength); range.maxCable = Mathf.Max(range.maxCable, drone.CableLength);
        if (state == "FlyToSource" || state == "FlyToDestination") phase.minFlightRootY = Mathf.Min(phase.minFlightRootY, p.y);
        if (WinchState(state)) phase.minWinchWorkRootY = Mathf.Min(phase.minWinchWorkRootY, p.y);
        samples.WriteLine(string.Join(",", new[] {
            F(Time.realtimeSinceStartup - phase.startedAt), phase.name, state,
            F(p.x), F(p.y), F(p.z), F(drone.CableLength), F(drone.TargetCable), F(drone.clawHub.position.y),
            mover.HoldsObject ? "1" : "0", F(toy.position.y), F(bounds.min.y)
        }));
    }

    static bool WinchState(string state) => state == "LowerClaw" || state == "CloseClaw" || state == "RaiseClaw" ||
        state == "LowerToPlace" || state == "OpenClaw" || state == "RetractClaw";

    static void FinalizePhase()
    {
        phase.elapsedSeconds = Time.realtimeSinceStartup - phase.startedAt;
        foreach (StateRange range in ranges.Values)
        {
            range.rootVerticalRange = range.maxRootY - range.minRootY;
            range.cableRange = range.maxCable - range.minCable;
            if (WinchState(range.state)) phase.maxWinchWorkRootDrift = Mathf.Max(phase.maxWinchWorkRootDrift, range.maxRootDisplacement);
            if (range.state == "LowerClaw" && range.cableRange > .05f) phase.extendedForPick = true;
            if (range.state == "LowerToPlace" && range.cableRange > .05f) phase.extendedForPlace = true;
        }
        phase.states = ranges.Values.ToList();
        Transform toy = phaseIndex == 2 ? wantedToy : wrongToy;
        Bounds actual = VisualBounds(toy);
        phase.finalToyCentre = actual.center;
        phase.planarPlacementError = Vector2.Distance(new Vector2(actual.center.x, actual.center.z),
            new Vector2(phase.destinationPoint.x, phase.destinationPoint.z));
        phase.finalBottomOffset = actual.min.y - phase.destinationPoint.y;
        phase.overheadFlightPassed = phase.minFlightRootY >= phase.requiredOverheadAltitude - RootTolerance;
        phase.stationaryWinchWorkPassed = phase.minWinchWorkRootY >= phase.requiredOverheadAltitude - RootTolerance &&
            phase.maxWinchWorkRootDrift <= RootTolerance && phase.extendedForPick && phase.extendedForPlace;
        bool success = phase.taskCompleted && phase.overheadFlightPassed && phase.stationaryWinchWorkPassed &&
            phase.planarPlacementError < .2f && Mathf.Abs(phase.finalBottomOffset) < .12f;
        phase.result = success ? "passed" : "failed";
        if (!success) Finish(false, phase.name + " completed but did not meet overhead/stationary-winch/placement checks. See report and motion.csv.");
    }

    static void Finish(bool success, string detail, bool stopPlay = true)
    {
        if (finished) return;
        finished = true;
        running = false;
        SessionState.SetBool(Prefix + "running", false);
        SessionState.SetBool(Prefix + "pending", false);
        if (mover) mover.TaskStatusChanged -= OnStatus;
        samples?.Dispose(); samples = null;
        if (report == null) report = new RunReport { sourceScene = SessionState.GetString(Prefix + "source", "") };
        if (phase != null && !phase.taskCompleted)
        {
            phase.result = "failed";
            phase.error = detail;
            phase.elapsedSeconds = Time.realtimeSinceStartup - phase.startedAt;
            phase.states = ranges.Values.ToList();
        }
        report.result = success ? "passed" : "failed";
        report.error = detail;
        report.completedUtc = DateTime.UtcNow.ToString("O");
        foreach (PhaseReport item in report.phases)
        {
            // -1 means that an early failure left this phase unobserved; keep the artifact valid JSON.
            if (!float.IsFinite(item.minFlightRootY)) item.minFlightRootY = -1f;
            if (!float.IsFinite(item.minWinchWorkRootY)) item.minWinchWorkRootY = -1f;
        }
        report.sourceSceneUnchanged = File.Exists(report.sourceScene) && Sha256(report.sourceScene) == SessionState.GetString(Prefix + "sourceHash", "");
        string directory = SessionState.GetString(Prefix + "directory", RootFolder);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "report.json"), JsonUtility.ToJson(report, true));
        File.WriteAllText(Path.Combine(RootFolder, "latest-run.txt"), directory + Environment.NewLine);
        if (success) Debug.Log("[Overhead verification] PASSED. " + detail + " Report: " + directory);
        else Debug.LogError("[Overhead verification] FAILED. " + detail + " Report: " + directory);
        if (stopPlay && EditorApplication.isPlayingOrWillChangePlaymode) EditorApplication.isPlaying = false;
    }

    static void RestoreEditorScene()
    {
        string original = SessionState.GetString(Prefix + "source", "");
        bool passed = false;
        try
        {
            if (!string.IsNullOrEmpty(original) && File.Exists(original)) EditorSceneManager.OpenScene(original, OpenSceneMode.Single);
            string directory = SessionState.GetString(Prefix + "directory", RootFolder);
            string path = Path.Combine(directory, "report.json");
            if (File.Exists(path))
            {
                RunReport saved = JsonUtility.FromJson<RunReport>(File.ReadAllText(path));
                saved.originalSceneRestored = SceneManager.GetActiveScene().path == original;
                saved.sourceSceneUnchanged = Sha256(original) == SessionState.GetString(Prefix + "sourceHash", "");
                File.WriteAllText(path, JsonUtility.ToJson(saved, true));
                passed = saved.result == "passed" && saved.originalSceneRestored && saved.sourceSceneUnchanged;
            }
        }
        finally
        {
            SessionState.SetBool(Prefix + "restore", false); SessionState.SetBool(Prefix + "pending", false);
            if (SessionState.GetBool(Prefix + "batch", false)) EditorApplication.Exit(passed ? 0 : 1);
        }
    }

    static IEnumerable<T> SceneObjects<T>(Scene scene) where T : Component =>
        UnityEngine.Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None).Where(c => c.gameObject.scene == scene);
    static Transform Named(Scene scene, string name) => SceneObjects<Transform>(scene).Single(t => t.name == name && t.gameObject.activeInHierarchy);
    static string F(float value) => value.ToString("0.######", CultureInfo.InvariantCulture);
    static string Hierarchy(Transform target) => target.parent ? Hierarchy(target.parent) + "/" + target.name : target.name;
    static string Sha256(string path)
    {
        using (var hash = System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant();
    }
    static Bounds VisualBounds(Transform target)
    {
        Renderer[] parts = target.GetComponentsInChildren<Renderer>().Where(r => r.enabled && !(r is ParticleSystemRenderer)).ToArray();
        if (parts.Length == 0) return ColliderBounds(target);
        Bounds bounds = parts[0].bounds;
        foreach (Renderer part in parts.Skip(1)) bounds.Encapsulate(part.bounds);
        return bounds;
    }
    static Bounds ColliderBounds(Transform target)
    {
        Collider[] parts = target.GetComponentsInChildren<Collider>().Where(c => c.enabled && !c.isTrigger).ToArray();
        if (parts.Length == 0) throw new InvalidOperationException(target.name + " has no solid colliders.");
        Bounds bounds = parts[0].bounds;
        foreach (Collider part in parts.Skip(1)) bounds.Encapsulate(part.bounds);
        return bounds;
    }
    static Vector3 BoxFloor(Transform target, Transform ignore)
    {
        Bounds bounds = ColliderBounds(target);
        Vector3 above = new Vector3(bounds.center.x, bounds.max.y + .5f, bounds.center.z);
        RaycastHit[] hits = Physics.RaycastAll(above, Vector3.down, bounds.size.y + 1f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
            .Where(h => h.normal.y >= .5f && !h.collider.transform.IsChildOf(ignore)).OrderBy(h => h.distance).ToArray();
        if (hits.Length == 0) throw new InvalidOperationException("Cannot find the box's inside floor.");
        return hits[0].point;
    }
}
