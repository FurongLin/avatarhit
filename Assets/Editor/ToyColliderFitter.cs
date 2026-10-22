using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// Replaces the oversized wrapper collider on each toy's root with colliders that follow its visible parts,
// so a raycast only hits a toy where the toy really is. Part colliders stay attached to the toy's Rigidbody,
// so a hit on any part still resolves to the whole toy (RaycastHit.rigidbody is the toy root).
public static class ToyColliderFitter
{
    [MenuItem("Tools/Toys/Fit Colliders to Toy Parts")]
    static void FitMenu() => Debug.Log(Fit(SceneManager.GetActiveScene()));

    public static string Fit(Scene scene)
    {
        int undoGroup = Undo.GetCurrentGroup();
        int toys = 0, wrappers = 0, kept = 0, added = 0, replaced = 0;
        foreach (Rigidbody body in Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None))
        {
            if (body.gameObject.scene != scene || body.isKinematic || ToyArranger.IsContainer(body)) continue;
            // Visible parts owned by this toy (not by a nested body).
            var parts = body.GetComponentsInChildren<MeshRenderer>()
                .Where(part => part.enabled && part.GetComponentInParent<Rigidbody>() == body &&
                    part.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null)
                .ToList();
            if (parts.Count == 0) continue;
            toys++;
            // A root without a mesh of its own only carries the wrapper box around the whole toy.
            if (!body.TryGetComponent(out MeshRenderer _))
                foreach (Collider wrapper in body.GetComponents<Collider>())
                    if (!wrapper.isTrigger) { Undo.DestroyObjectImmediate(wrapper); wrappers++; }
            foreach (MeshRenderer part in parts)
            {
                Mesh mesh = part.GetComponent<MeshFilter>().sharedMesh;
                Collider[] existing = part.GetComponents<Collider>().Where(shape => !shape.isTrigger).ToArray();
                if (existing.Length == 1 && Matches(existing[0], mesh, part.transform)) { kept++; continue; }
                foreach (Collider old in existing) Undo.DestroyObjectImmediate(old);
                AddFitted(part.gameObject, mesh);
                if (existing.Length > 0) replaced++; else added++;
            }
        }
        Physics.SyncTransforms();
        int steadied = 0;
        foreach (Rigidbody body in Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None))
            if (body.gameObject.scene == scene && !body.isKinematic && !ToyArranger.IsContainer(body) && Steady(body))
                steadied++;
        Undo.CollapseUndoOperations(undoGroup);
        Undo.SetCurrentGroupName("Fit toy colliders");
        EditorSceneManager.MarkSceneDirty(scene);
        return "[ToyColliderFitter] " + toys + " toys: removed " + wrappers + " wrapper colliders, added " + added +
            " part colliders, replaced " + replaced + " ill-fitting ones, kept " + kept + " exact ones; lowered the centre of mass of " +
            steadied + ". Ctrl+Z undoes it; save the scene to keep.";
    }

    // With uniform density a stem and leaf lift an apple's centre of mass above its sphere centre, so it rolls
    // over at Play start. Real toys rest bottom-heavy: keep the horizontal centre of mass and lower it to at
    // most this fraction of the toy's height.
    const float CentreOfMassHeight = 0.25f;

    static bool Steady(Rigidbody body)
    {
        Collider[] shapes = body.GetComponentsInChildren<Collider>().Where(shape => shape.attachedRigidbody == body && !shape.isTrigger).ToArray();
        if (shapes.Length == 0) return false;
        Bounds extent = shapes[0].bounds;
        foreach (Collider shape in shapes) extent.Encapsulate(shape.bounds);
        Undo.RecordObject(body, "Fit toy colliders");
        body.ResetCenterOfMass();
        Vector3 centre = body.worldCenterOfMass;
        float highest = extent.min.y + CentreOfMassHeight * extent.size.y;
        if (centre.y <= highest + 0.001f) return false;
        body.centerOfMass = body.transform.InverseTransformPoint(new Vector3(centre.x, highest, centre.z));
        return true;
    }

    static bool UniformScale(Transform part)
    {
        Vector3 scale = part.lossyScale;
        float min = Mathf.Min(Mathf.Abs(scale.x), Mathf.Min(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
        float max = Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
        return min > 0f && max / min < 1.02f;
    }

    // An exact primitive collider is kept; anything else is rebuilt from the mesh.
    static bool Matches(Collider shape, Mesh mesh, Transform part)
    {
        switch (shape)
        {
            case BoxCollider box:
                return mesh.name == "Cube" && box.center.sqrMagnitude < 1e-6f && (box.size - Vector3.one).sqrMagnitude < 1e-4f;
            case SphereCollider sphere:
                return mesh.name == "Sphere" && UniformScale(part) && sphere.center.sqrMagnitude < 1e-6f && Mathf.Abs(sphere.radius - 0.5f) < 1e-3f;
            case MeshCollider hull:
                return hull.convex && hull.sharedMesh == mesh;
            default:
                return false;   // e.g. a capsule on a cylinder sticks out above and below the flat ends
        }
    }

    static void AddFitted(GameObject part, Mesh mesh)
    {
        // New Box/Sphere colliders size themselves to the primitive mesh.
        if (mesh.name == "Cube") { Undo.AddComponent<BoxCollider>(part); return; }
        if (mesh.name == "Sphere" && UniformScale(part.transform)) { Undo.AddComponent<SphereCollider>(part); return; }
        // Cylinders and stretched spheres: a convex hull of the mesh itself (dynamic bodies need convex).
        MeshCollider hull = Undo.AddComponent<MeshCollider>(part);
        hull.sharedMesh = mesh;
        hull.convex = true;
    }
}
