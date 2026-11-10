using System.Collections.Generic;
using UnityEngine;

// Lights up, on the thing itself, the toy or box the pointing finger rests on (yellow, pulsing, brighter as the bar
// fills) and the toy chosen (green; a fresh choice, and a box that starts the task, flash brightly). Its renderers are
// tinted through material property blocks on URP Lit's _BaseColor (and _Color for other shaders): the materials stay
// as they are, and each renderer gets its own look back when the highlight goes. Renderers that already have a property
// block of their own are left alone. SceneVision suspends it while it renders a view for the vision model, so the
// model sees the true colours.
// It is made in SceneVision's field initializer, where Unity allows no engine calls: its property block and shader
// property IDs are made on first use.
public sealed class TargetHighlight
{
    static int baseColorId = -1, colorId = -1;
    static readonly Color HoverColor = new Color(1f, .82f, .2f), ChosenColor = new Color(.3f, 1f, .45f);
    // How far a colour goes toward the highlight's: while the finger rests (up to HoverTintFull as the bar fills), with a
    // pulse; once chosen; at the moment of choosing, settling over FlashSeconds.
    const float HoverTint = .3f, HoverTintFull = .55f, HoverPulse = .1f, PulseHz = 2.5f, ChosenTint = .5f;
    const float FlashTint = .85f, FlashSeconds = .6f;

    enum Look { None, Hovered, Chosen }

    sealed class Lit
    {
        public Transform target;
        public Look look;
        public float progress = -1f, flashUntil = -1f;
        public readonly List<Part> parts = new List<Part>();
    }

    struct Part
    {
        public Renderer renderer;
        public int index;
        public Color color;
    }

    readonly List<Lit> lit = new List<Lit>();
    MaterialPropertyBlock block;
    bool suspended;

    static int BaseColorId => baseColorId >= 0 ? baseColorId : baseColorId = Shader.PropertyToID("_BaseColor");
    static int ColorId => colorId >= 0 ? colorId : colorId = Shader.PropertyToID("_Color");

    // What is lit now: the chosen toy and the target the finger rests on (either may be null), with how far its dwell
    // has got (0..1; negative: none running). Anything else stays lit only while it still flashes.
    public void Show(Transform chosen, Transform hovered, float progress)
    {
        if (hovered == chosen)
            hovered = null;
        foreach (Lit entry in lit)
        {
            Look look = entry.target == chosen ? Look.Chosen : entry.target == hovered ? Look.Hovered : Look.None;
            if (look == Look.Chosen && entry.look != Look.Chosen)
                entry.flashUntil = Time.time + FlashSeconds;
            entry.look = look;
            if (look == Look.Hovered)
                entry.progress = progress;
        }
        if (chosen != null && Find(chosen) == null)
        {
            Lit entry = Add(chosen);
            entry.look = Look.Chosen;
            entry.flashUntil = Time.time + FlashSeconds;
        }
        if (hovered != null && Find(hovered) == null)
        {
            Lit entry = Add(hovered);
            entry.look = Look.Hovered;
            entry.progress = progress;
        }
        Apply();
    }

    // A short bright flash on a target just chosen or used (a box that starts the task, the toy "this" meant).
    public void Flash(Transform target)
    {
        if (target == null)
            return;
        Lit entry = Find(target) ?? Add(target);
        entry.flashUntil = Time.time + FlashSeconds;
        Apply();
    }

    // Nothing rests or is chosen any more; flashes run out by themselves.
    public void Clear()
    {
        if (lit.Count > 0)
            Show(null, null, -1f);
    }

    // Everything back as it was, at once (back to the menu, disabled).
    public void ClearAll()
    {
        foreach (Lit entry in lit)
            Restore(entry);
        lit.Clear();
    }

    // The true colours for a moment (a capture for the vision model), then the highlight again.
    public void Suspend()
    {
        if (suspended)
            return;
        suspended = true;
        foreach (Lit entry in lit)
            Restore(entry);
    }

    public void Resume()
    {
        if (!suspended)
            return;
        suspended = false;
        Apply();
    }

    // Each frame: the pulse, and flashes running out.
    public void Update()
    {
        if (lit.Count > 0)
            Apply();
    }

    void Apply()
    {
        float now = Time.time;
        for (int i = lit.Count - 1; i >= 0; i--)
        {
            Lit entry = lit[i];
            bool flashing = now < entry.flashUntil;
            if (entry.target == null || (entry.look == Look.None && !flashing))
            {
                Restore(entry);
                lit.RemoveAt(i);
                continue;
            }
            if (suspended)
                continue;
            float steady = entry.look == Look.Chosen ? ChosenTint
                : entry.look == Look.Hovered ? (entry.progress >= 0f ? Mathf.Lerp(HoverTint, HoverTintFull, Mathf.Clamp01(entry.progress)) : HoverTint)
                : 0f;
            Color tint = entry.look == Look.Hovered && !flashing ? HoverColor : ChosenColor;
            float amount = flashing ? Mathf.Lerp(steady, FlashTint, (entry.flashUntil - now) / FlashSeconds)
                : entry.look == Look.Hovered ? steady + HoverPulse * Mathf.Sin(now * PulseHz * 2f * Mathf.PI) : steady;
            Tint(entry, tint, Mathf.Clamp01(amount));
        }
    }

    void Tint(Lit entry, Color tint, float amount)
    {
        if (block == null)
            block = new MaterialPropertyBlock();
        foreach (Part part in entry.parts)
        {
            if (part.renderer == null)
                continue;
            Color color = Color.Lerp(part.color, tint, amount);
            color.a = part.color.a;
            block.Clear();
            block.SetColor(BaseColorId, color);
            block.SetColor(ColorId, color);
            part.renderer.SetPropertyBlock(block, part.index);
        }
    }

    static void Restore(Lit entry)
    {
        foreach (Part part in entry.parts)
            if (part.renderer != null)
                part.renderer.SetPropertyBlock(null, part.index);
    }

    Lit Find(Transform target)
    {
        foreach (Lit entry in lit)
            if (entry.target == target)
                return entry;
        return null;
    }

    // The target's mesh renderers with a colour to tint, each material slot with its own colour.
    Lit Add(Transform target)
    {
        var entry = new Lit { target = target };
        int uiLayer = LayerMask.NameToLayer("UI");
        foreach (Renderer renderer in target.GetComponentsInChildren<Renderer>())
        {
            if (!(renderer is MeshRenderer || renderer is SkinnedMeshRenderer) || renderer.gameObject.layer == uiLayer ||
                renderer.HasPropertyBlock())
                continue;
            Material[] materials = renderer.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                Material material = materials[i];
                if (material == null)
                    continue;
                bool hasBase = material.HasProperty(BaseColorId);
                if (!hasBase && !material.HasProperty(ColorId))
                    continue;
                entry.parts.Add(new Part
                {
                    renderer = renderer,
                    index = i,
                    color = hasBase ? material.GetColor(BaseColorId) : material.GetColor(ColorId)
                });
            }
        }
        lit.Add(entry);
        return entry;
    }
}
