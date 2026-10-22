using System;
using System.Collections.Generic;
using UnityEngine;

// Query the selected object's visible mesh, independently of its coarse physics collider.
// This creates no physical colliders and never changes the toy's collision settings.
public sealed class RobotGraspGeometry : IDisposable
{
    sealed class Part
    {
        public Renderer renderer;
        public Transform transform;
        public Vector3[] vertices;
        public int[] triangles;
        public SkinnedMeshRenderer skin;
        public Mesh baked;
    }
    const float ParallelEpsilon = 1e-9f;
    const float SeparationEpsilon = 1e-6f;
    const float DegenerateEpsilon = 1e-20f;
    const float MinimumScale = .0001f;

    readonly List<Part> parts = new List<Part>();
    int skinFrame = -1;
    public bool IsUsable => parts.Count > 0;
    public string Error { get; private set; }

    public RobotGraspGeometry(Transform root, Rigidbody owner)
    {
        AddStaticParts(root, owner);
        AddSkinnedParts(root, owner);
        // An unreadable visible component must not silently become empty space.
        if (Error != null) { Dispose(); return; }
        if (!IsUsable) Error = "Source has no readable visible mesh to confirm gripper contact.";
    }

    void AddStaticParts(Transform root, Rigidbody owner)
    {
        var meshes = new Dictionary<Mesh, Part>();
        foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>())
        {
            var renderer = filter.GetComponent<MeshRenderer>();
            if (!Visible(renderer) || filter.GetComponentInParent<Rigidbody>() != owner || !filter.sharedMesh) continue;
            Mesh mesh = filter.sharedMesh;
            if (!mesh.isReadable) { Error = "Enable Read/Write on the toy mesh: " + mesh.name; continue; }
            if (!meshes.TryGetValue(mesh, out Part data))
            {
                data = new Part { vertices = mesh.vertices, triangles = mesh.triangles };
                meshes.Add(mesh, data);
            }
            if (data.triangles.Length < 3) continue;
            parts.Add(new Part { renderer = renderer, transform = filter.transform,
                vertices = data.vertices, triangles = data.triangles });
        }
    }

    void AddSkinnedParts(Transform root, Rigidbody owner)
    {
        foreach (SkinnedMeshRenderer skin in root.GetComponentsInChildren<SkinnedMeshRenderer>())
        {
            if (!Visible(skin) || skin.GetComponentInParent<Rigidbody>() != owner || !skin.sharedMesh) continue;
            var baked = new Mesh { name = "Robot grasp query mesh", hideFlags = HideFlags.HideAndDontSave };
            skin.BakeMesh(baked);
            parts.Add(new Part { renderer = skin, transform = skin.transform, skin = skin, baked = baked,
                vertices = baked.vertices, triangles = baked.triangles });
        }
    }

    public Bounds Bounds
    {
        get
        {
            RefreshSkin(); bool found = false; Bounds bounds = new Bounds();
            foreach (Part part in parts)
            {
                if (!Visible(part.renderer)) continue;
                if (found) bounds.Encapsulate(part.renderer.bounds); else bounds = part.renderer.bounds;
                found = true;
            }
            return bounds;
        }
    }

    public bool Raycast(Ray ray, float maximumDistance, out Vector3 point)
    {
        RefreshSkin(); point = Vector3.zero; bool found = false;
        ray.direction = ray.direction.normalized;
        foreach (Part part in parts)
        {
            if (!Visible(part.renderer) || !part.renderer.bounds.IntersectRay(ray, out float entry) || entry > maximumDistance) continue;
            Matrix4x4 inverse = part.transform.worldToLocalMatrix;
            Vector3 origin = inverse.MultiplyPoint3x4(ray.origin);
            // Do not normalize: the ray parameter must remain a world-space distance.
            Vector3 direction = inverse.MultiplyVector(ray.direction);
            for (int i = 0; i + 2 < part.triangles.Length; i += 3)
            {
                Vector3 a = part.vertices[part.triangles[i]], b = part.vertices[part.triangles[i + 1]], c = part.vertices[part.triangles[i + 2]];
                Vector3 edge1 = b - a, edge2 = c - a, cross = Vector3.Cross(direction, edge2);
                float determinant = Vector3.Dot(edge1, cross);
                if (Mathf.Abs(determinant) < ParallelEpsilon) continue;
                float reciprocal = 1f / determinant;
                Vector3 from = origin - a;
                float u = Vector3.Dot(from, cross) * reciprocal;
                if (u < 0f || u > 1f) continue;
                Vector3 q = Vector3.Cross(from, edge1);
                float v = Vector3.Dot(direction, q) * reciprocal;
                if (v < 0f || u + v > 1f) continue;
                float distance = Vector3.Dot(edge2, q) * reciprocal;
                if (distance < 0f || distance > maximumDistance) continue;
                maximumDistance = distance; point = ray.GetPoint(distance); found = true;
            }
        }
        return found;
    }

    public float Distance(Vector3 worldPoint)
    {
        RefreshSkin(); float squared = float.PositiveInfinity;
        foreach (Part part in parts)
        {
            if (!Visible(part.renderer) || part.renderer.bounds.SqrDistance(worldPoint) > squared) continue;
            Matrix4x4 matrix = part.transform.localToWorldMatrix;
            for (int i = 0; i + 2 < part.triangles.Length; i += 3)
            {
                Vector3 closest = ClosestPoint(worldPoint, matrix.MultiplyPoint3x4(part.vertices[part.triangles[i]]),
                    matrix.MultiplyPoint3x4(part.vertices[part.triangles[i + 1]]),
                    matrix.MultiplyPoint3x4(part.vertices[part.triangles[i + 2]]));
                squared = Mathf.Min(squared, (closest - worldPoint).sqrMagnitude);
            }
        }
        return Mathf.Sqrt(squared);
    }

#if LEGACY_GROUND_ROBOT
    // Two-finger contact for the legacy ground robot; the drone uses Distance() on its fingertips.
    public void FingerContact(MobileManipulator robot, float tolerance, out bool left, out bool right)
    {
        RefreshSkin();
        left = TouchesFinger(robot.leftFinger, tolerance);
        right = TouchesFinger(robot.rightFinger, tolerance);
    }

    bool TouchesFinger(Transform finger, float tolerance)
    {
        if (!finger) return false;
        foreach (MeshFilter filter in finger.GetComponentsInChildren<MeshFilter>())
        {
            var renderer = filter.GetComponent<MeshRenderer>();
            if (!Visible(renderer) || !filter.sharedMesh) continue;
            Bounds worldBounds = renderer.bounds; worldBounds.Expand(tolerance * 2f);
            Bounds box = filter.sharedMesh.bounds;
            Vector3 scale = filter.transform.lossyScale;
            Vector3 half = box.extents + new Vector3(tolerance / Mathf.Max(MinimumScale, Mathf.Abs(scale.x)),
                tolerance / Mathf.Max(MinimumScale, Mathf.Abs(scale.y)), tolerance / Mathf.Max(MinimumScale, Mathf.Abs(scale.z)));
            foreach (Part part in parts)
            {
                if (!Visible(part.renderer) || !worldBounds.Intersects(part.renderer.bounds)) continue;
                Matrix4x4 matrix = filter.transform.worldToLocalMatrix * part.transform.localToWorldMatrix;
                for (int i = 0; i + 2 < part.triangles.Length; i += 3)
                {
                    Vector3 a = matrix.MultiplyPoint3x4(part.vertices[part.triangles[i]]) - box.center;
                    Vector3 b = matrix.MultiplyPoint3x4(part.vertices[part.triangles[i + 1]]) - box.center;
                    Vector3 c = matrix.MultiplyPoint3x4(part.vertices[part.triangles[i + 2]]) - box.center;
                    if (TriangleBox(a, b, c, half)) return true;
                }
            }
        }
        return false;
    }

    static bool TriangleBox(Vector3 a, Vector3 b, Vector3 c, Vector3 half)
    {
        if (Mathf.Min(a.x, Mathf.Min(b.x, c.x)) > half.x || Mathf.Max(a.x, Mathf.Max(b.x, c.x)) < -half.x ||
            Mathf.Min(a.y, Mathf.Min(b.y, c.y)) > half.y || Mathf.Max(a.y, Mathf.Max(b.y, c.y)) < -half.y ||
            Mathf.Min(a.z, Mathf.Min(b.z, c.z)) > half.z || Mathf.Max(a.z, Mathf.Max(b.z, c.z)) < -half.z) return false;
        Vector3 first = b - a, second = c - b, third = a - c;
        if (Separated(Vector3.Cross(first, second), a, b, c, half)) return false;
        return !EdgeSeparated(first, a, b, c, half) && !EdgeSeparated(second, a, b, c, half) &&
            !EdgeSeparated(third, a, b, c, half);
    }
    static bool EdgeSeparated(Vector3 edge, Vector3 a, Vector3 b, Vector3 c, Vector3 half) =>
        Separated(Vector3.Cross(edge, Vector3.right), a, b, c, half) ||
        Separated(Vector3.Cross(edge, Vector3.up), a, b, c, half) ||
        Separated(Vector3.Cross(edge, Vector3.forward), a, b, c, half);
    static bool Separated(Vector3 axis, Vector3 a, Vector3 b, Vector3 c, Vector3 half)
    {
        float radius = Mathf.Abs(axis.x) * half.x + Mathf.Abs(axis.y) * half.y + Mathf.Abs(axis.z) * half.z;
        float x = Vector3.Dot(axis, a), y = Vector3.Dot(axis, b), z = Vector3.Dot(axis, c);
        return Mathf.Min(x, Mathf.Min(y, z)) > radius + SeparationEpsilon || Mathf.Max(x, Mathf.Max(y, z)) < -radius - SeparationEpsilon;
    }
#endif

    static Vector3 ClosestPoint(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f) return a;
        Vector3 bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3) return b;
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f) return a + ab * (d1 / Mathf.Max(DegenerateEpsilon, d1 - d3));
        Vector3 cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0f && d5 <= d6) return c;
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f) return a + ac * (d2 / Mathf.Max(DegenerateEpsilon, d2 - d6));
        float va = d3 * d6 - d5 * d4;
        if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f)
            return b + (c - b) * ((d4 - d3) / Mathf.Max(DegenerateEpsilon, d4 - d3 + d5 - d6));
        float sum = va + vb + vc;
        return Mathf.Abs(sum) > DegenerateEpsilon ? a + ab * (vb / sum) + ac * (vc / sum) : a;
    }

    void RefreshSkin()
    {
        if (skinFrame == Time.frameCount) return;
        skinFrame = Time.frameCount;
        foreach (Part part in parts)
        {
            if (!part.skin || !Visible(part.skin)) continue;
            part.skin.BakeMesh(part.baked); part.vertices = part.baked.vertices;
        }
    }
    static bool Visible(Renderer renderer) => renderer && renderer.enabled && renderer.gameObject.activeInHierarchy;
    public void Dispose()
    {
        foreach (Part part in parts)
            if (part.baked)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(part.baked);
                else UnityEngine.Object.DestroyImmediate(part.baked);
            }
        parts.Clear();
    }
}
