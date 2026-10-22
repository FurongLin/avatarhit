using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// Editor-only wiring: route SceneVision voice tasks to the claw drone instead of the ground robot.
public static class DroneSceneIntegration
{
    [MenuItem("Tools/Robots/Connect Drone to Voice Tasks")]
    public static void Connect()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogWarning("[Drone integration] Exit Play Mode before changing scene wiring.");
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

            // Accept a drone generated before ClawDrone/DroneMove existed.
            var drones = UnityEngine.Object.FindObjectsByType<ClawDrone>(FindObjectsInactive.Include,
                FindObjectsSortMode.None).Where(d => d.gameObject.scene == scene).Select(d => d.gameObject)
                .Concat(scene.GetRootGameObjects().Where(g => g.name.StartsWith("ClawDroneRobot") && g.transform.Find("DroneBody")))
                .Distinct().ToArray();
            if (drones.Length == 0)
                throw new InvalidOperationException("No drone found. Use Tools/Generate Claw Drone Robot first.");
            if (drones.Length > 1)
                throw new InvalidOperationException("More than one claw drone exists. Keep one drone before connecting.");
            GameObject root = drones[0];
            if ((root.transform.lossyScale - Vector3.one).sqrMagnitude > 0.00001f)
                throw new InvalidOperationException("Drone and its parents must have unit scale.");

            Undo.IncrementCurrentGroup();
            undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Connect drone to voice tasks");
            Undo.RecordObject(root, "Activate drone");
            root.SetActive(true);

            ClawDrone drone = root.GetComponent<ClawDrone>();
            if (drone == null) drone = Undo.AddComponent<ClawDrone>(root);
            Undo.RegisterFullObjectHierarchyUndo(root, "Bind drone");
            if (!drone.Bind())
                throw new InvalidOperationException("Drone hierarchy is incomplete (needs DroneBody/WinchOrigin, ClawHub, FingerPivot_0..2/LowerTip).");
            if (vision.captureCamera != null) drone.user = vision.captureCamera.transform;

            DroneMove mover = root.GetComponent<DroneMove>();
            if (mover == null) mover = Undo.AddComponent<DroneMove>(root);
            Undo.RecordObject(mover, "Configure drone tasks");
            mover.drone = drone;
            if (vision.captureCamera != null) mover.player = vision.captureCamera.transform;
            Undo.RecordObject(vision, "Route vision tasks to drone");
            vision.robotMove = mover;

            // The legacy ground robot and humanoid scripts are compiled out; park their objects.
            foreach (GameObject legacy in scene.GetRootGameObjects().Where(g => g.name == "MobileManipulator" || g.name == "AvatarRoot"))
            {
                Undo.RecordObject(legacy, "Disable legacy robot");
                legacy.SetActive(false);
            }
            EditorUtility.SetDirty(drone);
            EditorUtility.SetDirty(mover);
            EditorUtility.SetDirty(vision);
            PrefabUtility.RecordPrefabInstancePropertyModifications(vision);
            EditorSceneManager.MarkSceneDirty(scene);
            Undo.CollapseUndoOperations(undoGroup);
            Selection.activeGameObject = root;
            Debug.Log("[Drone integration] Connected " + root.name + " to SceneVision. Save the scene to keep it.");
        }
        catch (Exception exception)
        {
            if (undoGroup >= 0) Undo.RevertAllDownToGroup(undoGroup);
            Debug.LogWarning("[Drone integration] " + exception.Message);
        }
    }
}
