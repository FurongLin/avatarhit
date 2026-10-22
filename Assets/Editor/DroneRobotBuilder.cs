#if UNITY_EDITOR
using UnityEngine;
using UnityEditor;

public static class DroneRobotGeneratorEditor
{
    [MenuItem("Tools/Generate Claw Drone Robot")]
    public static void GenerateClawDrone()
    {
        // 如果场景里已经有同名物体，先清理或创建新实例
        GameObject rootGo = new GameObject("ClawDroneRobot");
        Undo.RegisterCreatedObjectUndo(rootGo, "Generate Claw Drone Robot");

        // 放置在当前 Scene 视图视野中心或原点上方
        if (SceneView.lastActiveSceneView != null)
        {
            rootGo.transform.position = SceneView.lastActiveSceneView.pivot;
        }
        else
        {
            rootGo.transform.position = new Vector3(0f, 1.5f, 0f);
        }

        Transform root = rootGo.transform;
        float cableLength = 0.4f;
        float fingerOpenAngle = -30f; // 负值向外张开，与 ClawDrone.fingerOpenAngle 一致

        // 1. 初始化材质（自动兼容 URP 与 Built-in）
        Shader litShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        Shader unlitShader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");

        Material darkMat = new Material(litShader) { name = "Drone_Dark", color = new Color(0.2f, 0.22f, 0.25f) };
        Material bodyMat = new Material(litShader) { name = "Drone_Body", color = new Color(0.9f, 0.92f, 0.95f) };
        Material screenMat = new Material(litShader) { name = "Drone_Screen", color = new Color(0.05f, 0.05f, 0.08f) };
        Material cyanGlowMat = new Material(unlitShader) { name = "Drone_CyanGlow", color = new Color(0f, 0.95f, 1f) };
        Material clawMat = new Material(litShader) { name = "Drone_Claw", color = new Color(0.95f, 0.6f, 0.1f) };

        // 2. 无人机机身根节点
        Transform bodyRoot = new GameObject("DroneBody").transform;
        bodyRoot.SetParent(root, false);

        CreatePart(PrimitiveType.Cylinder, "Chassis", bodyRoot,
            Vector3.zero, Vector3.zero, new Vector3(0.5f, 0.08f, 0.5f), bodyMat);
        CreatePart(PrimitiveType.Sphere, "TopDome", bodyRoot,
            new Vector3(0, 0.05f, 0), Vector3.zero, new Vector3(0.35f, 0.12f, 0.35f), darkMat);

        // 3. 四个机臂与十字螺旋桨
        Vector3[] armDirs = {
            new Vector3(1, 0, 1).normalized,
            new Vector3(-1, 0, 1).normalized,
            new Vector3(1, 0, -1).normalized,
            new Vector3(-1, 0, -1).normalized
        };

        for (int i = 0; i < 4; i++)
        {
            Vector3 armPos = armDirs[i] * 0.28f;
            Quaternion armRot = Quaternion.LookRotation(armDirs[i]);
            CreatePart(PrimitiveType.Cube, $"Arm_{i}", bodyRoot,
                armPos, armRot.eulerAngles, new Vector3(0.05f, 0.03f, 0.35f), darkMat);

            Transform rotorPivot = new GameObject($"RotorPivot_{i}").transform;
            rotorPivot.SetParent(bodyRoot, false);
            rotorPivot.localPosition = armDirs[i] * 0.45f + Vector3.up * 0.04f;

            CreatePart(PrimitiveType.Cube, "Blade_A", rotorPivot,
                Vector3.zero, Vector3.zero, new Vector3(0.32f, 0.008f, 0.035f), cyanGlowMat);
            CreatePart(PrimitiveType.Cube, "Blade_B", rotorPivot,
                Vector3.zero, new Vector3(0, 90, 0), new Vector3(0.32f, 0.008f, 0.035f), cyanGlowMat);
        }

        // 4. 机器人屏幕头 (Robot Screen Head)
        Transform screenHead = new GameObject("RobotScreenHead").transform;
        screenHead.SetParent(bodyRoot, false);
        screenHead.localPosition = new Vector3(0, 0.16f, 0.18f);

        CreatePart(PrimitiveType.Cube, "HeadCasing", screenHead,
            Vector3.zero, Vector3.zero, new Vector3(0.32f, 0.22f, 0.2f), bodyMat);
        CreatePart(PrimitiveType.Cube, "ScreenFace", screenHead,
            new Vector3(0, 0, 0.095f), Vector3.zero, new Vector3(0.28f, 0.18f, 0.02f), screenMat);

        // 发光电子眼 (左/右)
        CreatePart(PrimitiveType.Cube, "LeftEye", screenHead,
            new Vector3(-0.065f, 0.01f, 0.105f), Vector3.zero, new Vector3(0.05f, 0.07f, 0.01f), cyanGlowMat);
        CreatePart(PrimitiveType.Cube, "RightEye", screenHead,
            new Vector3(0.065f, 0.01f, 0.105f), Vector3.zero, new Vector3(0.05f, 0.07f, 0.01f), cyanGlowMat);

        // 顶部小天线
        CreatePart(PrimitiveType.Cylinder, "AntennaRod", screenHead,
            new Vector3(0, 0.15f, 0), Vector3.zero, new Vector3(0.015f, 0.05f, 0.015f), darkMat);
        CreatePart(PrimitiveType.Sphere, "AntennaTip", screenHead,
            new Vector3(0, 0.21f, 0), Vector3.zero, new Vector3(0.04f, 0.04f, 0.04f), cyanGlowMat);

        // 5. 底部卷扬机出口与三指抓钩 (Claw)
        Transform winchOrigin = new GameObject("WinchOrigin").transform;
        winchOrigin.SetParent(bodyRoot, false);
        winchOrigin.localPosition = new Vector3(0, -0.08f, 0);

        Transform clawHub = new GameObject("ClawHub").transform;
        clawHub.SetParent(root, false);
        clawHub.localPosition = new Vector3(0, -0.08f - cableLength, 0);

        CreatePart(PrimitiveType.Sphere, "ClawBase", clawHub,
            Vector3.zero, Vector3.zero, new Vector3(0.12f, 0.08f, 0.12f), clawMat);

        for (int i = 0; i < 3; i++)
        {
            Transform fingerPivot = new GameObject($"FingerPivot_{i}").transform;
            fingerPivot.SetParent(clawHub, false);
            fingerPivot.localRotation = Quaternion.Euler(fingerOpenAngle, i * 120f, 0);

            CreatePart(PrimitiveType.Cube, "UpperPhalanx", fingerPivot,
                new Vector3(0, -0.07f, 0.06f), new Vector3(20f, 0, 0), new Vector3(0.025f, 0.14f, 0.025f), darkMat);
            CreatePart(PrimitiveType.Cube, "LowerTip", fingerPivot,
                new Vector3(0, -0.16f, 0.06f), new Vector3(-25f, 0, 0), new Vector3(0.02f, 0.10f, 0.02f), clawMat);
        }

        // 6. 吊索缆绳 LineRenderer
        LineRenderer cable = rootGo.AddComponent<LineRenderer>();
        cable.useWorldSpace = false;
        cable.positionCount = 2;
        cable.startWidth = 0.015f;
        cable.endWidth = 0.015f;
        cable.sharedMaterial = darkMat;
        cable.SetPosition(0, winchOrigin.localPosition);
        cable.SetPosition(1, clawHub.localPosition);

        // 7. 飞行/抓钩控制与语音任务组件；再用 Tools/Robots/Connect Drone to Voice Tasks 接入 SceneVision
        Undo.AddComponent<ClawDrone>(rootGo).Bind();
        Undo.AddComponent<DroneMove>(rootGo);

        // 生成后自动在 Hierarchy 中选中该机器人
        Selection.activeGameObject = rootGo;
    }

    private static Transform CreatePart(PrimitiveType type, string partName, Transform parent, Vector3 localPos, Vector3 localEuler, Vector3 localScale, Material mat)
    {
        GameObject go = GameObject.CreatePrimitive(type);
        go.name = partName;

        Collider col = go.GetComponent<Collider>();
        if (col != null) Object.DestroyImmediate(col);

        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        go.transform.localEulerAngles = localEuler;
        go.transform.localScale = localScale;

        if (mat != null)
        {
            go.GetComponent<Renderer>().sharedMaterial = mat;
        }
        return go.transform;
    }
}
#endif