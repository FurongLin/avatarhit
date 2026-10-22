using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// Scene-view selection helpers for toys and grids.
// Clicks are handled by [SelectionBase] on SelectAsWhole. Unity's rectangle (marquee) selection
// instead returns the outermost prefab root (the whole KidsRoom), so the marquee is re-picked here
// and reduced to the marked whole objects inside it. Hierarchy selection is left untouched.
[InitializeOnLoad]
public static class SelectAsWholeTools
{
    const float DragThreshold = 6f;   // pixels; below this it is a click, which [SelectionBase] already handles
    static Vector2 mouseDownPosition;
    static bool pressed, dragging;
    static Object[] selectionAtPress = new Object[0];
    static GameObject[] marqueeWholes = new GameObject[0];

    static SelectAsWholeTools()
    {
        // beforeSceneGui sees the raw mouse events before the Scene view's rectangle selection uses them.
        SceneView.beforeSceneGui += WatchMarquee;
    }

    static void WatchMarquee(SceneView view)
    {
        Event current = Event.current;
        if (current.button != 0) return;
        switch (current.rawType)
        {
            case EventType.MouseDown:
                pressed = true; dragging = false; mouseDownPosition = current.mousePosition;
                selectionAtPress = Selection.objects;
                break;
            case EventType.MouseDrag:
                if (pressed && (current.mousePosition - mouseDownPosition).magnitude > DragThreshold) dragging = true;
                break;
            case EventType.MouseUp:
                if (pressed && dragging)
                {
                    // Pick the same rectangle without prefab-root lifting, then keep only marked whole objects.
                    Vector2 end = current.mousePosition;
                    Rect marquee = Rect.MinMaxRect(Mathf.Min(mouseDownPosition.x, end.x), Mathf.Min(mouseDownPosition.y, end.y),
                        Mathf.Max(mouseDownPosition.x, end.x), Mathf.Max(mouseDownPosition.y, end.y));
                    var wholes = HandleUtility.PickRectObjects(marquee, false)
                        .Select(picked => picked.GetComponentInParent<SelectAsWhole>(true))
                        .Where(whole => whole != null).Select(whole => whole.gameObject).Distinct().ToArray();
                    // Shift / Ctrl / Cmd add to the previous selection, like Unity's marquee.
                    bool additive = current.shift || current.control || current.command;
                    marqueeWholes = wholes.Length > 0 && additive
                        ? selectionAtPress.OfType<GameObject>().Concat(wholes).Distinct().ToArray() : wholes;
                    // The marquee commits its own selection on this MouseUp; replace it afterwards.
                    EditorApplication.delayCall += ApplyMarquee;
                }
                pressed = false; dragging = false;
                break;
        }
    }

    static void ApplyMarquee()
    {
        // Dragging a move/rotate handle or orbiting keeps the selection; only a marquee changes it.
        // With no marked object in the rectangle, keep Unity's own result.
        if (marqueeWholes.Length == 0 || Selection.objects.SequenceEqual(selectionAtPress)) return;
        Selection.objects = marqueeWholes;
    }

    // Toys are movable Rigidbody roots; grids are the Grid_Unit_XX roots.
    [MenuItem("Tools/Selection/Click Selects Whole Toys and Grids")]
    public static void MarkWholeObjects()
    {
        Scene scene = SceneManager.GetActiveScene();
        int added = 0;
        // Grids may have no Rigidbody (the scene's Grid_Unit_XX roots only have a Transform), so match them by name.
        var toys = Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .Where(body => !body.isKinematic && !ToyArranger.IsContainer(body)).Select(body => body.gameObject);
        var grids = Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .Where(t => t.name.StartsWith("Grid_Unit_")).Select(t => t.gameObject);
        var roots = toys.Concat(grids).Where(g => g.scene == scene).Distinct();
        foreach (GameObject root in roots)
        {
            if (root.GetComponent<SelectAsWhole>() != null || root.GetComponentInParent<ClawDrone>(true) != null) continue;
            Undo.AddComponent<SelectAsWhole>(root);
            added++;
        }
        EditorSceneManager.MarkSceneDirty(scene);
        Debug.Log("[Selection] Marked " + added + " toys/grids to select as a whole. Save the scene to keep it.");
    }

    [MenuItem("Tools/Selection/Click Selects Whole: Mark Selected Objects")]
    public static void MarkSelected()
    {
        foreach (GameObject target in Selection.gameObjects)
            if (target.GetComponent<SelectAsWhole>() == null)
                Undo.AddComponent<SelectAsWhole>(target);
    }

    [MenuItem("Tools/Selection/Click Selects Whole: Mark Selected Objects", true)]
    static bool CanMarkSelected() => Selection.gameObjects.Length > 0;

    [MenuItem("Tools/Selection/Click Selects Whole: Remove All Marks")]
    public static void RemoveAll()
    {
        foreach (var mark in Object.FindObjectsByType<SelectAsWhole>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            Undo.DestroyObjectImmediate(mark);
    }
}
