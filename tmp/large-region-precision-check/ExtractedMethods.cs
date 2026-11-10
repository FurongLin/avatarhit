using Newtonsoft.Json.Linq;
using System.Text.RegularExpressions;

partial class Harness
{
    bool TryResolveCorrectionToy(JObject answer, CapturedView view, bool notThisToy, out Transform target, out Vector2 confirmedPixel, out string reason)
    {
        target = null;
        confirmedPixel = Vector2.zero;
        reason = "The visible target points did not agree on one matching toy.";
        string label = (answer.Value<string>("label") ?? string.Empty).Trim();
        string kind = (answer.Value<string>("kind") ?? string.Empty).Trim();
        if (label.Length == 0 || kind.Length == 0 || !TryReadPoint(answer, out float x, out float y))
            return false;
        var points = new List<Vector2> { new Vector2(x, y) };
        if (answer["supportPoints"] is JArray support)
            foreach (JToken entry in support)
            {
                if (!(entry is JArray pair) || pair.Count != 2 || points.Count >= 3)
                    continue;
                float px = pair[GeminiCoordinates ? 1 : 0].Value<float>();
                float py = pair[GeminiCoordinates ? 0 : 1].Value<float>();
                if (!(px >= 0f && px <= CoordinateScale && py >= 0f && py <= CoordinateScale))
                    continue;
                var next = new Vector2(px, py);
                if (!points.Exists(existing => Vector2.Distance(existing, next) < 2f))
                    points.Add(next);
            }
        var votes = new Dictionary<Transform, int>();
        var confirmedPixels = new Dictionary<Transform, Vector2>();
        var hitNotes = new List<string>();
        foreach (Vector2 pixel in points)
        {
            Ray ray = view.ViewportPointToRay(pixel.x / CoordinateScale, 1f - pixel.y / CoordinateScale);
            bool hit = TryToyAlong(ray, out Transform toy);
            string rejectReason = !hit ? "no-hit" : correctionRejectedSources.Contains(toy) ? "rejected-source-instance"
                : rejectedTargets.Contains(toy) ? "rejected-candidate" : notThisToy && toy == taskSource ? "current-source-rejected"
                : !view.IsTargetInsideSelectionRegion(toy) ? "outside-region" : ToyKindConflicts(kind, toy) ? "category-mismatch" : string.Empty;
            bool accepted = rejectReason.Length == 0;
            hitNotes.Add(pixel.ToString("F1") + " reached " + NameOf(toy) + (accepted ? " (matching)" : " (" + rejectReason + ")"));
            LogInteraction("correction_point_hit", "pixel=" + pixel.ToString("F1") + "; hit=" + NameOf(toy) +
                "; label=" + label + "; accepted=" + accepted + "; rejectReason=" + (accepted ? "none" : rejectReason));
            if (!accepted)
                continue;
            votes.TryGetValue(toy, out int count);
            votes[toy] = count + 1;
            if (count == 0)
                confirmedPixels[toy] = pixel;
        }
        foreach (KeyValuePair<Transform, int> vote in votes)
            if (vote.Value >= 2)
            {
                target = vote.Key;
                confirmedPixel = confirmedPixels[target];
                LogInteraction("correction_point_consensus", target.name + "; hits=" + vote.Value + "/" + points.Count);
                return true;
            }
        reason += " " + string.Join("; ", hitNotes);
        return false;
    }

    bool ToyKindConflicts(string label, Transform target)
    {
        if (NamesToy(label, target))
            return false;
        foreach (Shape toy in SceneToys())
            if (toy.root != null && NamesToy(label, toy.root))
                return true;
        return false;
    }

    JObject CorrectionToySchema()
    {
        JObject schema = PointSchema();
        var properties = (JObject)schema["properties"];
        properties["label"] = new JObject { ["type"] = "string", ["maxLength"] = 96 };
        properties["kind"] = new JObject { ["type"] = "string", ["maxLength"] = 32 };
        properties["supportPoints"] = new JObject
        {
            ["type"] = "array", ["items"] = NumberArray(2), ["minItems"] = 2, ["maxItems"] = 2
        };
        ((JArray)schema["required"]).Add("label");
        ((JArray)schema["required"]).Add("kind");
        ((JArray)schema["required"]).Add("supportPoints");
        return schema;
    }

    static bool BoxNumberIsSourceLocation(string words)
    {
        string text = words ?? string.Empty;
        if (Regex.IsMatch(text, @"\b(?:into|inside)\s+(?:the\s+)?box\b", RegexOptions.IgnoreCase))
            return false;
        return Regex.IsMatch(text,
            @"\b(?:next\s+to|close\s+to|adjacent\s+to|near|beside|behind|in\s+front\s+of|to\s+the\s+(?:left|right)\s+of|left\s+of|right\s+of|under|above)\s+(?:the\s+)?box\b",
            RegexOptions.IgnoreCase);
    }

    static bool TryExplicitCorrectionDestination(string words, out string destinationWords)
    {
        string text = Regex.Replace(words ?? string.Empty, @"\s+", " ");
        MatchCollection matches = Regex.Matches(text, @"\b(?:into|inside|to|in)\s+(?:the\s+)?box\b", RegexOptions.IgnoreCase);
        for (int i = matches.Count - 1; i >= 0; i--)
        {
            Match match = matches[i];
            string prefix = text.Substring(0, match.Index).TrimEnd();
            if (Regex.IsMatch(prefix, @"\b(?:next|adjacent|close)$", RegexOptions.IgnoreCase))
                continue;
            destinationWords = text.Substring(match.Index);
            return true;
        }
        destinationWords = string.Empty;
        return false;
    }

    bool TryReadPoint(JObject answer, out float x, out float y)
    {
        x = y = -1f;
        if (GeminiCoordinates)
        {
            if (!(answer["point"] is JArray point) || point.Count < 2)
                return false;
            y = point[0].Value<float>(); x = point[1].Value<float>();
        }
        else
        {
            float? readX = answer.Value<float?>("x"), readY = answer.Value<float?>("y");
            if (!readX.HasValue || !readY.HasValue)
                return false;
            x = readX.Value; y = readY.Value;
        }
        return x >= 0f && x <= CoordinateScale && y >= 0f && y <= CoordinateScale;
    }

    JObject PointSchema()
    {
        var properties = new JObject { ["found"] = new JObject { ["type"] = "boolean" } };
        if (GeminiCoordinates)
            properties["point"] = NumberArray(2);
        else
        {
            properties["x"] = new JObject { ["type"] = "number" };
            properties["y"] = new JObject { ["type"] = "number" };
        }
        var required = new JArray("found");
        foreach (JProperty property in properties.Properties())
            if (property.Name != "found")
                required.Add(property.Name);
        return new JObject { ["type"] = "object", ["properties"] = properties, ["required"] = required };
    }

    static JObject NumberArray(int count)
    {
        return new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "number" }, ["minItems"] = count, ["maxItems"] = count };
    }


    bool ResolveChecked(JObject answer, CapturedView view, bool notThisToy, out Transform target, out Vector2 confirmedPixel)
    {
        target = null;
        confirmedPixel = Vector2.zero;
        float x = 0f, y = 0f;
        try
        {
            // The following expression is extracted from the real FindCorrectedTarget caller.
            bool found = answer != null && answer.Value<bool?>("found") == true && TryReadPoint(answer, out x, out y);
            return found && TryResolveCorrectionToy(answer, view, notThisToy, out target, out confirmedPixel, out string _);
        }
        catch (Exception)
        {
            target = null;
            confirmedPixel = Vector2.zero;
            return false;
        }
    }

}
