// LEGACY (ground robot / humanoid avatar): disabled - the voice tasks now drive the claw drone
// (DroneMove + ClawDrone). Add LEGACY_GROUND_ROBOT to Player Settings > Scripting Define Symbols to restore.
#if LEGACY_GROUND_ROBOT
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// Edit-mode checks do not start voice, VLM requests, navigation, or a play session.
[InitializeOnLoad]
public static class RobotIntegrationVerification
{
    static RobotIntegrationVerification() { EditorApplication.delayCall += RunPending; }

    static void RunPending()
    {
        if (!File.Exists("Temp/RobotVerification.request") || EditorApplication.isPlayingOrWillChangePlaymode) return;
        if (File.Exists("Temp/RobotIntegration.request"))
        {
            EditorApplication.delayCall += RunPending;
            return;
        }
        File.Delete("Temp/RobotVerification.request");
        try { Run(); }
        catch (Exception exception) { Debug.LogException(exception); }
    }

    [MenuItem("Tools/Robots/Check Robot Task Setup")]
    public static void Run()
    {
        var robot = UnityEngine.Object.FindObjectsByType<MobileManipulator>(FindObjectsSortMode.None).FirstOrDefault();
        var vision = UnityEngine.Object.FindObjectsByType<SceneVision>(FindObjectsSortMode.None).FirstOrDefault();
        var report = new Report();
        report.robotReady = robot != null && robot.IsReady;
        report.visionConnected = robot != null && vision != null && vision.robotMove is RobotMove mover &&
            mover.robot == robot && mover.agent != null;
        report.cameraPreserved = vision != null && vision.captureCamera != null;
        if (!report.robotReady) { Write(report); return; }
        Scene preview = EditorSceneManager.NewPreviewScene();
        GameObject copy = UnityEngine.Object.Instantiate(robot.gameObject);
        SceneManager.MoveGameObjectToScene(copy, preview);
        copy.hideFlags = HideFlags.HideAndDontSave;
        robot = copy.GetComponent<MobileManipulator>();
        Quaternion[] rotations = robot.joints.Select(j => j.pivot.localRotation).ToArray();
        try
        {
            float[] start = robot.joints.Select(j => j.actualAngle).ToArray();
            report.samples = new Sample[3];
            for (int test = 0; test < 3; test++)
            {
                float[] targetAngles = (float[])start.Clone();
                targetAngles[0] = Mathf.Clamp(start[0] + (test - 1) * 20f, robot.joints[0].min, robot.joints[0].max);
                targetAngles[1] = Mathf.Clamp(start[1] + (test == 1 ? 12f : -8f), robot.joints[1].min, robot.joints[1].max);
                targetAngles[2] = Mathf.Clamp(start[2] - 15f, robot.joints[2].min, robot.joints[2].max);
                for (int i = 0; i < 6; i++) robot.joints[i].pivot.localRotation =
                    Quaternion.AngleAxis(targetAngles[i], robot.joints[i].axis);
                Vector3 goal = robot.toolTip.position;
                Quaternion rotation = robot.toolTip.rotation;
                for (int i = 0; i < 6; i++)
                {
                    robot.joints[i].actualAngle = start[i];
                    robot.joints[i].pivot.localRotation = rotations[i];
                }
                bool restored = true, limits = true;
                // Apply each solved target as the next FK seed. This checks IK mathematics,
                // not collision acceptance; normal motion still uses the controller's guard.
                for (int iteration = 0; iteration < 5; iteration++)
                {
                    Quaternion[] before = robot.joints.Select(j => j.pivot.localRotation).ToArray();
                    robot.ReachTo(goal, rotation);
                    for (int i = 0; i < 6; i++)
                    {
                        var joint = robot.joints[i];
                        restored &= Quaternion.Angle(before[i], joint.pivot.localRotation) < .01f;
                        limits &= joint.angle >= joint.min && joint.angle <= joint.max;
                        joint.actualAngle = joint.angle;
                        joint.pivot.localRotation = Quaternion.AngleAxis(joint.actualAngle, joint.axis);
                    }
                }
                report.samples[test] = new Sample {
                    positionError = Vector3.Distance(goal, robot.toolTip.position),
                    rotationError = Quaternion.Angle(rotation, robot.toolTip.rotation),
                    trialTransformsRestored = restored, withinLimits = limits
                };
            }
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(preview);
        }
        Write(report);
    }

    [Serializable] class Report
    {
        public bool robotReady, visionConnected, cameraPreserved;
        public Sample[] samples;
    }
    [Serializable] class Sample
    {
        public float positionError, rotationError;
        public bool trialTransformsRestored, withinLimits;
    }
    static void Write(Report report)
    {
        File.WriteAllText("Temp/RobotVerification.report.json", JsonUtility.ToJson(report, true));
    }
}
#endif
