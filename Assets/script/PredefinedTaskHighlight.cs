using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Separate visual markers: no collider, original material changes, Rigidbody changes, or parenting to a target.
// Suspend it for the model capture so the participant's task cue never becomes a model hint.
public sealed class PredefinedTaskHighlight : IDisposable
{
    public enum Kind { TargetToy, DestinationBox }

    readonly Kind kind;
    readonly Color color;
    GameObject root;
    LineRenderer ring, arrow;
    Material material;
    Material toyHalo, toyOutline, toyGlow;
    readonly List<OutlinePart> outlineParts = new List<OutlinePart>();
    readonly Dictionary<Mesh, Mesh> outlineMeshes = new Dictionary<Mesh, Mesh>();
    readonly Dictionary<Mesh, Mesh> skinnedOutlineMeshes = new Dictionary<Mesh, Mesh>();
    Transform target;
    int suspended;

    sealed class OutlinePart
    {
        public Renderer source;
        public Transform visual;
        public SkinnedMeshRenderer[] skins;
    }

    public Transform Target => target;

    public PredefinedTaskHighlight(Kind kind = Kind.TargetToy)
    {
        this.kind = kind;
        color = kind == Kind.DestinationBox ? Color.yellow : new Color(.1f, 1f, 1f, 1f);
    }

    public void SetTarget(Transform value)
    {
        bool changed = target != value;
        target = value;
        if (!target) { Clear(); return; }
        if (!root) Build();
        if (kind == Kind.TargetToy && (changed || outlineParts.Count == 0)) BuildToyOutline();
        Update();
    }

    public void Update()
    {
        if (!root) return;
        bool visible = target && target.gameObject.activeInHierarchy && suspended == 0;
        root.SetActive(visible);
        if (!visible) return;
        if (kind == Kind.TargetToy)
        {
            bool found = false;
            Bounds bounds = default;
            foreach (OutlinePart part in outlineParts)
            {
                bool show = part.source && part.source.enabled && part.source.gameObject.activeInHierarchy;
                part.visual.gameObject.SetActive(show);
                if (!show) continue;
                if (found) bounds.Encapsulate(part.source.bounds); else bounds = part.source.bounds;
                found = true;
                Transform source = part.source.transform;
                part.visual.SetPositionAndRotation(source.position, source.rotation);
                part.visual.localScale = source.lossyScale;
                if (part.source is SkinnedMeshRenderer skin)
                    for (int i = 0; i < skin.sharedMesh.blendShapeCount; i++)
                        foreach (SkinnedMeshRenderer copy in part.skins) copy.SetBlendShapeWeight(i, skin.GetBlendShapeWeight(i));
            }
            if (!found) bounds = new Bounds(target.position, Vector3.one * .15f);
            DrawArrow(new Vector3(bounds.center.x, bounds.max.y + .045f, bounds.center.z));
            return;
        }
        Vector3 centre;
        if (kind == Kind.DestinationBox && BoxPlacementGeometry.TryGetInterior(target, out Bounds interior, out _))
        {
            // The tray's local +Z points down. Its opening is at min.z; the number sign and contents
            // are deliberately excluded so the participant's frame stays on the fixed box rim.
            Vector3 offset = Vector3.up * .045f;
            ring.SetPosition(0, target.TransformPoint(new Vector3(interior.min.x, interior.min.y, interior.min.z)) + offset);
            ring.SetPosition(1, target.TransformPoint(new Vector3(interior.max.x, interior.min.y, interior.min.z)) + offset);
            ring.SetPosition(2, target.TransformPoint(new Vector3(interior.max.x, interior.max.y, interior.min.z)) + offset);
            ring.SetPosition(3, target.TransformPoint(new Vector3(interior.min.x, interior.max.y, interior.min.z)) + offset);
            centre = target.TransformPoint(new Vector3(interior.center.x, interior.center.y, interior.min.z)) + offset;
        }
        else
        {
            centre = DrawBoundsMarker();
        }
        DrawArrow(centre);
    }

    Vector3 DrawBoundsMarker()
    {
        bool found = false;
        Bounds bounds = default;
        foreach (Renderer renderer in target.GetComponentsInChildren<Renderer>())
        {
            if (!(renderer is MeshRenderer || renderer is SkinnedMeshRenderer) || !renderer.enabled) continue;
            if (found) bounds.Encapsulate(renderer.bounds); else bounds = renderer.bounds;
            found = true;
        }
        if (!found) bounds = new Bounds(target.position, Vector3.one * .15f);
        Vector3 centre = new Vector3(bounds.center.x, bounds.max.y + .045f, bounds.center.z);
        ring.SetPosition(0, new Vector3(bounds.min.x, centre.y, bounds.min.z));
        ring.SetPosition(1, new Vector3(bounds.max.x, centre.y, bounds.min.z));
        ring.SetPosition(2, new Vector3(bounds.max.x, centre.y, bounds.max.z));
        ring.SetPosition(3, new Vector3(bounds.min.x, centre.y, bounds.max.z));
        return centre;
    }

    void BuildToyOutline()
    {
        ClearToyOutline();
        Rigidbody body = target.GetComponent<Rigidbody>();
        foreach (Renderer source in target.GetComponentsInChildren<Renderer>(true))
        {
            if (!(source is MeshRenderer || source is SkinnedMeshRenderer)) continue;
            // An independently held/moved child is not part of this toy's visual cue.
            if (source.GetComponentInParent<Rigidbody>() != body) continue;
            Mesh mesh = source is SkinnedMeshRenderer skin ? skin.sharedMesh : source.GetComponent<MeshFilter>()?.sharedMesh;
            if (!mesh) continue;
            mesh = OutlineMesh(mesh, source is SkinnedMeshRenderer);
            var visual = new GameObject(source.name + " outline") { hideFlags = HideFlags.DontSave };
            visual.transform.SetParent(root.transform, false);
            OutlineLayer(visual.transform, source, mesh, toyHalo, "Glow halo");
            OutlineLayer(visual.transform, source, mesh, toyGlow, "Surface glow");
            OutlineLayer(visual.transform, source, mesh, toyOutline, "Toy contour");
            outlineParts.Add(new OutlinePart { source = source, visual = visual.transform,
                skins = source is SkinnedMeshRenderer ? visual.GetComponentsInChildren<SkinnedMeshRenderer>() : null });
        }
    }

    Mesh OutlineMesh(Mesh source, bool skinned)
    {
        var meshes = skinned ? skinnedOutlineMeshes : outlineMeshes;
        if (meshes.TryGetValue(source, out Mesh cached)) return cached;
        if (!source.isReadable) return source;
        Mesh mesh = UnityEngine.Object.Instantiate(source);
        mesh.name = source.name + " (task outline)";
        mesh.hideFlags = HideFlags.DontSave;
        Vector3[] vertices = mesh.vertices, normals = mesh.normals;
        if (normals.Length != vertices.Length) { mesh.RecalculateNormals(); normals = mesh.normals; }
        // Weld only the outline normals: hard-edged original meshes/materials remain untouched.
        var smooth = new List<Vector3>(vertices.Length);
        if (skinned)
        {
            // UV vectors are not skinned; use the renderer's animated NORMAL instead.
            for (int i = 0; i < vertices.Length; i++) smooth.Add(Vector3.zero);
        }
        else
        {
            var sums = new Dictionary<Vector3, Vector3>();
            for (int i = 0; i < vertices.Length; i++)
            {
                sums.TryGetValue(vertices[i], out Vector3 sum);
                sums[vertices[i]] = sum + normals[i];
            }
            for (int i = 0; i < vertices.Length; i++) smooth.Add(sums[vertices[i]].normalized);
        }
        mesh.SetUVs(3, smooth);
        meshes.Add(source, mesh);
        return mesh;
    }

    void OutlineLayer(Transform parent, Renderer source, Mesh mesh, Material layerMaterial, string name)
    {
        var layer = new GameObject(name) { hideFlags = HideFlags.DontSave, layer = source.gameObject.layer };
        layer.transform.SetParent(parent, false);
        Renderer renderer;
        if (source is SkinnedMeshRenderer skin)
        {
            var copy = layer.AddComponent<SkinnedMeshRenderer>();
            copy.sharedMesh = mesh;
            copy.bones = skin.bones;
            copy.rootBone = skin.rootBone;
            copy.localBounds = skin.localBounds;
            copy.updateWhenOffscreen = true;
            for (int i = 0; i < mesh.blendShapeCount; i++) copy.SetBlendShapeWeight(i, skin.GetBlendShapeWeight(i));
            renderer = copy;
        }
        else
        {
            layer.AddComponent<MeshFilter>().sharedMesh = mesh;
            renderer = layer.AddComponent<MeshRenderer>();
        }
        var materials = new Material[Mathf.Max(1, mesh.subMeshCount)];
        for (int i = 0; i < materials.Length; i++) materials[i] = layerMaterial;
        renderer.sharedMaterials = materials;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.lightProbeUsage = LightProbeUsage.Off;
        renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        renderer.allowOcclusionWhenDynamic = false;
    }

    void ClearToyOutline()
    {
        foreach (OutlinePart part in outlineParts)
        {
            if (!part.visual) continue;
            part.visual.gameObject.SetActive(false);
            DestroyVisual(part.visual.gameObject);
        }
        outlineParts.Clear();
        foreach (Mesh mesh in outlineMeshes.Values) DestroyVisual(mesh);
        outlineMeshes.Clear();
        foreach (Mesh mesh in skinnedOutlineMeshes.Values) DestroyVisual(mesh);
        skinnedOutlineMeshes.Clear();
    }

    void DrawArrow(Vector3 centre)
    {
        Vector3 tip = centre + Vector3.up * .025f;
        arrow.SetPosition(0, tip + Vector3.up * .25f);
        arrow.SetPosition(1, tip);
        arrow.SetPosition(2, tip + new Vector3(-.055f, .075f, 0f));
        arrow.SetPosition(3, tip);
        arrow.SetPosition(4, tip + new Vector3(.055f, .075f, 0f));
        arrow.SetPosition(5, tip);
        arrow.SetPosition(6, tip + new Vector3(0f, .075f, -.055f));
        arrow.SetPosition(7, tip);
        arrow.SetPosition(8, tip + new Vector3(0f, .075f, .055f));
    }

    public void Clear()
    {
        target = null;
        if (root) root.SetActive(false);
    }

    public void Suspend()
    {
        suspended++;
        if (root) root.SetActive(false);
    }

    public void Resume()
    {
        suspended = Mathf.Max(0, suspended - 1);
        Update();
    }

    void Build()
    {
        bool destination = kind == Kind.DestinationBox;
        root = new GameObject(destination ? "Predefined Task Destination Highlight" : "Predefined Task Target Highlight") { hideFlags = HideFlags.DontSave };
        if (!destination)
        {
            Shader outlineShader = Resources.Load<Shader>("PredefinedToyOutline");
            if (!outlineShader) throw new InvalidOperationException("The predefined toy outline shader is missing.");
            toyHalo = ToyMaterial(outlineShader, "Toy glow halo", new Color(.1f, 1.6f, 1.6f, .14f), 6f, CullMode.Front, 3001);
            toyGlow = ToyMaterial(outlineShader, "Toy surface glow", new Color(.1f, 1.4f, 1.4f, .12f), 0f, CullMode.Back, 3002);
            toyOutline = ToyMaterial(outlineShader, "Toy bright contour", new Color(.15f, 2f, 2f, .95f), 2.5f, CullMode.Front, 3003);
        }
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
        if (!shader) throw new InvalidOperationException("No unlit shader is available for the predefined task highlight.");
        material = new Material(shader) { name = "Predefined task highlight", hideFlags = HideFlags.DontSave };
        material.color = color;
        if (destination) ring = Line("Destination frame", 4, true, material, color);
        arrow = Line(destination ? "Destination arrow" : "Target arrow", 9, false, material, color);
    }

    static Material ToyMaterial(Shader shader, string name, Color tint, float width, CullMode cull, int queue)
    {
        var value = new Material(shader) { name = name, hideFlags = HideFlags.DontSave, renderQueue = queue };
        value.SetColor("_Color", tint);
        value.SetFloat("_Width", width);
        value.SetFloat("_Cull", (float)cull);
        return value;
    }

    LineRenderer Line(string name, int positions, bool loop, Material lineMaterial, Color tint)
    {
        var child = new GameObject(name) { hideFlags = HideFlags.DontSave };
        child.transform.SetParent(root.transform, false);
        LineRenderer line = child.AddComponent<LineRenderer>();
        line.sharedMaterial = lineMaterial;
        line.useWorldSpace = true;
        line.positionCount = positions;
        line.loop = loop;
        line.startWidth = line.endWidth = .012f;
        line.startColor = line.endColor = tint;
        line.numCornerVertices = 3;
        line.numCapVertices = 3;
        line.shadowCastingMode = ShadowCastingMode.Off;
        line.receiveShadows = false;
        return line;
    }

    public void Dispose()
    {
        target = null;
        ClearToyOutline();
        DestroyVisual(root);
        DestroyVisual(material);
        DestroyVisual(toyHalo);
        DestroyVisual(toyGlow);
        DestroyVisual(toyOutline);
        root = null;
        ring = arrow = null;
        material = null;
        toyHalo = toyGlow = toyOutline = null;
    }

    static void DestroyVisual(UnityEngine.Object value)
    {
        if (!value) return;
        if (Application.isPlaying) UnityEngine.Object.Destroy(value);
        else UnityEngine.Object.DestroyImmediate(value);
    }
}
