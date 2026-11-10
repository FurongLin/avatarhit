// Assets/Editor/KidsRoomBuilder.cs
// 菜单: Tools > Kids Room > Generate Scene
// 一键生成一个堆满玩具的儿童房 (URP Lit 材质, 自动回退到 Standard),
// 并保存为 Assets/Scenes/KidsRoom.unity 和 Assets/KidsRoom/KidsRoom.prefab。
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using PT = UnityEngine.PrimitiveType;

public static class KidsRoomBuilder
{
    // 房间尺寸 (米): x 宽, z 深, y 高。原点在地板中心。
    const float W = 9f;
    const float D = 8f;
    const float H = 3.4f;

    const string Root = "Assets/KidsRoom";
    const string MatDir = Root + "/Materials";
    const string SceneDir = "Assets/Scenes";
    const string ScenePath = SceneDir + "/KidsRoom.unity";
    const string PrefabPath = Root + "/KidsRoom.prefab";

    // 玩具是否带 Rigidbody (运行时可以被推倒/碰撞)；static readonly 而不是 const，关掉时的分支编译器不报"不可达"
    static readonly bool PhysicsToys = true;

    static Dictionary<string, Material> matCache;
    static System.Random rng;
    static List<Vector3> placed; // (x, z, 半径)

    static readonly string[] PaletteHex =
    {
        "#E94B4B", "#F5A623", "#F8D81C", "#6CC24A",
        "#3CC8B4", "#4A90E2", "#A66BE8", "#FF86B0"
    };

    // ------------------------------------------------------------------
    //  菜单入口
    // ------------------------------------------------------------------
    [MenuItem("Tools/Kids Room/Generate Scene")]
    public static void Generate()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

        EnsureFolder(Root);
        EnsureFolder(MatDir);
        EnsureFolder(SceneDir);

        matCache = new Dictionary<string, Material>();
        rng = new System.Random(2024);
        placed = new List<Vector3>();

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        var room = new GameObject("KidsRoom").transform;
        BuildShell(room);
        BuildFurniture(room);
        BuildDecor(room);
        BuildToys(room);
        BuildLighting(room);

        PrefabUtility.SaveAsPrefabAssetAndConnect(room.gameObject, PrefabPath, InteractionMode.AutomatedAction);
        BuildCamera();

        EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Selection.activeObject = AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath);
        Debug.Log("[KidsRoom] 已生成: " + ScenePath + " 和 " + PrefabPath);
    }

    [MenuItem("Tools/Kids Room/Open Scene")]
    public static void OpenScene()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        EditorSceneManager.OpenScene(ScenePath);
    }

    // ------------------------------------------------------------------
    //  房间外壳: 地板、墙、门、天花板、踢脚线
    // ------------------------------------------------------------------
    static void BuildShell(Transform root)
    {
        var s = Group("Shell", root);
        Color wall = C("#FFF0D6"), band = C("#BDE3F2"), wood = C("#D8A66A"), white = C("#FFFFFF");

        P(PT.Cube, "Floor", s, V(0, -0.05f, 0), V(W, 0.1f, D), wood, smooth: 0.35f);

        NoShadow(P(PT.Cube, "BackWall", s, V(0, H / 2, D / 2 + 0.05f), V(W + 0.2f, H, 0.1f), wall));
        NoShadow(P(PT.Cube, "LeftWall", s, V(-W / 2 - 0.05f, H / 2, 0), V(0.1f, H, D), wall));
        NoShadow(P(PT.Cube, "RightWall", s, V(W / 2 + 0.05f, H / 2, 0), V(0.1f, H, D), wall));

        // 前墙带一个普通门洞。
        float fz = -D / 2 - 0.05f;
        float doorX = 3.0f;
        float doorW = 1.0f;
        float leftW = doorX - doorW / 2f + W / 2f;
        float rightW = W / 2f - (doorX + doorW / 2f);
        NoShadow(P(PT.Cube, "FrontWallL", s, V(-W / 2f + leftW / 2f, H / 2f, fz), V(leftW, H, 0.1f), wall));
        NoShadow(P(PT.Cube, "FrontWallR", s, V(doorX + doorW / 2f + rightW / 2f, H / 2f, fz), V(rightW, H, 0.1f), wall));
        NoShadow(P(PT.Cube, "FrontWallTop", s, V(doorX, 2.7f, fz), V(doorW, H - 2.0f, 0.1f), wall));
        P(PT.Cube, "Door", s, V(doorX, 1f, fz), V(0.98f, 2f, 0.06f), C("#3FB7A8"));
        P(PT.Sphere, "DoorKnob", s, V(doorX + 0.38f, 1f, -D / 2 + 0.01f), V(0.07f, 0.07f, 0.07f), C("#F2C94C"), smooth: 0.8f, collider: false);

        // 天花板: 单面 Quad, 朝下, 不投影, 这样从上方看进房间不会被挡住
        var ceil = P(PT.Quad, "Ceiling", s, V(0, H, 0), V(W, D, 1), C("#FFFFFF"), V(-90, 0, 0), collider: false);
        NoShadow(ceil);
        // 但要有碰撞体 (10 cm 厚, 在天花板上方): 无人机靠它量出天花板高度, 没有它会飞出房间
        var ceilCollider = ceil.AddComponent<BoxCollider>();
        ceilCollider.center = V(0, 0, 0.05f);
        ceilCollider.size = V(1, 1, 0.1f);

        // 墙裙 (下半截蓝色)
        P(PT.Cube, "BandBack", s, V(0, 0.5f, D / 2 - 0.01f), V(W, 1f, 0.02f), band, collider: false);
        P(PT.Cube, "BandLeft", s, V(-W / 2 + 0.01f, 0.5f, 0), V(0.02f, 1f, D), band, collider: false);
        P(PT.Cube, "BandRight", s, V(W / 2 - 0.01f, 0.5f, 0), V(0.02f, 1f, D), band, collider: false);
        // 腰线
        P(PT.Cube, "RailBack", s, V(0, 1f, D / 2 - 0.015f), V(W, 0.05f, 0.03f), white, collider: false);
        P(PT.Cube, "RailLeft", s, V(-W / 2 + 0.015f, 1f, 0), V(0.03f, 0.05f, D), white, collider: false);
        P(PT.Cube, "RailRight", s, V(W / 2 - 0.015f, 1f, 0), V(0.03f, 0.05f, D), white, collider: false);
        // 踢脚线
        P(PT.Cube, "SkirtBack", s, V(0, 0.06f, D / 2 - 0.015f), V(W, 0.12f, 0.03f), white, collider: false);
        P(PT.Cube, "SkirtLeft", s, V(-W / 2 + 0.015f, 0.06f, 0), V(0.03f, 0.12f, D), white, collider: false);
        P(PT.Cube, "SkirtRight", s, V(W / 2 - 0.015f, 0.06f, 0), V(0.03f, 0.12f, D), white, collider: false);
    }

    // ------------------------------------------------------------------
    //  家具: 床、书桌、椅子、书架、玩具箱
    // ------------------------------------------------------------------
    static void BuildFurniture(Transform root)
    {
        var f = Group("Furniture", root);
        Color wood = C("#C98B4B"), lightWood = C("#EBC892"), white = C("#FFFFFF");
        Color blue = C("#7BB6E8");

        // ---- 床 (靠左墙, 床头朝后墙) ----
        var bed = Group("Bed", f);
        AddStationaryBody(bed);
        P(PT.Cube, "Frame", bed, V(-3.75f, 0.3f, 2.65f), V(1.2f, 0.3f, 2.2f), blue);
        P(PT.Cube, "Mattress", bed, V(-3.75f, 0.55f, 2.65f), V(1.1f, 0.2f, 2.0f), white);
        P(PT.Cube, "Headboard", bed, V(-3.75f, 0.75f, 3.75f), V(1.2f, 0.8f, 0.1f), blue);
        P(PT.Cube, "Footboard", bed, V(-3.75f, 0.5f, 1.55f), V(1.2f, 0.5f, 0.08f), blue);
        foreach (float dx in new[] { -0.55f, 0.55f })
            foreach (float z in new[] { 1.60f, 3.70f })
                P(PT.Cube, "Leg", bed, V(-3.75f + dx, 0.075f, z), V(0.1f, 0.15f, 0.1f), wood);
        P(PT.Cube, "Blanket", bed, V(-3.75f, 0.68f, 2.2f), V(1.14f, 0.06f, 1.3f), C("#FF86B0"));
        P(PT.Sphere, "Pillow", bed, V(-3.75f, 0.72f, 3.4f), V(0.55f, 0.16f, 0.38f), C("#FFF4A8"));
        Teddy(bed, -3.75f, 3.0f, 180f, C("#B5733E"), 1f, 0.65f);

        // ---- 书桌 (靠右墙, 窗户下面) ----
        var desk = Group("Desk", f);
        AddStationaryBody(desk);
        P(PT.Cube, "Top", desk, V(4.05f, 0.7f, 2.5f), V(0.7f, 0.05f, 1.4f), lightWood);
        foreach (float dx in new[] { -0.3f, 0.3f })
            foreach (float dz in new[] { -0.62f, 0.62f })
                P(PT.Cube, "Leg", desk, V(4.05f + dx, 0.35f, 2.5f + dz), V(0.06f, 0.7f, 0.06f), wood);
        P(PT.Cube, "Book1", desk, V(4.05f, 0.745f, 2.1f), V(0.28f, 0.04f, 0.2f), C("#4A90E2"), V(0, 15, 0), collider: false);
        P(PT.Cube, "Book2", desk, V(4.05f, 0.785f, 2.1f), V(0.25f, 0.04f, 0.18f), C("#E94B4B"), V(0, -10, 0), collider: false);
        P(PT.Cube, "Paper", desk, V(3.95f, 0.728f, 2.65f), V(0.21f, 0.004f, 0.3f), white, V(0, 20, 0), collider: false);
        P(PT.Cylinder, "PencilCup", desk, V(4.15f, 0.775f, 2.95f), V(0.09f, 0.05f, 0.09f), C("#3CC8B4"), collider: false);
        string[] pencilCols = { "#E94B4B", "#F8D81C", "#4A90E2" };
        for (int i = 0; i < 3; i++)
            P(PT.Cylinder, "Pencil", desk, V(4.15f + (i - 1) * 0.02f, 0.86f, 2.95f), V(0.012f, 0.06f, 0.012f),
              C(pencilCols[i]), V(10f * (i - 1), 0, 8f * (i - 1)), collider: false);

        // ---- 椅子 ----
        var chair = Group("Chair", f);
        AddStationaryBody(chair);
        Color orange = C("#F5A623");
        P(PT.Cube, "Seat", chair, V(3.35f, 0.42f, 2.5f), V(0.42f, 0.05f, 0.42f), orange);
        P(PT.Cube, "Back", chair, V(3.16f, 0.68f, 2.5f), V(0.05f, 0.45f, 0.42f), orange);
        foreach (float dx in new[] { -0.18f, 0.18f })
            foreach (float dz in new[] { -0.18f, 0.18f })
                P(PT.Cube, "Leg", chair, V(3.35f + dx, 0.2f, 2.5f + dz), V(0.04f, 0.4f, 0.04f), wood);

        // ---- 书架 (靠后墙) ----
        var shelf = Group("Bookshelf", f);
        AddStationaryBody(shelf);
        float sx = 0.8f, sz = 3.83f;
        P(PT.Cube, "SideL", shelf, V(sx - 0.7f, 0.8f, sz), V(0.04f, 1.6f, 0.3f), wood);
        P(PT.Cube, "SideR", shelf, V(sx + 0.7f, 0.8f, sz), V(0.04f, 1.6f, 0.3f), wood);
        float[] ys = { 0.02f, 0.55f, 1.08f, 1.58f };
        foreach (float y in ys)
            P(PT.Cube, "Shelf", shelf, V(sx, y, sz), V(1.4f, 0.04f, 0.3f), wood);
        for (int lvl = 0; lvl < 3; lvl++)
        {
            float top = ys[lvl] + 0.02f;
            float cx = sx - 0.64f;
            while (cx < sx + 0.58f)
            {
                float w = Rand(0.04f, 0.09f);
                float h = Rand(0.2f, 0.42f);
                P(PT.Cube, "Book", shelf, V(cx + w / 2f, top + h / 2f, sz), V(w, h, 0.22f), Pick(), collider: false);
                cx += w + 0.005f;
            }
        }

        // ---- 玩具箱 (盖子半开, 里面溢出玩具) ----
        var chest = Group("ToyChest", f);
        AddStationaryBody(chest);
        P(PT.Cube, "Box", chest, V(-1.0f, 0.25f, 3.65f), V(0.9f, 0.5f, 0.5f), C("#E94B4B"));
        P(PT.Cube, "Lid", chest, V(-1.0f, 0.727f, 3.794f), V(0.92f, 0.05f, 0.5f), C("#F5A623"), V(65, 0, 0));
        P(PT.Cube, "Stripe", chest, V(-1.0f, 0.25f, 3.395f), V(0.9f, 0.08f, 0.02f), C("#F8D81C"), collider: false);
        P(PT.Sphere, "PlushBall", chest, V(-1.2f, 0.55f, 3.65f), V(0.26f, 0.26f, 0.26f), C("#FF86B0"), collider: false);
        P(PT.Sphere, "PlushBall", chest, V(-0.85f, 0.55f, 3.60f), V(0.22f, 0.22f, 0.22f), C("#4A90E2"), collider: false);
        P(PT.Cube, "StuffedBlock", chest, V(-1.05f, 0.58f, 3.75f), V(0.18f, 0.18f, 0.18f), C("#6CC24A"), V(20, 30, 10), collider: false);
    }

    // ------------------------------------------------------------------
    //  装饰: 地毯、窗户、星星、云朵、小旗、气球、海报、懒人沙发
    // ------------------------------------------------------------------
    static void BuildDecor(Transform root)
    {
        var d = Group("Decor", root);

        // 彩虹圆形地毯 (三层同心圆)
        P(PT.Cylinder, "RugOuter", d, V(0.2f, 0.005f, -0.1f), V(3.4f, 0.005f, 3.4f), C("#FF86B0"), collider: false, smooth: 0.05f);
        P(PT.Cylinder, "RugMid", d, V(0.2f, 0.008f, -0.1f), V(2.6f, 0.005f, 2.6f), C("#FFE29A"), collider: false, smooth: 0.05f);
        P(PT.Cylinder, "RugInner", d, V(0.2f, 0.011f, -0.1f), V(1.8f, 0.005f, 1.8f), C("#8FD3F4"), collider: false, smooth: 0.05f);

        // 右墙窗户
        float wx = W / 2f - 0.015f;
        P(PT.Cube, "WindowGlass", d, V(wx, 1.7f, 1.4f), V(0.02f, 1.1f, 1.3f), C("#9AD7FF"), collider: false, emissive: true);
        Color fr = C("#FFFFFF");
        P(PT.Cube, "FrameTop", d, V(wx - 0.01f, 2.27f, 1.4f), V(0.05f, 0.06f, 1.42f), fr, collider: false);
        P(PT.Cube, "FrameBottom", d, V(wx - 0.01f, 1.13f, 1.4f), V(0.05f, 0.06f, 1.42f), fr, collider: false);
        P(PT.Cube, "FrameL", d, V(wx - 0.01f, 1.7f, 0.71f), V(0.05f, 1.2f, 0.06f), fr, collider: false);
        P(PT.Cube, "FrameR", d, V(wx - 0.01f, 1.7f, 2.09f), V(0.05f, 1.2f, 0.06f), fr, collider: false);
        P(PT.Cube, "BarV", d, V(wx - 0.01f, 1.7f, 1.4f), V(0.05f, 1.2f, 0.04f), fr, collider: false);
        P(PT.Cube, "BarH", d, V(wx - 0.01f, 1.7f, 1.4f), V(0.05f, 0.04f, 1.38f), fr, collider: false);

        // 左墙星星
        for (int i = 0; i < 8; i++)
        {
            float z = Rand(0.2f, 2.2f), y = Rand(1.4f, 2.7f), sz = Rand(0.1f, 0.2f);
            P(PT.Cube, "StarA", d, V(-W / 2 + 0.015f, y, z), V(0.02f, sz, sz), C("#F8D81C"), collider: false);
            P(PT.Cube, "StarB", d, V(-W / 2 + 0.015f, y, z), V(0.02f, sz, sz), C("#F8D81C"), V(45, 0, 0), collider: false);
        }

        // 后墙云朵 (书架上方)
        foreach (var c in new[] { V(0.8f, 2.1f, 0), V(0.55f, 2.0f, 0), V(1.1f, 2.0f, 0), V(0.8f, 1.95f, 0) })
            P(PT.Sphere, "Cloud", d, V(c.x, c.y, D / 2 - 0.03f), V(0.4f, 0.25f, 0.04f), C("#FFFFFF"), collider: false);

        // 后墙海报 (床头上方)
        P(PT.Cube, "PosterFrame", d, V(-3.7f, 1.8f, D / 2 - 0.02f), V(0.8f, 0.6f, 0.03f), C("#FFFFFF"), collider: false);
        P(PT.Cube, "PosterSky", d, V(-3.7f, 1.8f, D / 2 - 0.04f), V(0.7f, 0.5f, 0.02f), C("#8FD3F4"), collider: false);
        P(PT.Sphere, "PosterSun", d, V(-3.55f, 1.9f, D / 2 - 0.055f), V(0.15f, 0.15f, 0.02f), C("#F8D81C"), collider: false);
        P(PT.Sphere, "PosterHill", d, V(-3.8f, 1.6f, D / 2 - 0.055f), V(0.5f, 0.25f, 0.02f), C("#6CC24A"), collider: false);

        // 后墙彩旗 (下垂的菱形)
        for (float x = -4.0f; x <= 4.01f; x += 0.32f)
        {
            float t = x / 4.1f;
            float y = 2.62f - 0.18f * (1f - t * t);
            P(PT.Cube, "Flag", d, V(x, y, D / 2 - 0.03f), V(0.17f, 0.17f, 0.01f), Pick(), V(0, 0, 45), collider: false);
        }

        // 气球 (飘在空中)
        for (int i = 0; i < 6; i++)
        {
            float x = Rand(-3.7f, 3.7f), z = Rand(-3.2f, 3.2f), y = Rand(2.35f, 2.85f);
            P(PT.Sphere, "Balloon", d, V(x, y, z), V(0.34f, 0.4f, 0.34f), Pick(), collider: false, smooth: 0.8f);
            P(PT.Cylinder, "String", d, V(x, y - 0.7f, z), V(0.005f, 0.5f, 0.005f), C("#FFFFFF"), collider: false);
        }

        // 懒人沙发 (前左角)
        Register(-3.7f, -3.1f, 0.6f);
        var bean = Toy("Beanbag", d, -3.7f, -3.1f, 20f);
        AddStationaryBody(bean);
        P(PT.Sphere, "Beanbag", bean, V(0, 0.3f, 0), V(0.95f, 0.6f, 0.95f), C("#F5A623"), smooth: 0.1f);
        P(PT.Sphere, "BeanbagPillow", bean, V(0.12f, 0.58f, 0.1f), V(0.35f, 0.12f, 0.3f), C("#FFF4A8"), collider: false);
    }

    // ------------------------------------------------------------------
    //  玩具: 满地都是
    // ------------------------------------------------------------------
    static void BuildToys(Transform root)
    {
        var t = Group("Toys", root);
        float x, z;
        int i;

        // 大型物件尽量放在边缘，不占 Avatar 的主要活动区。
        Register(-2.8f, 2.9f, 0.55f);
        DollHouse(t, -2.8f, 2.9f, 170f);

        if (TryPlace(0.55f, out x, out z)) Train(t, x, z, Rand(0f, 360f));

        // 明确保留的多种对象。名字只表示物体本身，不带任务语义。
        for (i = 0; i < 3; i++)
            if (TryPlace(0.28f, out x, out z)) Airplane(t, x, z, Rand(0f, 360f), Pick());

        string[] fur = { "#B5733E", "#E8B4C8", "#F0D9A8", "#9C6B3C" };
        for (i = 0; i < 4; i++)
            if (TryPlace(i == 0 ? 0.38f : 0.27f, out x, out z))
                Teddy(t, x, z, Rand(0f, 360f), C(fur[i]), i == 0 ? 1.5f : 1f);

        for (i = 0; i < 5; i++)
            if (TryPlace(0.22f, out x, out z)) Car(t, x, z, Rand(0f, 360f), Pick());

        for (i = 0; i < 3; i++)
            if (TryPlace(0.18f, out x, out z)) Duck(t, x, z, Rand(0f, 360f));

        for (i = 0; i < 3; i++)
            if (TryPlace(0.22f, out x, out z)) Robot(t, x, z, Rand(0f, 360f), Pick());

        for (i = 0; i < 3; i++)
            if (TryPlace(0.18f, out x, out z)) Flashlight(t, x, z, Rand(0f, 360f), Pick());

        for (i = 0; i < 5; i++)
            if (TryPlace(0.12f, out x, out z)) Apple(t, x, z, Pick());

        for (i = 0; i < 7; i++)
        {
            float r = Rand(0.07f, 0.14f);
            if (TryPlace(r + 0.04f, out x, out z)) Ball(t, x, z, r, Pick());
        }

        for (i = 0; i < 12; i++)
        {
            float bs = Rand(0.08f, 0.13f);
            if (TryPlace(bs * 1.25f, out x, out z))
                Block(t, x, GroundY(x, z) + 0.002f, z, bs, Pick(), Rand(0f, 90f));
        }

        for (i = 0; i < 10; i++)
            if (TryPlace(0.13f, out x, out z))
                Brick(t, x, GroundY(x, z) + 0.002f, z, Rand(0f, 360f), Pick());

        for (i = 0; i < 4; i++)
            if (TryPlace(0.10f, out x, out z)) Top(t, x, z, Pick());

        for (i = 0; i < 3; i++)
            if (TryPlace(0.18f, out x, out z)) Plate(t, x, z, Pick());

        for (i = 0; i < 4; i++)
            if (TryPlace(0.13f, out x, out z)) Bottle(t, x, z, Pick());

        for (i = 0; i < 4; i++)
            if (TryPlace(0.14f, out x, out z)) Cup(t, x, z, Pick());

        // 一个普通托盘，里面只是放若干不同玩具，不带任何任务标签。
        if (TryPlace(0.55f, out x, out z)) Tray(t, x, z, Rand(0f, 360f));

        // 继续保留原场景中的一些小物件。
        for (i = 0; i < 2; i++)
            if (TryPlace(0.30f, out x, out z)) Dominos(t, x, z, Rand(0f, 360f));

        for (i = 0; i < 3; i++)
            if (TryPlace(0.12f, out x, out z)) Crayons(t, x, z);
    }

    // ------------------------------------------------------------------
    //  各种玩具的构造
    // ------------------------------------------------------------------
    static void Airplane(Transform parent, float x, float z, float yRot, Color c)
    {
        var t = Toy("Airplane", parent, x, z, yRot);
        Color light = Color.Lerp(c, Color.white, 0.45f);
        P(PT.Cube, "Body", t, V(0, 0.10f, 0), V(0.36f, 0.07f, 0.08f), c, smooth: 0.65f);
        P(PT.Cube, "Wing", t, V(-0.02f, 0.10f, 0), V(0.12f, 0.035f, 0.46f), light, collider: false, smooth: 0.6f);
        P(PT.Cube, "Tail", t, V(-0.16f, 0.15f, 0), V(0.08f, 0.12f, 0.04f), c, collider: false);
        P(PT.Cylinder, "Nose", t, V(0.20f, 0.10f, 0), V(0.06f, 0.035f, 0.06f), C("#D8DDE3"), V(0, 0, 90), collider: false);
        AddBody(t, 0.22f);
    }

    static void Flashlight(Transform parent, float x, float z, float yRot, Color c)
    {
        var t = Toy("Flashlight", parent, x, z, yRot);
        P(PT.Cylinder, "Body", t, V(0, 0.055f, 0), V(0.07f, 0.16f, 0.07f), c, V(0, 0, 90), smooth: 0.65f);
        P(PT.Cylinder, "Head", t, V(0.17f, 0.055f, 0), V(0.10f, 0.05f, 0.10f), C("#D8DDE3"), V(0, 0, 90), collider: false);
        P(PT.Cylinder, "Lens", t, V(0.225f, 0.055f, 0), V(0.075f, 0.012f, 0.075f), C("#FFF4B8"), V(0, 0, 90), collider: false, emissive: true);
        AddBody(t, 0.18f);
    }

    static void Apple(Transform parent, float x, float z, Color c)
    {
        var t = Toy("Apple", parent, x, z, Rand(0f, 360f));
        P(PT.Sphere, "Body", t, V(0, 0.09f, 0), V(0.16f, 0.16f, 0.16f), c, smooth: 0.75f);
        P(PT.Cylinder, "Stem", t, V(0, 0.19f, 0), V(0.018f, 0.045f, 0.018f), C("#6B4A2F"), collider: false);
        P(PT.Sphere, "Leaf", t, V(0.045f, 0.205f, 0), V(0.075f, 0.025f, 0.04f), C("#5FAE4A"), V(0, 25, 20), collider: false);
        AddBody(t, 0.16f);
    }

    static void Plate(Transform parent, float x, float z, Color c)
    {
        var t = Toy("Plate", parent, x, z, Rand(0f, 360f));
        P(PT.Cylinder, "Plate", t, V(0, 0.018f, 0), V(0.30f, 0.018f, 0.30f), c, smooth: 0.75f);
        P(PT.Cylinder, "Inner", t, V(0, 0.032f, 0), V(0.22f, 0.008f, 0.22f), Color.Lerp(c, Color.white, 0.5f), collider: false, smooth: 0.75f);
        AddBody(t, 0.15f);
    }

    static void Bottle(Transform parent, float x, float z, Color c)
    {
        var t = Toy("Bottle", parent, x, z, Rand(0f, 360f));
        P(PT.Cylinder, "Body", t, V(0, 0.13f, 0), V(0.12f, 0.13f, 0.12f), c, smooth: 0.72f);
        P(PT.Cylinder, "Neck", t, V(0, 0.285f, 0), V(0.06f, 0.045f, 0.06f), c, collider: false, smooth: 0.72f);
        P(PT.Cylinder, "Cap", t, V(0, 0.345f, 0), V(0.065f, 0.018f, 0.065f), C("#F2F2F2"), collider: false);
        AddBody(t, 0.20f);
    }

    static void Cup(Transform parent, float x, float z, Color c)
    {
        var t = Toy("Cup", parent, x, z, Rand(0f, 360f));
        P(PT.Cylinder, "Body", t, V(0, 0.09f, 0), V(0.16f, 0.09f, 0.16f), c, smooth: 0.7f);
        P(PT.Sphere, "Handle", t, V(0.11f, 0.10f, 0), V(0.09f, 0.10f, 0.045f), c, collider: false, smooth: 0.7f);
        P(PT.Sphere, "Hole", t, V(0.115f, 0.10f, 0), V(0.045f, 0.055f, 0.05f), C("#FFF0D6"), collider: false);
        AddBody(t, 0.16f);
    }

    static void Tray(Transform parent, float x, float z, float yRot)
    {
        var t = Toy("Tray", parent, x, z, yRot);
        Color tray = C("#EBC892");
        P(PT.Cube, "Base", t, V(0, 0.035f, 0), V(0.95f, 0.05f, 0.60f), tray, smooth: 0.45f);
        P(PT.Cube, "EdgeL", t, V(-0.46f, 0.10f, 0), V(0.04f, 0.12f, 0.60f), tray, collider: false);
        P(PT.Cube, "EdgeR", t, V(0.46f, 0.10f, 0), V(0.04f, 0.12f, 0.60f), tray, collider: false);
        P(PT.Cube, "EdgeF", t, V(0, 0.10f, 0.28f), V(0.90f, 0.12f, 0.04f), tray, collider: false);
        P(PT.Cube, "EdgeB", t, V(0, 0.10f, -0.28f), V(0.90f, 0.12f, 0.04f), tray, collider: false);

        // 托盘内只是普通几何玩具，避免加入任何任务语义。
        P(PT.Sphere, "Ball", t, V(-0.25f, 0.16f, 0.08f), V(0.18f, 0.18f, 0.18f), C("#4A90E2"), collider: false, smooth: 0.7f);
        P(PT.Cube, "Block", t, V(0.02f, 0.14f, -0.08f), V(0.16f, 0.16f, 0.16f), C("#F8D81C"), V(0, 20, 0), collider: false);
        P(PT.Cylinder, "Cup", t, V(0.28f, 0.16f, 0.06f), V(0.14f, 0.10f, 0.14f), C("#FF86B0"), collider: false, smooth: 0.7f);
        AddBody(t, 0.9f);
    }

    static void Teddy(Transform parent, float x, float z, float yRot, Color fur, float scale = 1f, float y = -1f)
    {
        var t = Toy("Teddy", parent, x, z, yRot, y);
        Color light = Color.Lerp(fur, Color.white, 0.55f);
        Color black = C("#222222");
        P(PT.Sphere, "Body", t, V(0, 0.15f, 0), V(0.30f, 0.30f, 0.28f), fur, smooth: 0.1f);
        P(PT.Sphere, "Head", t, V(0, 0.37f, 0.02f), V(0.22f, 0.21f, 0.21f), fur, smooth: 0.1f);
        P(PT.Sphere, "EarL", t, V(-0.08f, 0.47f, 0.0f), V(0.08f, 0.08f, 0.04f), fur, collider: false, smooth: 0.1f);
        P(PT.Sphere, "EarR", t, V(0.08f, 0.47f, 0.0f), V(0.08f, 0.08f, 0.04f), fur, collider: false, smooth: 0.1f);
        P(PT.Sphere, "Snout", t, V(0, 0.35f, 0.11f), V(0.09f, 0.07f, 0.07f), light, collider: false, smooth: 0.1f);
        P(PT.Sphere, "Nose", t, V(0, 0.365f, 0.145f), V(0.03f, 0.025f, 0.025f), black, collider: false);
        P(PT.Sphere, "EyeL", t, V(-0.04f, 0.40f, 0.1f), V(0.03f, 0.03f, 0.03f), black, collider: false);
        P(PT.Sphere, "EyeR", t, V(0.04f, 0.40f, 0.1f), V(0.03f, 0.03f, 0.03f), black, collider: false);
        P(PT.Sphere, "ArmL", t, V(-0.16f, 0.17f, 0.05f), V(0.09f, 0.16f, 0.09f), fur, V(0, 0, -20), collider: false, smooth: 0.1f);
        P(PT.Sphere, "ArmR", t, V(0.16f, 0.17f, 0.05f), V(0.09f, 0.16f, 0.09f), fur, V(0, 0, 20), collider: false, smooth: 0.1f);
        P(PT.Sphere, "LegL", t, V(-0.09f, 0.045f, 0.12f), V(0.11f, 0.09f, 0.15f), fur, collider: false, smooth: 0.1f);
        P(PT.Sphere, "LegR", t, V(0.09f, 0.045f, 0.12f), V(0.11f, 0.09f, 0.15f), fur, collider: false, smooth: 0.1f);
        t.localScale = Vector3.one * scale;
        AddBody(t, 0.4f * scale);
    }

    static void Car(Transform parent, float x, float z, float yRot, Color c)
    {
        var t = Toy("Car", parent, x, z, yRot);
        P(PT.Cube, "Body", t, V(0, 0.07f, 0), V(0.30f, 0.06f, 0.15f), c, smooth: 0.6f);
        P(PT.Cube, "Cabin", t, V(-0.02f, 0.125f, 0), V(0.12f, 0.05f, 0.12f), Color.Lerp(c, Color.white, 0.4f), collider: false, smooth: 0.6f);
        P(PT.Cube, "Window", t, V(-0.02f, 0.13f, 0), V(0.125f, 0.03f, 0.125f), C("#BFE8FF"), collider: false, smooth: 0.9f);
        foreach (float wx in new[] { -0.1f, 0.1f })
            foreach (float wz in new[] { -0.085f, 0.085f })
                P(PT.Cylinder, "Wheel", t, V(wx, 0.04f, wz), V(0.08f, 0.015f, 0.08f), C("#2B2B2B"), V(90, 0, 0), collider: false);
        AddBody(t, 0.3f);
    }

    static void Train(Transform parent, float x, float z, float yRot)
    {
        var t = Toy("Train", parent, x, z, yRot);
        Color black = C("#2B2B2B");
        P(PT.Cube, "Engine", t, V(0, 0.09f, 0), V(0.22f, 0.10f, 0.12f), C("#4A90E2"), smooth: 0.6f);
        P(PT.Cube, "Cab", t, V(-0.07f, 0.19f, 0), V(0.08f, 0.10f, 0.12f), C("#E94B4B"), collider: false, smooth: 0.6f);
        P(PT.Cylinder, "Chimney", t, V(0.06f, 0.19f, 0), V(0.04f, 0.04f, 0.04f), black, collider: false);
        foreach (float wx in new[] { -0.07f, 0.07f })
            foreach (float wz in new[] { -0.07f, 0.07f })
                P(PT.Cylinder, "Wheel", t, V(wx, 0.035f, wz), V(0.07f, 0.01f, 0.07f), black, V(90, 0, 0), collider: false);
        for (int k = 1; k <= 3; k++)
        {
            float cx = -0.12f - k * 0.2f;
            P(PT.Cube, "Wagon", t, V(cx, 0.08f, 0), V(0.17f, 0.08f, 0.12f), Pick(), smooth: 0.6f);
            P(PT.Cube, "Coupler", t, V(cx + 0.1f, 0.06f, 0), V(0.04f, 0.015f, 0.015f), black, collider: false);
            foreach (float wx in new[] { -0.05f, 0.05f })
                foreach (float wz in new[] { -0.07f, 0.07f })
                    P(PT.Cylinder, "Wheel", t, V(cx + wx, 0.035f, wz), V(0.07f, 0.01f, 0.07f), black, V(90, 0, 0), collider: false);
        }
        AddBody(t, 0.8f);
    }

    static void Duck(Transform parent, float x, float z, float yRot)
    {
        var t = Toy("Duck", parent, x, z, yRot);
        Color y = C("#FFD43B"), o = C("#FF8A00"), black = C("#222222");
        P(PT.Sphere, "Body", t, V(0, 0.08f, 0), V(0.18f, 0.16f, 0.24f), y, smooth: 0.7f);
        P(PT.Sphere, "Head", t, V(0, 0.19f, 0.08f), V(0.12f, 0.12f, 0.12f), y, smooth: 0.7f);
        P(PT.Cube, "Beak", t, V(0, 0.18f, 0.15f), V(0.07f, 0.025f, 0.06f), o, collider: false);
        P(PT.Sphere, "EyeL", t, V(-0.03f, 0.21f, 0.125f), V(0.02f, 0.02f, 0.02f), black, collider: false);
        P(PT.Sphere, "EyeR", t, V(0.03f, 0.21f, 0.125f), V(0.02f, 0.02f, 0.02f), black, collider: false);
        P(PT.Sphere, "Tail", t, V(0, 0.12f, -0.12f), V(0.06f, 0.06f, 0.08f), y, collider: false, smooth: 0.7f);
        AddBody(t, 0.15f);
    }

    static void Robot(Transform parent, float x, float z, float yRot, Color body)
    {
        var t = Toy("Robot", parent, x, z, yRot);
        Color grey = C("#B8BEC6");
        foreach (float lx in new[] { -0.04f, 0.04f })
            P(PT.Cube, "Leg", t, V(lx, 0.06f, 0), V(0.06f, 0.12f, 0.06f), grey, smooth: 0.7f);
        P(PT.Cube, "Torso", t, V(0, 0.22f, 0), V(0.18f, 0.20f, 0.12f), body, smooth: 0.6f);
        P(PT.Cube, "Head", t, V(0, 0.39f, 0), V(0.14f, 0.12f, 0.12f), grey, smooth: 0.7f);
        P(PT.Cube, "EyeL", t, V(-0.03f, 0.40f, 0.062f), V(0.03f, 0.03f, 0.01f), C("#F8D81C"), collider: false, emissive: true);
        P(PT.Cube, "EyeR", t, V(0.03f, 0.40f, 0.062f), V(0.03f, 0.03f, 0.01f), C("#F8D81C"), collider: false, emissive: true);
        P(PT.Cylinder, "Antenna", t, V(0, 0.50f, 0), V(0.01f, 0.04f, 0.01f), grey, collider: false);
        P(PT.Sphere, "AntennaBall", t, V(0, 0.555f, 0), V(0.03f, 0.03f, 0.03f), C("#E94B4B"), collider: false);
        foreach (float ax in new[] { -0.12f, 0.12f })
            P(PT.Cube, "Arm", t, V(ax, 0.22f, 0), V(0.05f, 0.16f, 0.05f), grey, collider: false, smooth: 0.7f);
        AddBody(t, 0.3f);
    }

    static void Ball(Transform parent, float x, float z, float r, Color c)
    {
        var t = Toy("Ball", parent, x, z, 0f);
        P(PT.Sphere, "Sphere", t, V(0, r, 0), V(2 * r, 2 * r, 2 * r), c, smooth: 0.7f);
        AddBody(t, 0.2f);
    }

    static void Block(Transform parent, float x, float yBottom, float z, float size, Color c, float yRot)
    {
        var g = P(PT.Cube, "Block", parent, V(x, yBottom + size / 2f, z), V(size, size, size), c, V(0, yRot, 0), smooth: 0.4f);
        AddBody(g.transform, 0.1f);
    }

    static void Brick(Transform parent, float x, float yBottom, float z, float yRot, Color c)
    {
        var t = Group("Brick", parent);
        t.localPosition = V(x, yBottom, z);
        t.localEulerAngles = V(0, yRot, 0);
        P(PT.Cube, "Body", t, V(0, 0.045f, 0), V(0.16f, 0.09f, 0.09f), c, smooth: 0.7f);
        for (int i = 0; i < 4; i++)
            foreach (float sz in new[] { -0.02f, 0.02f })
                P(PT.Cylinder, "Stud", t, V(-0.06f + 0.04f * i, 0.10f, sz), V(0.03f, 0.01f, 0.03f), c, collider: false, smooth: 0.7f);
        AddBody(t, 0.05f);
    }

    static void Top(Transform parent, float x, float z, Color c)
    {
        var t = Toy("Top", parent, x, z, Rand(0f, 360f));
        P(PT.Sphere, "Tip", t, V(0, 0.015f, 0), V(0.03f, 0.03f, 0.03f), C("#444444"), collider: false);
        P(PT.Sphere, "Body", t, V(0, 0.075f, 0), V(0.14f, 0.10f, 0.14f), c, smooth: 0.7f);
        P(PT.Cylinder, "Ring", t, V(0, 0.075f, 0), V(0.145f, 0.008f, 0.145f), C("#FFFFFF"), collider: false);
        P(PT.Cylinder, "Handle", t, V(0, 0.15f, 0), V(0.02f, 0.05f, 0.02f), C("#F5A623"), collider: false);
        AddBody(t, 0.08f);
    }

    static void Dominos(Transform parent, float x, float z, float yRot)
    {
        var t = Toy("Dominos", parent, x, z, yRot);
        for (int i = 0; i < 6; i++)
        {
            var g = P(PT.Cube, "Domino", t, V((i - 2.5f) * 0.07f, 0.035f, 0), V(0.015f, 0.07f, 0.035f),
                      i % 2 == 0 ? C("#222222") : C("#FFFFFF"), smooth: 0.5f);
            AddBody(g.transform, 0.02f);
        }
    }

    static void Crayons(Transform parent, float x, float z)
    {
        var t = Toy("Crayons", parent, x, z, 0f);
        for (int i = 0; i < 5; i++)
            P(PT.Cylinder, "Crayon", t, V(Rand(-0.05f, 0.05f), 0.011f, Rand(-0.05f, 0.05f)), V(0.02f, 0.07f, 0.02f),
              Pick(), V(0, Rand(0f, 180f), 90), smooth: 0.1f);
        AddBody(t, 0.05f);
    }

    static void DollHouse(Transform parent, float x, float z, float yRot)
    {
        var t = Toy("DollHouse", parent, x, z, yRot);
        P(PT.Cube, "Walls", t, V(0, 0.225f, 0), V(0.7f, 0.45f, 0.45f), C("#FFB7C9"), smooth: 0.4f);
        P(PT.Cube, "RoofF", t, V(0, 0.55f, 0.12f), V(0.78f, 0.03f, 0.34f), C("#E94B4B"), V(35, 0, 0), smooth: 0.4f);
        P(PT.Cube, "RoofB", t, V(0, 0.55f, -0.12f), V(0.78f, 0.03f, 0.34f), C("#E94B4B"), V(-35, 0, 0), smooth: 0.4f);
        P(PT.Cube, "Chimney", t, V(0.22f, 0.62f, -0.05f), V(0.07f, 0.16f, 0.07f), C("#A0522D"), collider: false);
        P(PT.Cube, "Door", t, V(0, 0.1f, 0.226f), V(0.12f, 0.2f, 0.02f), C("#8B5A2B"), collider: false);
        P(PT.Sphere, "Knob", t, V(0.035f, 0.1f, 0.24f), V(0.02f, 0.02f, 0.02f), C("#F2C94C"), collider: false);
        foreach (float wx in new[] { -0.22f, 0.22f })
        {
            P(PT.Cube, "WindowFrame", t, V(wx, 0.28f, 0.226f), V(0.13f, 0.13f, 0.02f), C("#FFFFFF"), collider: false);
            P(PT.Cube, "Window", t, V(wx, 0.28f, 0.236f), V(0.10f, 0.10f, 0.02f), C("#9AD7FF"), collider: false, emissive: true);
        }
        AddBody(t, 2f);
    }

    // ------------------------------------------------------------------
    //  灯光
    // ------------------------------------------------------------------
    static void BuildLighting(Transform root)
    {
        var l = Group("Lighting", root);

        P(PT.Cylinder, "Cord", l, V(0, H - 0.25f, 0), V(0.012f, 0.25f, 0.012f), C("#444444"), collider: false);
        P(PT.Sphere, "Lampshade", l, V(0, H - 0.55f, 0), V(0.38f, 0.32f, 0.38f), C("#FFE9B8"), collider: false, smooth: 0.1f, emissive: true);

        var pl = new GameObject("CeilingLight");
        pl.transform.SetParent(l, false);
        pl.transform.localPosition = V(0, H - 0.60f, 0);
        var pointLight = pl.AddComponent<Light>();
        pointLight.type = LightType.Point;
        pointLight.range = 11f;
        pointLight.intensity = 1.2f;
        pointLight.color = C("#FFE2B0");
        pointLight.shadows = LightShadows.None;

        // 从右侧 (窗户方向) 照进来的"阳光"
        var sun = new GameObject("Sun");
        sun.transform.SetParent(l, false);
        sun.transform.rotation = Quaternion.Euler(50f, -60f, 0f);
        var dl = sun.AddComponent<Light>();
        dl.type = LightType.Directional;
        dl.intensity = 1.1f;
        dl.color = C("#FFF4E0");
        dl.shadows = LightShadows.Soft;
        RenderSettings.sun = dl;

        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = C("#BFB8B0");
        RenderSettings.fog = false;
    }

    static void BuildCamera()
    {
        var go = new GameObject("Main Camera");
        go.tag = "MainCamera";
        var cam = go.AddComponent<Camera>();
        cam.fieldOfView = 65f;
        cam.nearClipPlane = 0.05f;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = C("#CFEFFF");
        go.AddComponent<AudioListener>();
        // go.AddComponent<SimpleFlyCamera>();
        go.transform.position = V(0f, 2.0f, -3.25f);
        go.transform.LookAt(V(0f, 0.7f, 0.8f));
    }

    // ------------------------------------------------------------------
    //  辅助函数
    // ------------------------------------------------------------------
    static Vector3 V(float x, float y, float z) { return new Vector3(x, y, z); }

    static Color C(string hex)
    {
        Color c;
        ColorUtility.TryParseHtmlString(hex, out c);
        return c;
    }

    static float Rand(float a, float b) { return a + (float)rng.NextDouble() * (b - a); }
    static Color Pick() { return C(PaletteHex[rng.Next(PaletteHex.Length)]); }

    static Transform Group(string name, Transform parent)
    {
        var g = new GameObject(name).transform;
        g.SetParent(parent, false);
        return g;
    }

    static GameObject NoShadow(GameObject g)
    {
        var r = g.GetComponent<MeshRenderer>();
        if (r != null) r.shadowCastingMode = ShadowCastingMode.Off;
        return g;
    }

    static GameObject P(PT type, string name, Transform parent, Vector3 pos, Vector3 scale, Color col,
                        Vector3 euler = default(Vector3), bool collider = true, float smooth = 0.3f, bool emissive = false)
    {
        var go = GameObject.CreatePrimitive(type);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localScale = scale;
        go.transform.localEulerAngles = euler;
        go.GetComponent<Renderer>().sharedMaterial = Mat(col, smooth, emissive);
        if (!collider)
        {
            var c = go.GetComponent<Collider>();
            if (c != null) Object.DestroyImmediate(c);
        }
        return go;
    }

    static Material Mat(Color c, float smooth, bool emissive)
    {
        string key = ColorUtility.ToHtmlStringRGB(c) + (emissive ? "_E" : "") + "_" + smooth.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        Material m;
        if (matCache.TryGetValue(key, out m)) return m;

        string path = MatDir + "/KR_" + key + ".mat";
        m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            Shader sh = Shader.Find("Universal Render Pipeline/Lit");
            if (sh == null) sh = Shader.Find("Standard");
            m = new Material(sh) { name = "KR_" + key };
            m.color = c;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smooth);
            if (emissive)
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", c * 1.2f);
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
            }
            AssetDatabase.CreateAsset(m, path);
        }
        matCache[key] = m;
        return m;
    }

    static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = System.IO.Path.GetDirectoryName(path).Replace('\\', '/');
        string name = System.IO.Path.GetFileName(path);
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, name);
    }

    // 地毯高度: 玩具放在地毯上时要抬高一点, 不然会陷进去
    static float GroundY(float x, float z)
    {
        float d = Mathf.Sqrt((x - 0.2f) * (x - 0.2f) + (z + 0.1f) * (z + 0.1f));
        if (d < 0.9f) return 0.016f;
        if (d < 1.3f) return 0.013f;
        if (d < 1.7f) return 0.010f;
        return 0f;
    }

    static Transform Toy(string name, Transform parent, float x, float z, float yRot, float y = -1f)
    {
        var t = Group(name, parent);
        t.localPosition = V(x, (y < 0f ? GroundY(x, z) : y) + 0.002f, z);
        t.localEulerAngles = V(0, yRot, 0);
        return t;
    }

    // Keep fitted child colliders; do not add a box enclosing the whole furniture.
    static void AddStationaryBody(Transform root)
    {
        var rb = root.gameObject.AddComponent<Rigidbody>();
        rb.isKinematic = true;
        rb.useGravity = false;
        rb.constraints = RigidbodyConstraints.FreezeAll;
    }

    static void AddBody(Transform t, float mass)
    {
        if (!PhysicsToys) return;
        var rb = t.gameObject.AddComponent<Rigidbody>();
        rb.mass = mass;
        rb.isKinematic = false;
        rb.useGravity = true;
    }

    static void Register(float x, float z, float r) { placed.Add(new Vector3(x, z, r)); }

    // 在地板空闲区域找一个不和别的东西重叠的位置
    static bool TryPlace(float radius, out float x, out float z)
    {
        for (int i = 0; i < 140; i++)
        {
            x = Rand(-4.0f, 4.0f);
            z = Rand(-3.45f, 3.25f);

            // 家具区域。
            if (x < -3.0f && z > 1.2f) continue;      // bed
            if (x > 3.0f && z > 1.3f) continue;       // desk + chair
            if (x < -3.0f && z < -2.3f) continue;     // beanbag
            if (z > 3.25f && x > -1.9f && x < 1.9f) continue; // shelf + chest

            // 给 Avatar 留出连续的中央活动区域。
            // 玩具仍然分布在四周，所以房间有多样性，但不会堵住主要移动路径。
            if (Mathf.Abs(x) < 1.25f && z > -2.4f && z < 2.2f) continue;

            bool ok = true;
            foreach (var p in placed)
            {
                float dx = x - p.x, dz = z - p.y;
                if (Mathf.Sqrt(dx * dx + dz * dz) < radius + p.z + 0.05f)
                {
                    ok = false;
                    break;
                }
            }

            if (ok)
            {
                placed.Add(new Vector3(x, z, radius));
                return true;
            }
        }

        x = 0f;
        z = 0f;
        return false;
    }
}
