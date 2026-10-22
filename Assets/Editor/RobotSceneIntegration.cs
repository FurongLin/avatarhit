// LEGACY (ground robot / humanoid avatar): disabled - the voice tasks now drive the claw drone
// (DroneMove + ClawDrone). Add LEGACY_GROUND_ROBOT to Player Settings > Scripting Define Symbols to restore.
#if LEGACY_GROUND_ROBOT
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

// Editor-only wiring. Operates on the loaded scene so unsaved room/robot edits survive.
[InitializeOnLoad]
public static class RobotSceneIntegration
{
    const string RequestPath = "Temp/RobotIntegration.request";
    const string ReportPath = "Temp/RobotIntegration.report.json";

    static RobotSceneIntegration()
    {
        EditorApplication.delayCall += ProcessRequest;
    }

    static void ProcessRequest()
    {
        if (!File.Exists(RequestPath)) return;
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            WriteReport(false, "Exit Play Mode, then use Tools/Robots/Connect Robot to Voice Tasks.");
            return;
        }
        File.Delete(RequestPath);
        Connect();
    }

    [MenuItem("Tools/Robots/Connect Robot to Voice Tasks")]
    public static void Connect()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            WriteReport(false, "Exit Play Mode before changing scene wiring.");
            return;
        }
        int undoGroup = -1;
        try
        {
            Scene scene = SceneManager.GetActiveScene();
            var visions = UnityEngine.Object.FindObjectsByType<SceneVision>(FindObjectsInactive.Include,
                FindObjectsSortMode.None).Where(v => v.gameObject.scene == scene).ToArray();
            if (visions.Length != 1)
                throw new InvalidOperationException("Expected one SceneVision in the active scene; found " + visions.Length);
            SceneVision vision = visions[0];
            var robots = UnityEngine.Object.FindObjectsByType<MobileManipulator>(FindObjectsInactive.Include,
                FindObjectsSortMode.None).Where(r => r.gameObject.scene == scene).ToArray();
            if (robots.Length > 1)
                throw new InvalidOperationException("More than one MobileManipulator exists. Keep one robot before connecting.");

            Undo.IncrementCurrentGroup();
            undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Connect mobile robot to voice tasks");
            MobileManipulator robot = robots.FirstOrDefault();
            bool created = false;
            if (robot == null)
            {
                // A missing-script instance may still have its user-built geometry.
                GameObject existing = scene.GetRootGameObjects().FirstOrDefault(g =>
                    g.name == "MobileManipulator" && g.transform.Find("RobotGeometry_v2") != null);
                var root = existing != null ? existing : new GameObject("MobileManipulator");
                if (existing == null)
                {
                    Undo.RegisterCreatedObjectUndo(root, "Create mobile robot");
                    var oldMover = UnityEngine.Object.FindObjectsByType<AvatarMove>(FindObjectsInactive.Include,
                        FindObjectsSortMode.None).FirstOrDefault(m => m.gameObject.scene == scene);
                    if (oldMover != null) root.transform.SetPositionAndRotation(oldMover.transform.position,
                        oldMover.transform.rotation);
                }
                robot = Undo.AddComponent<MobileManipulator>(root);
                created = true;
            }
            if ((robot.transform.lossyScale - Vector3.one).sqrMagnitude > 0.00001f)
                throw new InvalidOperationException("Robot and its parents must have unit scale. Existing scale was preserved.");

            if (!robot.IsReady)
            {
                // Preserve a previous unbound model instead of deleting user-built parts.
                Transform previous = robot.transform.Find("RobotGeometry_v2");
                if (previous != null)
                {
                    Undo.RecordObject(previous.gameObject, "Preserve previous robot geometry");
                    previous.name = "PreviousRobotGeometry";
                    previous.gameObject.SetActive(false);
                    var serialized = new SerializedObject(robot);
                    serialized.FindProperty("generated").objectReferenceValue = null;
                    serialized.ApplyModifiedProperties();
                }
                robot.Build();
            }
            Undo.RecordObject(robot.gameObject, "Activate robot");
            robot.gameObject.SetActive(true);
            Undo.RecordObject(robot, "Assign robot user camera");
            if (vision.captureCamera != null) robot.user = vision.captureCamera.transform;

            NavMeshAgent agent = robot.GetComponent<NavMeshAgent>();
            if (agent == null) agent = Undo.AddComponent<NavMeshAgent>(robot.gameObject);
            Undo.RecordObject(agent, "Configure robot navigation");
            // Use the room's existing baked agent type; do not rebuild or replace its NavMesh.
            agent.agentTypeID = 0;
            agent.radius = 0.5f;
            agent.height = 0.7f;
            agent.baseOffset = 0f;
            agent.speed = 1f;
            agent.acceleration = 4f;
            agent.angularSpeed = 120f;
            agent.stoppingDistance = 0.05f;
            agent.autoBraking = true;
            agent.updatePosition = true;
            agent.updateRotation = true;
            agent.enabled = true;

            Rigidbody body = robot.GetComponent<Rigidbody>();
            if (body == null) body = Undo.AddComponent<Rigidbody>(robot.gameObject);
            Undo.RecordObject(body, "Configure kinematic robot body");
            body.isKinematic = true;
            body.useGravity = false;

            RobotMove mover = robot.GetComponent<RobotMove>();
            if (mover == null) mover = Undo.AddComponent<RobotMove>(robot.gameObject);
            Undo.RecordObject(mover, "Configure robot tasks");
            mover.robot = robot;
            mover.agent = agent;
            if (vision.captureCamera != null) mover.player = vision.captureCamera.transform;
            Undo.RecordObject(vision, "Route vision tasks to robot");
            vision.robotMove = mover;

            foreach (var old in UnityEngine.Object.FindObjectsByType<AvatarMove>(FindObjectsInactive.Include,
                FindObjectsSortMode.None).Where(m => m.gameObject.scene == scene))
            {
                Undo.RecordObject(old.gameObject, "Disable replaced avatar");
                old.gameObject.SetActive(false);
                PrefabUtility.RecordPrefabInstancePropertyModifications(old.gameObject);
            }
            foreach (var drone in UnityEngine.Object.FindObjectsByType<DroneMove>(FindObjectsInactive.Include,
                FindObjectsSortMode.None).Where(d => d.gameObject.scene == scene))
            {
                Undo.RecordObject(drone.gameObject, "Disable replaced drone");
                drone.gameObject.SetActive(false);
            }
            EditorUtility.SetDirty(robot);
            EditorUtility.SetDirty(mover);
            EditorUtility.SetDirty(vision);
            PrefabUtility.RecordPrefabInstancePropertyModifications(robot);
            PrefabUtility.RecordPrefabInstancePropertyModifications(mover);
            PrefabUtility.RecordPrefabInstancePropertyModifications(vision);
            EditorSceneManager.MarkSceneDirty(scene);
            Undo.CollapseUndoOperations(undoGroup);
            bool saved = !string.IsNullOrEmpty(scene.path) && EditorSceneManager.SaveScene(scene);
            WriteReport(true, "Connected " + robot.name + " in " + scene.path + "; created=" + created +
                "; sceneSaved=" + saved + "; robotReady=" + robot.IsReady);
        }
        catch (Exception exception)
        {
            if (undoGroup >= 0) Undo.RevertAllDownToGroup(undoGroup);
            WriteReport(false, exception.ToString());
        }
    }

    [Serializable]
    class Report { public bool success; public string message; }
    static void WriteReport(bool success, string message)
    {
        Directory.CreateDirectory("Temp");
        File.WriteAllText(ReportPath, JsonUtility.ToJson(new Report { success = success, message = message }, true));
        if (success) Debug.Log("[Robot integration] " + message);
        else Debug.LogWarning("[Robot integration] " + message);
    }
}
#endif
