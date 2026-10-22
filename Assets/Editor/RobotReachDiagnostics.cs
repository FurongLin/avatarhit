// LEGACY (ground robot / humanoid avatar): disabled - the voice tasks now drive the claw drone
// (DroneMove + ClawDrone). Add LEGACY_GROUND_ROBOT to Player Settings > Scripting Define Symbols to restore.
#if LEGACY_GROUND_ROBOT
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

[InitializeOnLoad]
public static class RobotReachDiagnostics
{
    static RobotReachDiagnostics() { EditorApplication.delayCall += Pending; }
    static void Pending()
    {
        if (!File.Exists("Temp/RobotReach.request") || EditorApplication.isPlayingOrWillChangePlaymode) return;
        File.Delete("Temp/RobotReach.request");
        Run();
    }

    [MenuItem("Tools/Robots/Diagnose Arm Reach")]
    public static void Run()
    {
        MobileManipulator original = UnityEngine.Object.FindObjectsByType<MobileManipulator>(FindObjectsSortMode.None)
            .FirstOrDefault(r => r.IsReady);
        if (!original) return;
        Scene scene = EditorSceneManager.NewPreviewScene();
        try
        {
            var report = new Report { samples = new Sample[4] };
            for (int sample = 0; sample < 4; sample++)
            {
                GameObject copy = UnityEngine.Object.Instantiate(original.gameObject);
                SceneManager.MoveGameObjectToScene(copy, scene);
                copy.hideFlags = HideFlags.HideAndDontSave;
                var mover = copy.GetComponent<RobotMove>();
                if (mover) mover.enabled = false;
                var robot = copy.GetComponent<MobileManipulator>();
                robot.enabled = false;
                robot.checkEnvironment = false;
                robot.preventSelfCollision = true;
                float y = sample == 0 ? .34f : sample == 1 ? .14f : sample == 2 ? .1f : .8f;
                Vector3 localGoal = new Vector3(-.55f, y, .55f);
                Vector3 goal = robot.transform.TransformPoint(localGoal);
                Quaternion rotation = robot.transform.rotation * Quaternion.LookRotation(
                    sample == 2 ? Vector3.down : new Vector3(-1f, 0f, 1f),
                    sample == 2 ? Vector3.forward : Vector3.up);
                var move = typeof(MobileManipulator).GetMethod("MoveArm", BindingFlags.Instance | BindingFlags.NonPublic);
                string blocked = "";
                for (int step = 0; step < 160; step++)
                {
                    robot.ReachTo(goal, rotation);
                    move.Invoke(robot, new object[] { .05f });
                    if (robot.MotionStatus.Contains("stopped")) blocked = robot.MotionStatus;
                }
                report.samples[sample] = new Sample {
                    goal = localGoal, positionError = Vector3.Distance(robot.toolTip.position, goal),
                    rotationError = Quaternion.Angle(robot.toolTip.rotation, rotation), blocker = blocked,
                    actualAngles = robot.joints.Select(j => j.actualAngle).ToArray()
                };
                UnityEngine.Object.DestroyImmediate(copy);
            }
            File.WriteAllText("Temp/RobotReach.report.json", JsonUtility.ToJson(report, true));
        }
        catch (Exception exception) { File.WriteAllText("Temp/RobotReach.report.json", exception.ToString()); }
        finally { EditorSceneManager.ClosePreviewScene(scene); }
    }
    [Serializable] class Report { public Sample[] samples; }
    [Serializable] class Sample
    {
        public Vector3 goal;
        public float positionError, rotationError;
        public string blocker;
        public float[] actualAngles;
    }
}
#endif
