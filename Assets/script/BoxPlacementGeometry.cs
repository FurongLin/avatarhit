using UnityEngine;

// Read-only placement evidence for the project's five-board, upward-facing Grid_Unit trays.
// The sign and the outer bounds are deliberately excluded: resting on a rim is not being inside the box.
public static class BoxPlacementGeometry
{
    public static bool TryGetInterior(Transform box, out Bounds localInterior, out string reason)
    {
        localInterior = default;
        reason = string.Empty;
        if (!box || !box.gameObject.activeInHierarchy)
            return Fail("The destination box is missing or inactive.", out reason);
        if (Vector3.Dot(-box.forward, Vector3.up) < .98f)
            return Fail("The box opening is not facing upward.", out reason);
        if (!TryBoard(box, "Left_Wall", out Bounds left) || !TryBoard(box, "Right_Wall", out Bounds right) ||
            !TryBoard(box, "Bottom_Board", out Bounds bottom) || !TryBoard(box, "Top_Board", out Bounds top) ||
            !TryBoard(box, "Back_Wall", out Bounds floor))
            return Fail("The box requires five enabled, aligned board BoxColliders.", out reason);

        Vector3 minimum = new Vector3(left.max.x, bottom.max.y,
            Mathf.Max(Mathf.Max(left.min.z, right.min.z), Mathf.Max(bottom.min.z, top.min.z)));
        Vector3 maximum = new Vector3(right.min.x, top.min.y, floor.min.z);
        if (minimum.x >= maximum.x || minimum.y >= maximum.y || minimum.z >= maximum.z ||
            floor.min.x > minimum.x + .001f || floor.max.x < maximum.x - .001f ||
            floor.min.y > minimum.y + .001f || floor.max.y < maximum.y - .001f)
            return Fail("The box boards do not enclose a usable interior above their support floor.", out reason);
        localInterior.SetMinMax(minimum, maximum);
        return true;
    }

    // This is a snapshot, not a settling coroutine. False means unverified, never a fabricated placement time.
    // The caller decides when to sample it; no pose, Rigidbody, collider or task state is changed.
    public static bool TryIsInside(Transform target, Transform box, out string reason)
    {
        if (!TryGetInterior(box, out Bounds interior, out reason))
            return false;
        if (!target || !target.gameObject.activeInHierarchy)
            return Fail("The target toy is missing or inactive.", out reason);
        Rigidbody body = target.GetComponent<Rigidbody>();
        if (!body || body.isKinematic)
            return Fail("The target toy is still held or has no released dynamic Rigidbody.", out reason);
        if (!TryToyBounds(target, body, box, out Bounds toy))
            return Fail("The target toy has no enabled physical collider.", out reason);

        Vector3 centre = box.InverseTransformPoint(body.worldCenterOfMass);
        Vector3 scale = new Vector3(box.TransformVector(Vector3.right).magnitude,
            box.TransformVector(Vector3.up).magnitude, box.TransformVector(Vector3.forward).magnitude);
        if (Mathf.Min(scale.x, Mathf.Min(scale.y, scale.z)) < .00001f)
            return Fail("The destination box has an invalid scale.", out reason);
        Vector3 tolerance = new Vector3(.005f / scale.x, .005f / scale.y, .005f / scale.z);
        if (centre.x < interior.min.x || centre.x > interior.max.x || centre.y < interior.min.y ||
            centre.y > interior.max.y || centre.z < interior.min.z || centre.z > interior.max.z + tolerance.z)
            return Fail("The target toy's centre of mass is outside the box interior.", out reason);
        if (toy.min.x < interior.min.x - tolerance.x || toy.max.x > interior.max.x + tolerance.x ||
            toy.min.y < interior.min.y - tolerance.y || toy.max.y > interior.max.y + tolerance.y)
            return Fail("The target toy crosses an inner wall or rests across the box rim.", out reason);

        // In a laid-flat tray +local Z points down. Back_Wall.min.z is the actual inside support face.
        float bottomGapMetres = (interior.max.z - toy.max.z) * scale.z;
        if (bottomGapMetres < -.015f || bottomGapMetres > .04f)
            return Fail("The target toy is not near the box's inside support floor.", out reason);
        if (body.linearVelocity.sqrMagnitude > .0025f || body.angularVelocity.sqrMagnitude > .04f)
            return Fail("The target toy has not settled yet.", out reason);
        reason = string.Empty;
        return true;
    }

    static bool TryBoard(Transform box, string name, out Bounds bounds)
    {
        bounds = default;
        Transform part = box.Find(name);
        BoxCollider shape = part ? part.GetComponent<BoxCollider>() : null;
        if (!shape || !shape.enabled || shape.isTrigger || !part.gameObject.activeInHierarchy)
            return false;
        // The existing trays use unrotated board cubes below the root. Reject an unknown layout rather than
        // interpreting a rotated collider's enclosing bounds as a real inner wall.
        for (int axis = 0; axis < 3; axis++)
        {
            Vector3 direction = axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward;
            Vector3 relative = box.InverseTransformVector(part.TransformVector(direction)).normalized;
            if (Mathf.Abs(Vector3.Dot(relative, direction)) < .999f)
                return false;
        }
        bounds = TransformedBounds(box, part, new Bounds(shape.center, shape.size));
        return true;
    }

    static bool TryToyBounds(Transform target, Rigidbody body, Transform box, out Bounds bounds)
    {
        bounds = default;
        bool found = false;
        foreach (Collider shape in target.GetComponentsInChildren<Collider>())
        {
            if (!shape.enabled || shape.isTrigger || shape.attachedRigidbody != body)
                continue;
            Bounds part;
            if (shape is BoxCollider cube)
                part = TransformedBounds(box, cube.transform, new Bounds(cube.center, cube.size));
            else if (shape is MeshCollider mesh && mesh.sharedMesh != null)
                part = TransformedBounds(box, mesh.transform, mesh.sharedMesh.bounds);
            else
                // Other collider types retain a conservative physical envelope; they can be unverified,
                // but this never turns an outside/rim placement into an inside placement.
                part = TransformedBounds(box, null, shape.bounds);
            if (found) bounds.Encapsulate(part); else { bounds = part; found = true; }
        }
        return found;
    }

    static Bounds TransformedBounds(Transform box, Transform part, Bounds source)
    {
        Bounds result = default;
        for (int corner = 0; corner < 8; corner++)
        {
            Vector3 point = new Vector3((corner & 1) == 0 ? source.min.x : source.max.x,
                (corner & 2) == 0 ? source.min.y : source.max.y, (corner & 4) == 0 ? source.min.z : source.max.z);
            if (part != null) point = part.TransformPoint(point);
            point = box.InverseTransformPoint(point);
            if (corner == 0) result = new Bounds(point, Vector3.zero); else result.Encapsulate(point);
        }
        return result;
    }

    static bool Fail(string message, out string reason) { reason = message; return false; }
}
