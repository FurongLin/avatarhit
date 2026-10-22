#if UNITY_EDITOR
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEditor;

public class ShelfGridGenerator : EditorWindow
{
    [MenuItem("Tools/一键生成12个中空碰撞竖格子 (内部可放物体)")]
    public static void GenerateIndependentGrids()
    {
        float cellWidth = 0.40f;
        float cellHeight = 0.65f;
        float cellDepth = 0.40f;
        float boardThickness = 0.025f;

        float signWidth = 0.38f;
        float signHeight = 0.32f;

        Material matFrame = CreateLitMat(new Color(0.25f, 0.28f, 0.32f));
        Material matBack  = CreateLitMat(new Color(0.15f, 0.17f, 0.20f));
        Material matSignPlate = CreateUnlitMat(Color.white);

        float spacing = 0.65f;
        float startX = -(11 * spacing) / 2f;

        GameObject[] createdGrids = new GameObject[12];

        for (int i = 1; i <= 12; i++)
        {
            // 1. 独立根节点（注意：父节点绝不挂载 BoxCollider，保持内部中空！）
            GameObject gridUnit = new GameObject($"Grid_Unit_{i:D2}");
            Undo.RegisterCreatedObjectUndo(gridUnit, $"Create Grid Unit {i}");
            gridUnit.transform.position = new Vector3(startX + (i - 1) * spacing, 0f, 1.8f);

            // 可选：挂载 kinematic Rigidbody 形成标准的 Compound Collider（组合碰撞体）
            Rigidbody rb = gridUnit.AddComponent<Rigidbody>();
            rb.isKinematic = true;
            rb.useGravity = false;

            float centerY = cellHeight / 2f;

            // 2. 五面薄板各自保留独立的薄片 BoxCollider，围成真正中空的盒子
            // 左立板
            CreateBox("Left_Wall", gridUnit.transform,
                new Vector3(-cellWidth / 2f + boardThickness / 2f, centerY, 0),
                new Vector3(boardThickness, cellHeight, cellDepth), matFrame, hasCollider: true);

            // 右立板
            CreateBox("Right_Wall", gridUnit.transform,
                new Vector3(cellWidth / 2f - boardThickness / 2f, centerY, 0),
                new Vector3(boardThickness, cellHeight, cellDepth), matFrame, hasCollider: true);

            // 顶板（夹在左右板之间，避免转角碰撞体重叠）
            CreateBox("Top_Board", gridUnit.transform,
                new Vector3(0, cellHeight - boardThickness / 2f, 0),
                new Vector3(cellWidth - boardThickness * 2f, boardThickness, cellDepth), matFrame, hasCollider: true);

            // 底板（承托放入格子内部的物体）
            CreateBox("Bottom_Board", gridUnit.transform,
                new Vector3(0, boardThickness / 2f, 0),
                new Vector3(cellWidth - boardThickness * 2f, boardThickness, cellDepth), matFrame, hasCollider: true);

            // 背板
            CreateBox("Back_Wall", gridUnit.transform,
                new Vector3(0, centerY, cellDepth / 2f - boardThickness / 2f),
                new Vector3(cellWidth - boardThickness * 2f, cellHeight - boardThickness * 2f, boardThickness), matBack, hasCollider: true);

            // 3. 在格子内部底板上方生成一个空锚点，方便直接把待抓取物体放在里面
            GameObject insideAnchor = new GameObject("Inside_Item_SpawnPoint");
            insideAnchor.transform.SetParent(gridUnit.transform);
            insideAnchor.transform.localPosition = new Vector3(0, boardThickness + 0.08f, 0);

            // 4. 顶部大号牌（关闭碰撞体 hasCollider: false，防止挡住机械臂或射线）
            float signCenterY = cellHeight + (signHeight / 2f) + 0.01f;
            float signFrontZ  = -cellDepth / 2f + 0.02f;

            CreateBox($"SignBoard_{i:D2}", gridUnit.transform,
                new Vector3(0, signCenterY, signFrontZ),
                new Vector3(signWidth, signHeight, 0.02f), matSignPlate, hasCollider: false);

            // 5. 超大数字
            GameObject textObj = new GameObject($"Big_Number_Text_{i:D2}");
            textObj.transform.SetParent(gridUnit.transform);
            textObj.transform.localPosition = new Vector3(0, signCenterY, signFrontZ - 0.012f);
            textObj.transform.localRotation = Quaternion.identity;
            textObj.transform.localScale = Vector3.one;

            TextMesh tm = textObj.AddComponent<TextMesh>();
            tm.text = i.ToString();
            tm.fontSize = 200;
            tm.characterSize = (i >= 10) ? 0.0105f : 0.0135f;
            tm.anchor = TextAnchor.MiddleCenter;
            tm.alignment = TextAlignment.Center;
            tm.color = Color.black;
            tm.fontStyle = FontStyle.Bold;

            createdGrids[i - 1] = gridUnit;
        }

        Selection.objects = createdGrids;
        SceneView.FrameLastActiveSceneView();
        Debug.Log("✅ 12个中空碰撞竖格子已生成！内部空间完全留空，可直接放入刚体物品或伸入机械臂。");
    }

    // 如果你已经在场景里摆好了位置，不想重新生成，点这个按钮直接清理父级多余碰撞体！
    [MenuItem("Tools/一键修复现有格子的碰撞体 (保留已摆放位置)")]
    public static void FixExistingGridsCollider()
    {
        int fixedCount = 0;
        for (int i = 1; i <= 12; i++)
        {
            GameObject gridUnit = GameObject.Find($"Grid_Unit_{i:D2}");
            if (gridUnit != null)
            {
                // 1. 移除父物体上可能误加的实心 BoxCollider
                BoxCollider parentCol = gridUnit.GetComponent<BoxCollider>();
                if (parentCol != null) Undo.DestroyObjectImmediate(parentCol);

                // 2. 确保 5 面墙壁有独立薄片 BoxCollider，且号牌没有碰撞体
                foreach (Transform child in gridUnit.transform)
                {
                    if (child.name.StartsWith("SignBoard"))
                    {
                        Collider signCol = child.GetComponent<Collider>();
                        if (signCol != null) Undo.DestroyObjectImmediate(signCol);
                    }
                    else if (child.name.Contains("Wall") || child.name.Contains("Board"))
                    {
                        if (child.GetComponent<BoxCollider>() == null)
                            Undo.AddComponent<BoxCollider>(child.gameObject);
                    }
                }
                fixedCount++;
            }
        }
        Debug.Log($"✅ 已修复 {fixedCount} 个格子的中空碰撞体！你的摆放位置已完整保留。");
    }

    // 无人机只能垂直下放物体：把竖格子转成开口朝上的平躺托盘，号码牌仍竖立在托盘后沿。
    // 托盘会自动离开墙壁等障碍，保证约 1 m 宽的无人机能悬停在格子正上方。
    // 支持已手动摆放、旋转、缩放过的格子（在格子本地坐标中计算）。
    [MenuItem("Tools/把12个格子平放 (开口朝上, 号码牌竖立)")]
    public static void LayGridsFlat()
    {
        const float droneHalfWidth = 0.6f;   // ClawDrone.bodyHalfExtents (0.52) + 余量
        int laid = 0, moved = 0;
        for (int i = 1; i <= 12; i++)
        {
            GameObject gridUnit = GameObject.Find($"Grid_Unit_{i:D2}");
            if (gridUnit == null) continue;
            Transform grid = gridUnit.transform;
            if (Mathf.Abs(grid.up.y) < 0.1f) continue;   // 已经平放
            Undo.RegisterFullObjectHierarchyUndo(gridUnit, "Lay grid flat");

            Bounds local = LocalTrayBounds(grid);
            float floorY = WorldMinY(grid, local);
            Quaternion yaw = Quaternion.Euler(0f, grid.eulerAngles.y, 0f);
            Transform sign = null, number = null, anchor = null;
            foreach (Transform child in grid)
            {
                if (child.name.StartsWith("SignBoard")) sign = child;
                else if (child.name.StartsWith("Big_Number_Text")) number = child;
                else if (child.name == "Inside_Item_SpawnPoint") anchor = child;
            }
            Vector3 signScale = sign != null ? sign.lossyScale : Vector3.one;
            Vector3 numberScale = number != null ? number.lossyScale : Vector3.one;

            // 绕本地 X 轴转 90°：背板(+Z)变成底板，原来的前开口(-Z)朝上，原高度方向(+Y)指向后方。
            grid.rotation = yaw * Quaternion.Euler(90f, 0f, 0f);
            grid.position += Vector3.up * (floorY - WorldMinY(grid, local));
            Physics.SyncTransforms();

            Vector3 scale = grid.lossyScale;
            float halfLength = local.extents.y * Mathf.Abs(scale.y);   // 沿后方
            float halfWidth = local.extents.x * Mathf.Abs(scale.x);
            Vector3 center = grid.TransformPoint(local.center);

            // 四个水平方向、两个高度检测墙壁/家具，距离不足时把托盘推开。
            Vector3 shift = Vector3.zero;
            foreach (Vector3 axis in new[] { Vector3.forward, Vector3.back, Vector3.left, Vector3.right })
            {
                Vector3 direction = yaw * axis;
                float needed = droneHalfWidth + (axis.z != 0f ? halfLength : halfWidth);
                float nearest = float.PositiveInfinity;
                foreach (float height in new[] { 0.6f, 1.2f })
                foreach (RaycastHit hit in Physics.RaycastAll(new Vector3(center.x, floorY + height, center.z),
                    direction, needed, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (hit.collider.transform.root.name.StartsWith("Grid_Unit_")) continue;
                    Rigidbody body = hit.collider.attachedRigidbody;
                    if (body != null && !body.isKinematic) continue;   // 玩具等可移动物体不算障碍
                    nearest = Mathf.Min(nearest, hit.distance);
                }
                if (nearest < needed) shift -= direction * (needed - nearest);
            }
            if (shift.sqrMagnitude > 0.0001f) { grid.position += shift; center += shift; moved++; }

            // 号码牌保持竖直、朝原来的正面，立在托盘后沿（不挡住相机看进托盘），保持原来的世界尺寸。
            float topY = grid.TransformPoint(new Vector3(local.center.x, local.center.y, local.min.z)).y;
            Vector3 back = yaw * Vector3.forward;
            Vector3 rim = new Vector3(center.x, topY, center.z) + back * (halfLength - 0.02f);
            if (sign != null)
            {
                sign.rotation = yaw;
                KeepWorldScale(sign, signScale);
                sign.position = rim + Vector3.up * (signScale.y / 2f + 0.01f);
            }
            if (number != null)
            {
                number.rotation = yaw;
                KeepWorldScale(number, numberScale);
                number.position = (sign != null ? sign.position : rim + Vector3.up * 0.2f) - back * 0.012f;
            }
            if (anchor != null)
                anchor.position = new Vector3(center.x, floorY + 0.1f, center.z);
            laid++;
        }
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        Debug.Log($"✅ 已平放 {laid} 个格子（开口朝上，号码牌竖立），其中 {moved} 个为给无人机留空间离开了墙壁/家具。保存场景以保留修改。");
    }

    // 平放后的 12 个格子沿墙整齐摆放：保留现有编号顺序（左后角起顺时针）——
    // 后墙从左到右 1-6，右墙从后往前 7-9，左墙从前往后 10-12。格子与墙平行、等距，号码牌在靠墙一侧朝向房间。
    // 格子边缘离墙 WallGap，保证无人机（机身半宽 0.52 m）能悬停在格子任意位置上方。
    [MenuItem("Tools/把12个格子沿墙整齐摆放 (后墙6个, 左右各3个)")]
    public static void ArrangeGridsAlongWalls()
    {
        const float WallGap = 0.55f;     // 格子边缘到墙
        const float RowGap = 0.6f;       // 侧墙最后一个格子与后墙那排之间
        const float FrontLimit = 1.6f;   // 侧墙最前面的格子中心距房间中线（z=中心）向前的距离
        var grids = new Transform[12];
        for (int i = 1; i <= 12; i++)
        {
            GameObject unit = GameObject.Find($"Grid_Unit_{i:D2}");
            if (unit == null) { Debug.LogWarning($"[Grids] Grid_Unit_{i:D2} not found; nothing moved."); return; }
            if (Mathf.Abs(unit.transform.up.y) >= 0.1f) { Debug.LogWarning($"[Grids] {unit.name} is still upright. Run 把12个格子平放 first."); return; }
            grids[i - 1] = unit.transform;
        }
        Collider floor = Object.FindObjectsByType<Collider>(FindObjectsSortMode.None)
            .Where(c => c.name == "Floor" && c.enabled && !c.isTrigger).OrderByDescending(c => c.bounds.size.x * c.bounds.size.z).FirstOrDefault();
        if (floor == null) { Debug.LogWarning("[Grids] No collider named Floor found."); return; }
        Bounds room = floor.bounds;
        float floorY = room.max.y;

        // 平放后：本地 x 是格子宽（沿墙），本地 y 是格子长（垂直于墙，指向墙）。
        Bounds local = LocalTrayBounds(grids[0]);
        Vector3 scale = grids[0].lossyScale;
        float width = local.size.x * Mathf.Abs(scale.x), depth = local.size.y * Mathf.Abs(scale.y);

        var slots = new (Vector3 centre, float yaw)[12];
        float backZ = room.max.z - WallGap - depth / 2f;
        float firstX = room.min.x + WallGap + width / 2f, lastX = room.max.x - WallGap - width / 2f;
        for (int i = 0; i < 6; i++)
            slots[i] = (new Vector3(Mathf.Lerp(firstX, lastX, i / 5f), floorY, backZ), 0f);
        float sideBack = backZ - depth / 2f - RowGap - width / 2f, sideFront = room.center.z - FrontLimit;
        float rightX = room.max.x - WallGap - depth / 2f, leftX = room.min.x + WallGap + depth / 2f;
        for (int i = 0; i < 3; i++)
        {
            slots[6 + i] = (new Vector3(rightX, floorY, Mathf.Lerp(sideBack, sideFront, i / 2f)), 90f);    // 7-9 后→前
            slots[9 + i] = (new Vector3(leftX, floorY, Mathf.Lerp(sideFront, sideBack, i / 2f)), -90f);   // 10-12 前→后
        }

        for (int i = 0; i < 12; i++)
        {
            Transform grid = grids[i];
            Undo.RegisterFullObjectHierarchyUndo(grid.gameObject, "Arrange grids along walls");
            Bounds box = LocalTrayBounds(grid);
            grid.rotation = Quaternion.Euler(0f, slots[i].yaw, 0f) * Quaternion.Euler(90f, 0f, 0f);
            Vector3 centre = grid.TransformPoint(box.center);
            grid.position += new Vector3(slots[i].centre.x - centre.x, 0f, slots[i].centre.z - centre.z);
            grid.position += Vector3.up * (floorY - WorldMinY(grid, box));
            PrefabUtility.RecordPrefabInstancePropertyModifications(grid);
        }
        Physics.SyncTransforms();

        // 报告与墙、门窗、家具的冲突（玩具之后会重新打散，不算）。
        var conflicts = new List<string>();
        foreach (Transform grid in grids)
        {
            Bounds box = LocalTrayBounds(grid);
            Vector3 half = Vector3.Scale(box.extents, new Vector3(Mathf.Abs(grid.lossyScale.x), Mathf.Abs(grid.lossyScale.y), Mathf.Abs(grid.lossyScale.z)));
            foreach (Collider hit in Physics.OverlapBox(grid.TransformPoint(box.center), half * 0.98f, grid.rotation, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit == floor || hit.transform.IsChildOf(grid)) continue;
                if (hit.attachedRigidbody != null && !hit.attachedRigidbody.isKinematic) continue;
                conflicts.Add(grid.name + " x " + hit.name);
            }
        }
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        Debug.Log("[Grids] 12 个格子已沿墙摆好：后墙 1-6，右墙 7-9，左墙 10-12；格子边缘离墙 " + WallGap + " m。" +
            (conflicts.Count > 0 ? " 与场景物体重叠：" + string.Join(", ", conflicts) : " 没有与墙/家具重叠。") + " 之后请重新打散玩具，并保存场景。");
    }

    // 托盘本体（带碰撞体的薄板，不含号码牌/数字）在格子本地坐标中的包围盒
    private static Bounds LocalTrayBounds(Transform grid)
    {
        Bounds bounds = new Bounds();
        bool found = false;
        foreach (Transform child in grid)
        {
            if (child.GetComponent<Collider>() == null) continue;
            var part = new Bounds(child.localPosition, Vector3.Scale(child.localScale, Vector3.one));
            if (found) bounds.Encapsulate(part); else bounds = part;
            found = true;
        }
        return bounds;
    }

    private static float WorldMinY(Transform grid, Bounds local)
    {
        float min = float.PositiveInfinity;
        for (int corner = 0; corner < 8; corner++)
        {
            Vector3 point = new Vector3((corner & 1) == 0 ? local.min.x : local.max.x,
                (corner & 2) == 0 ? local.min.y : local.max.y, (corner & 4) == 0 ? local.min.z : local.max.z);
            min = Mathf.Min(min, grid.TransformPoint(point).y);
        }
        return min;
    }

    // 父物体非均匀缩放且旋转了 90°：按轴重新换算本地缩放，让子物体世界尺寸不变。
    private static void KeepWorldScale(Transform child, Vector3 worldScale)
    {
        Vector3 parentScale = child.parent.lossyScale, result = Vector3.one;
        Quaternion toParent = Quaternion.Inverse(child.parent.rotation) * child.rotation;
        for (int axis = 0; axis < 3; axis++)
        {
            Vector3 direction = toParent * (axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward);
            float along = Mathf.Abs(direction.x) * parentScale.x + Mathf.Abs(direction.y) * parentScale.y +
                Mathf.Abs(direction.z) * parentScale.z;
            result[axis] = worldScale[axis] / Mathf.Max(0.0001f, along);
        }
        child.localScale = result;
    }

    private static GameObject CreateBox(string name, Transform parent, Vector3 localPos, Vector3 localScale, Material mat, bool hasCollider)
    {
        GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
        box.name = name;
        box.transform.SetParent(parent);
        box.transform.localPosition = localPos;
        box.transform.localRotation = Quaternion.identity;
        box.transform.localScale = localScale;
        if (mat != null) box.GetComponent<Renderer>().sharedMaterial = mat;

        if (!hasCollider)
        {
            Collider col = box.GetComponent<Collider>();
            if (col != null) DestroyImmediate(col);
        }
        return box;
    }

    private static Material CreateLitMat(Color color)
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) shader = Shader.Find("Standard");
        Material mat = new Material(shader);
        mat.color = color;
        return mat;
    }

    private static Material CreateUnlitMat(Color color)
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null) shader = Shader.Find("Unlit/Color");
        if (shader == null) shader = Shader.Find("Standard");
        Material mat = new Material(shader);
        mat.color = color;
        return mat;
    }
}
#endif