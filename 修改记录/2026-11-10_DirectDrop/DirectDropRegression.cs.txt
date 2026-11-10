using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class DirectDropRegression
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly List<Case> results = new List<Case>();
    [Serializable] public class CheckResult { public string name; public bool passed; public string detail; }
    [Serializable] public class Case { public string name; public List<CheckResult> checks = new List<CheckResult>(); public List<string> statuses = new List<string>(); public Vector3 beforeRelease, afterRelease, afterPhysics; }
    [Serializable] public class Report { public string scope = "Synthetic Unity physics; direct production placement-state entry, not end-to-end flight or VLM"; public string utc; public bool passed; public List<Case> cases; public string exception; }

    static void Set(object value, string field, object data, bool optional = false)
    {
        var info = value.GetType().GetField(field, Flags);
        if (info == null && optional) return;
        if (info == null) throw new MissingFieldException(value.GetType().Name, field);
        info.SetValue(value, data);
    }
    static object Call(object value, string method, params object[] args) => value.GetType().GetMethod(method, Flags).Invoke(value, args);
    static string State(DroneMove mover) => typeof(DroneMove).GetField("state", Flags).GetValue(mover).ToString();
    static void State(DroneMove mover, string name) => Set(mover, "state", Enum.Parse(typeof(DroneMove).GetNestedType("State", BindingFlags.NonPublic), name));
    static void Check(Case test, string name, bool passed, string detail = "") => test.checks.Add(new CheckResult { name = name, passed = passed, detail = detail });
    static Transform Child(Transform parent, string name, Vector3 local)
    {
        var t = new GameObject(name).transform; t.SetParent(parent, false); t.localPosition = local; return t;
    }
    static GameObject Cube(string name, Transform parent, Vector3 position, Vector3 scale)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube); go.name = name; go.transform.SetParent(parent, true); go.transform.position = position; go.transform.localScale = scale; return go;
    }

    public static void Run()
    {
        var report = new Report { utc = DateTime.UtcNow.ToString("o"), cases = results };
        int exit = 1;
        try
        {
            Physics.simulationMode = SimulationMode.Script;
            RunCase("box wall blocks lowering", "wall", false);
            RunCase("previous toy blocks lowering", "toy", false);
            RunCase("clear normal lowering", null, false);
            RunCase("cancel held toy at current pose", null, true);
            report.passed = results.All(c => c.checks.All(x => x.passed));
            exit = report.passed ? 0 : 2;
        }
        catch (Exception ex) { report.exception = ex.ToString(); Debug.LogException(ex); }
        string root = Directory.GetParent(Application.dataPath).Parent.FullName;
        File.WriteAllText(Path.Combine(root, "physics-report.json"), JsonUtility.ToJson(report, true));
        Debug.Log("[DirectDropRegression] " + (report.passed ? "PASS" : "FAIL") + "; cases=" + results.Count + "; checks=" + results.Sum(c => c.checks.Count));
        EditorApplication.Exit(exit);
    }

    static void RunCase(string name, string obstacle, bool cancel)
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var test = new Case { name = name }; results.Add(test);
        var floor = Cube("Floor", null, new Vector3(0f, -.05f, 0f), new Vector3(8f, .1f, 8f));
        var box = new GameObject("NumberedBox").transform;
        Cube("InsideFloor", box, new Vector3(0f, .025f, 0f), new Vector3(.8f, .05f, .8f));
        Collider blocker = null;
        if (obstacle == "wall")
            blocker = Cube("Right_Wall", box, new Vector3(.08f, .45f, 0f), new Vector3(.05f, .8f, .7f)).GetComponent<Collider>();
        if (obstacle == "toy")
        {
            var old = Cube("PreviousToy", null, new Vector3(0f, .25f, 0f), new Vector3(.35f, .4f, .35f));
            old.AddComponent<Rigidbody>().mass = 2f;
            blocker = old.GetComponent<Collider>();
        }
        var originalParent = new GameObject("Toys").transform;
        var toy = Cube("HeldToy", originalParent, new Vector3(2f, .1f, 0f), Vector3.one * .2f);
        Rigidbody body = toy.AddComponent<Rigidbody>(); body.mass = .3f; body.useGravity = true;
        Vector3 original = toy.transform.position;
        var root = new GameObject("Drone").transform; root.position = new Vector3(0f, 2f, 0f);
        var shell = Child(root, "DroneBody", Vector3.zero);
        Child(shell, "WinchOrigin", Vector3.zero);
        var hub = Child(root, "ClawHub", new Vector3(0f, -.5f, 0f));
        for (int i = 0; i < 3; i++) Child(Child(hub, "FingerPivot_" + i, Vector3.zero), "LowerTip", new Vector3(0f, -.1f, 0f));
        Child(hub, "ClawTip", new Vector3(0f, -.2f, 0f));
        var hardware = root.gameObject.AddComponent<ClawDrone>(); hardware.hoverBob = 0f; hardware.lookAtUser = false;
        if (!hardware.Bind()) throw new Exception("Synthetic drone binding failed");
        var mover = root.gameObject.AddComponent<DroneMove>(); mover.drone = hardware; mover.manualControl = false; mover.WaitsAfterTask = false;
        mover.TaskStatusChanged += status => test.statuses.Add(status);
        var geometry = new RobotGraspGeometry(toy.transform, body);
        if (!geometry.IsUsable) throw new Exception(geometry.Error);
        Set(mover, "source", toy.transform); Set(mover, "body", body); Set(mover, "destination", box);
        Set(mover, "graspGeometry", geometry); Set(mover, "originalParent", originalParent); Set(mover, "originalScale", toy.transform.localScale);
        Set(mover, "originalGravity", true); Set(mover, "originalKinematic", false); Set(mover, "grabbed", true); Set(mover, "released", false);
        Set(mover, "surfacePoint", new Vector3(0f, .05f, 0f)); Set(mover, "placeHub", new Vector3(0f, .46f, 0f));
        body.isKinematic = true; body.useGravity = false;
        toy.transform.SetParent(hub, true); toy.transform.position = new Vector3(0f, 1.2f, 0f);
        Set(hardware, "actualGrip", 0f); hardware.gripperOpen = 0f; hardware.cableLength = 1.4f;
        Physics.SyncTransforms();
        test.beforeRelease = toy.transform.position;
        if (cancel)
        {
            State(mover, "FlyToDestination"); mover.CancelTask("test cancellation");
            test.afterRelease = toy.transform.position;
            Check(test, "cancel retains current world position", Vector3.Distance(test.beforeRelease, test.afterRelease) < .0001f);
            Check(test, "cancel is no longer busy", !mover.IsBusy);
            Check(test, "cancel still reports cancellation failure", test.statuses.Any(s => s.StartsWith("Task failed:")));
        }
        else
        {
            object[] args = { null }; bool clear = (bool)Call(mover, "PlacementPathClear", args);
            Check(test, "expected sweep detection", clear == (obstacle == null), "reason=" + args[0]);
            State(mover, "FlyToDestination"); Call(mover, "UpdateFlyToDestination");
            if (obstacle != null)
            {
                Check(test, "blocked lowering begins opening", State(mover) == "OpenClaw", State(mover));
                Check(test, "winch freezes at current cable", Mathf.Abs(hardware.cableLength - hardware.CableLength) < .0001f);
            }
            else
            {
                Check(test, "clear path starts normal lowering", State(mover) == "LowerToPlace", State(mover));
                Set(hardware, "actualCable", hardware.TargetCable); Call(hardware, "LateUpdate"); Physics.SyncTransforms();
                Call(mover, "UpdateLowerToPlace");
                Check(test, "normal lowering then opens", State(mover) == "OpenClaw", State(mover));
                test.beforeRelease = toy.transform.position;
            }
            Set(hardware, "actualGrip", 1f); Call(mover, "UpdateOpenClaw");
            test.afterRelease = toy.transform.position;
            Check(test, "release preserves current pose", Vector3.Distance(test.beforeRelease, test.afterRelease) < .0001f);
            Check(test, "release proceeds to retract", State(mover) == "RetractClaw", State(mover));
            Set(hardware, "actualCable", hardware.TargetCable); Call(mover, "UpdateRetractClaw");
            Check(test, "drop task completes", !mover.IsBusy && test.statuses.Contains("Task completed"));
            Check(test, "drop has no task failed event", !test.statuses.Any(s => s.StartsWith("Task failed:")));
        }
        Check(test, "toy detached from claw", toy.transform.parent == originalParent);
        Check(test, "dynamic gravity restored", body.useGravity && !body.isKinematic);
        Check(test, "not rolled back to original position", Vector3.Distance(toy.transform.position, original) > 1f);
        Check(test, "colliders remain enabled", toy.GetComponent<Collider>().enabled && (blocker == null || blocker.enabled));
        float releaseY = toy.transform.position.y;
        for (int i = 0; i < 150; i++) Physics.Simulate(.02f);
        test.afterPhysics = toy.transform.position;
        Check(test, "physics produces a downward fall", toy.transform.position.y < releaseY - .01f || obstacle == null && !cancel);
        Check(test, "remains near destination after physics", new Vector2(toy.transform.position.x, toy.transform.position.z).magnitude < .8f,
            toy.transform.position.ToString("F3"));
        Check(test, "no physical fall through room floor", toy.GetComponent<Collider>().bounds.min.y >= -.02f);
        Debug.Log("[DirectDropRegression] " + name + ": " + test.checks.Count(c => c.passed) + "/" + test.checks.Count);
    }
}
