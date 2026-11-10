using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// Clarifying by showing instead of words alone. When the model cannot tell which object (or box) the user means,
// the drone flies to the likeliest candidates one by one and asks about each on its own display: Is this the "pink
// bear"? / Is this the destination? When the user stares at the drone during a task, it stops and asks what is
// wrong; the user can let it continue or correct it.
public partial class SceneVision
{
    [Header("Clarify by showing")]
    [Tooltip("When the target is unclear, the drone points at the likeliest candidates one by one and asks about each.")]
    [SerializeField] private bool showCandidatesWithDrone = true;
    [SerializeField, Range(1, 5)] private int maxCandidates = 3;

    private struct Candidate
    {
        public string label;
        public Transform target;
        public Vector3 point;   // where to put things, for a destination
        public CapturedView view;   // the pointing region in the image that established this candidate
    }

    // A target the model located earlier in this conversation, with the image its point belongs to,
    // so a choice from the candidates needs no new full decision.
    private sealed class Evidence
    {
        public string label;
        public float x, y;
        public string image;
        public CapturedView view;
    }

    private readonly List<Candidate> tour = new List<Candidate>();
    private int tourIndex = -1;
    private bool tourForDestination, waitingForShowArrival;
    private Transform pinnedSource, pinnedDestination;
    private CapturedView pinnedSourceRegionView;
    private bool hasPinnedSourceRegionView;
    private Vector3 pinnedDestinationPoint;
    private Evidence knownObject, knownDestination;
    private readonly HashSet<Transform> rejectedTargets = new HashSet<Transform>();
    private readonly List<string> rejectedLabels = new List<string>();
    private DroneDialogUI dialog;

    // The running task's conversation, restored when the user stops the drone to correct it.
    private readonly List<VisionMessage> taskConversation = new List<VisionMessage>();
    private string taskCommand = string.Empty, taskHistory = string.Empty;
    private Transform taskSource, taskDestination;
    private Vector3 taskPlacePoint;

    private bool Touring => tourIndex >= 0;
    private const float CandidateTolerance = 0.06f;
    // Of the 10 votes across a candidate box, fewer than this for its best toy: the box missed it (see AddCandidate).
    private const int MinCandidateVotes = 4;

    // Whole replies only, after trailing punctuation is removed: "yes, the pink one" is a description, not a bare yes.
    private static readonly Regex YesReply = new Regex(
        @"^(?:yes|yeah|yep|yup|sure|ok|okay|correct|right|exactly|this one|that one|it is|that'?s (?:it|right|correct|the one)|是|是的|对|对的|没错|就是它|就是这个|好的?)" +
        @"(?:[\s,.!]+(?:please|thanks|thank you|this one|that one|it is|that'?s (?:it|right|the one)|go ahead|continue))*$",
        RegexOptions.IgnoreCase);
    private static readonly Regex NoReply = new Regex(
        @"^(?:no|nope|nah|not (?:this|that|it)(?: one)?|wrong(?: one)?|next(?: one)?|the next one|another one|不是|不对|错了|下一个|换一个)" +
        @"(?:[\s,.!]+(?:please|thanks|no|nope|next(?: one)?|not (?:this|that|it)(?: one)?|wrong(?: one)?|another one))*$",
        RegexOptions.IgnoreCase);
    private static readonly Regex BackReply = new Regex(@"^(?:go back|back|(?:the )?previous(?: one)?|上一个)$", RegexOptions.IgnoreCase);
    private static readonly Regex ContinueReply = new Regex(
        @"^(?:continue|go on|go ahead|keep going|carry on|proceed|fine|it'?s fine|that'?s fine|nothing|nothing'?s wrong|no problem|all good|" +
        @"it'?s (?:ok|okay|all right|alright)|继续|没事|没问题|没什么)(?:[\s,.!]+(?:please|thanks))*$",
        RegexOptions.IgnoreCase);
    private static readonly Regex NumberReply = new Regex(
        @"^(?:(?:it'?s|it is|i mean|the)\s+)*(?:(?:number|option|candidate|no\.?|#)\s*)?(1|2|3|4|5|one|two|three|four|five|first|second|third|fourth|fifth|last|1st|2nd|3rd|4th|5th)(?:\s+one)?(?:[\s,.!]+please)?$" +
        @"|^第?([一二三四五12345])(?:个|号)$",
        RegexOptions.IgnoreCase);
    // "No" or "no, the brown one": either way the one shown is not it.
    private static readonly Regex StartsWithNo = new Regex(@"^(?:(?:no|nope|nah|not (?:this|that|it)|wrong)\b|不是|不对|错了)", RegexOptions.IgnoreCase);
    private static readonly Regex MentionsPlace = new Regex(@"\b(?:in|into|on|onto|to|inside)\b|里|上", RegexOptions.IgnoreCase);
    private static readonly Regex MentionsBox = new Regex(@"\b(?:box|boxes|destination)\b|盒|箱", RegexOptions.IgnoreCase);


    void Update()
    {
        if (Touring && waitingForShowArrival && robotMove != null && robotMove.IsShowingTarget)
            AskAboutCandidate();
        UpdateCorrections();
        UpdateGestures();
        UpdatePointingPictures();
    }


    // ---------- Finding candidates ----------

    // Ask the model which things the user could mean, then keep those a ray reaches: whole toys for the object,
    // boxes (their inside floor) for the destination. Candidates the user turned down are left out.
    IEnumerator FindCandidates(string base64Image, CapturedView view, VisionCommandResult result)
    {
        // The model asks about the object first; it is settled once picked or named, then the box is unclear.
        tourForDestination = pinnedSource != null || (pinnedDestination == null &&
            !string.IsNullOrWhiteSpace(result.objectLabel) && string.IsNullOrWhiteSpace(result.destinationLabel));
        ShowRayTargetFirst();
        PublishTaskStatus("Finding the likeliest " + (tourForDestination ? "boxes" : "objects") + " to show you...");
        Say("Hmm, which one?", "Let me find the likeliest ones...");
        if (debugOverlay != null)
            debugOverlay.ShowMessage("Finding candidates to show the user...");

        string said = "A user gave this instruction to a flying drone: \"" + PendingOriginalCommand + "\"";
        string latest = LatestUserReply();
        if (latest.Length > 0 && latest != PendingOriginalCommand)
            said += " and then said: \"" + latest + "\"";
        string question = tourForDestination
            ? said + ". The drone knows which object to move but not where to put it, so it asked: \"" + result.question + "\". " +
              "List up to " + maxCandidates + " numbered boxes the user may mean, most likely first. Each box has a white sign " +
              "above it that shows its number. For each box give the label \"box N\" and the bounding box of its white number sign. "
            : said + ". It is not clear which object the user means; the drone asked: \"" + result.question + "\". " +
              "List up to " + maxCandidates + " different objects in the image that the user could mean, most likely first. " +
              "Each must match every word the user said about the object (its kind, color and position). Give each a short " +
              "label that tells it apart from the others by color and position, e.g. \"brown teddy bear next to box 2\", " +
              "and its bounding box. ";
        if (rejectedLabels.Count > 0)
            question += "The user already said it is not: " + string.Join("; ", rejectedLabels) + ". ";
        question += BoxWording + " Ignore text overlays and the flying drone itself; toy robots are ordinary toys." +
            (droneNote.Length > 0 ? " " + droneNote : string.Empty) + (pointingNote.Length > 0 ? " " + pointingNote : string.Empty);

        JObject reply = null;
        yield return AskAboutImage(question, base64Image, CreateCandidateSchema(), answer => reply = answer);
        JArray listed = reply != null ? reply["candidates"] as JArray : null;
        if (listed == null)
            yield break;
        Debug.Log("[SceneVision] Candidates from the model: " + listed.ToString(Formatting.None));
        // Every box the model gave, with what became of it, for the debug image.
        var boxes = new List<Rect>();
        var outcomes = new List<string>();
        var kept = new List<bool>();
        foreach (JToken item in listed)
        {
            if (!(item is JObject entry))
                continue;
            try
            {
                string label = Regex.Replace(entry.Value<string>("label") ?? string.Empty, @"\s+", " ").Trim();
                if (label.Length > 0 && TryReadBox(entry, out Rect box))
                {
                    int before = tour.Count;
                    string outcome = AddCandidate(ShortText(label, LabelMaxLength), box, view);
                    boxes.Add(box);
                    outcomes.Add(ShortText(label, 28) + " -> " + outcome);
                    kept.Add(tour.Count > before);
                }
            }
            catch (System.Exception exception)
            {
                Debug.LogWarning("[SceneVision] Skipping an unreadable candidate: " + exception.Message);
            }
        }
        if (debugOverlay != null)
            debugOverlay.ShowCandidateBoxes(boxes, outcomes, kept);
    }

    string LatestUserReply()
    {
        for (int i = conversation.Count - 1; i > 0; i--)
            if (conversation[i].role == "user")
            {
                string text = conversation[i].content.Trim().TrimEnd(TerminalPunctuation).Trim();
                if (!YesReply.IsMatch(text) && !NoReply.IsMatch(text))
                    return conversation[i].content.Trim();
            }
        return string.Empty;
    }

    // Rays across the model's box vote for what it means (the centre counts twice): its centre alone often lands on
    // a neighbouring toy. A box that mostly covers something already turned down is not a new candidate, nor one whose
    // best toy has only a few votes: then the box missed what it was drawn around and only its edge met a neighbour
    // (a "yellow duck" box that became a flashlight with 3 of 10). Returns what became of it, for the debug image.
    string AddCandidate(string label, Rect box, CapturedView view)
    {
        if (tour.Count >= maxCandidates)
            return "not needed";
        if (box.xMin < 0f || box.xMax > CoordinateScale || box.yMin < 0f || box.yMax > CoordinateScale)
            return "outside the image";
        if (!tourForDestination && view.HasSelectionRegion && !SourcePointInsideRegion(view, box.center.x, box.center.y))
            return "outside pointing region";
        var votes = new Dictionary<Transform, int>();
        var places = new Dictionary<Transform, Vector3>();
        for (int i = 1; i <= 3; i++)
            for (int j = 1; j <= 3; j++)
            {
                Ray ray = view.ViewportPointToRay(Mathf.Lerp(box.xMin, box.xMax, i / 4f) / CoordinateScale,
                    1f - Mathf.Lerp(box.yMin, box.yMax, j / 4f) / CoordinateScale);
                Vector3 point = Vector3.zero;
                if (!(tourForDestination ? TryBoxAlong(ray, pinnedSource, out Transform target, out point) : TryToyAlong(ray, out target)))
                    continue;
                votes.TryGetValue(target, out int count);
                votes[target] = count + (i == 2 && j == 2 ? 2 : 1);
                places[target] = point;
            }
        Transform best = null;
        foreach (KeyValuePair<Transform, int> vote in votes)
            if (best == null || vote.Value > votes[best])
                best = vote.Key;
        if (best != null && !tourForDestination && votes[best] < MinCandidateVotes)
        {
            Debug.Log("[SceneVision] Candidate \"" + label + "\" left out: its box mostly missed " + best.name + " (" +
                votes[best] + " of 10 votes).");
            return "only edge on " + best.name + " (" + votes[best] + "/10)";
        }
        // A small toy the box only just misses.
        if (best == null && !tourForDestination && TryToyNear(view.ViewportPointToRay(box.center.x / CoordinateScale,
                1f - box.center.y / CoordinateScale), out Transform near))
            best = near;
        if (best == null)
        {
            Debug.Log("[SceneVision] Candidate \"" + label + "\" in " + box + " reached no " + (tourForDestination ? "box." : "pickable toy."));
            return "nothing there";
        }
        if (rejectedTargets.Contains(best) || best == pinnedSource)
            return best.name + " (turned down)";
        if (!tourForDestination && !view.IsTargetInsideSelectionRegion(best))
            return best.name + " (outside pointing region)";
        foreach (Candidate known in tour)
            if (known.target == best)
                return best.name + " (again)";
        tour.Add(new Candidate { label = label, target = best, point = places.TryGetValue(best, out Vector3 place) ? place : Vector3.zero,
            view = view });
        Debug.Log("[SceneVision] Candidate " + tour.Count + ": \"" + label + "\" -> " + best.name +
            (votes.Count > 0 ? " (" + votes[best] + " of 10 votes)" : " (near miss)"));
        return best.name + (votes.Count > 0 ? " (" + votes[best] + "/10)" : " (near)");
    }

    // A broad-region trial must still execute when visual grounding is uncertain. Choose only an actual movable
    // toy in that floor region, preferring a named category and then the circle centre; this is an explicit guess.
    bool TryRegionExecutionFallback(CapturedView view, string description, Transform exclude, out Transform target, out string reason)
    {
        target = null;
        reason = "No active floor pointing region is available.";
        if (!view.HasSelectionRegion)
            return false;
        bool categoryMatched = false;
        float bestDistance = float.PositiveInfinity;
        string words = description ?? string.Empty;
        foreach (Shape shape in SceneToys())
        {
            Transform toy = shape.root;
            if (toy == null || !toy.gameObject.activeInHierarchy || toy == exclude || IsHeld(toy) ||
                correctionRejectedSources.Contains(toy) || rejectedTargets.Contains(toy) ||
                !view.IsTargetInsideSelectionRegion(toy) || !TryShapeBounds(shape, out Bounds bounds))
                continue;
            Rigidbody body = toy.GetComponent<Rigidbody>();
            if (body == null || body.isKinematic || (robotMove != null && toy.IsChildOf(robotMove.transform)))
                continue;
            bool matches = NamesToy(words, toy);
            Vector3 offset = bounds.center - view.SelectionRegionCenter;
            offset.y = 0f;
            float distance = offset.sqrMagnitude;
            if (target != null && !(matches && !categoryMatched) && (matches != categoryMatched || distance >= bestDistance))
                continue;
            target = toy;
            categoryMatched = matches;
            bestDistance = distance;
        }
        if (target == null)
        {
            reason = "No eligible movable toy remains inside the broad pointing region.";
            return false;
        }
        reason = "Uncertain broad-region execution choice; " + (categoryMatched ? "named category preferred" : "nearest eligible toy") +
            "; distance from floor-circle centre=" + Mathf.Sqrt(bestDistance).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) +
            " m. The model did not identify a verified target point.";
        LogInteraction("region_execution_fallback", "target=" + target.name + "; " + reason +
            "; description=" + ShortText(words, 120));
        return true;
    }

    // Keep precise multi-point grounding as the first choice. A miss is still executable: use the user's category,
    // actual model-point hits and proximity, inside the broad circle or (without a circle) the captured view.
    bool TryCorrectionExecutionFallback(CapturedView view, string description, Transform exclude,
        List<Vector2> pixels, out Transform target, out string reason)
    {
        target = null;
        reason = "No eligible movable toy remains in the captured search area.";
        var hits = new Dictionary<Transform, int>();
        foreach (Vector2 pixel in pixels)
            if (TryToyAlong(view.ViewportPointToRay(pixel.x / CoordinateScale, 1f - pixel.y / CoordinateScale), out Transform hit))
            {
                hits.TryGetValue(hit, out int count);
                hits[hit] = count + 1;
            }
        bool bestCategory = false;
        int bestConstraints = int.MaxValue;
        int bestHits = -1;
        float bestDistance = float.PositiveInfinity;
        foreach (Shape shape in SceneToys())
        {
            Transform toy = shape.root;
            if (toy == null || !toy.gameObject.activeInHierarchy || toy == exclude || IsHeld(toy) ||
                rejectedTargets.Contains(toy) ||
                !view.IsTargetInsideSelectionRegion(toy) || !TryShapeBounds(shape, out Bounds bounds) ||
                !view.TryProjectPoint(bounds.center, out Vector2 imagePoint))
                continue;
            Rigidbody body = toy.GetComponent<Rigidbody>();
            if (body == null || body.isKinematic || !InSight(view.ViewportPointToRay(.5f, .5f).origin, bounds, toy, true))
                continue;
            bool category = NamesToy(description ?? string.Empty, toy);
            int constraints = CorrectionConstraintScore(view, toy, description);
            hits.TryGetValue(toy, out int votes);
            float distance = float.PositiveInfinity;
            foreach (Vector2 pixel in pixels)
                distance = Mathf.Min(distance, (imagePoint - pixel).sqrMagnitude);
            if (pixels.Count == 0)
            {
                Vector3 anchor = view.SearchAnchor;
                Vector3 offset = bounds.center - anchor;
                offset.y = 0f;
                distance = offset.sqrMagnitude;
            }
            if (target != null && (constraints > bestConstraints || (constraints == bestConstraints &&
                !BetterCorrectionEstimate(category, votes, distance, bestCategory, bestHits, bestDistance))))
                continue;
            target = toy;
            bestCategory = category;
            bestConstraints = constraints;
            bestHits = votes;
            bestDistance = distance;
        }
        if (target == null)
            return false;
        reason = "Estimated toy=" + target.name + "; area=" + (view.HasSelectionRegion ? "pointing circle" : "captured view") +
            "; user category match=" + bestCategory + "; description penalty=" + bestConstraints + "; model point hits=" + bestHits +
            "; remaining ties use " + (pixels.Count > 0 ? "model pixel proximity" : "search anchor proximity") +
            ". This is an execution estimate, not a verified VLM identification.";
        return true;
    }

    int CorrectionConstraintScore(CapturedView view, Transform toy, string description, bool estimating = true)
    {
        bool category = NamesToy(description ?? string.Empty, toy);
        string color = LastTargetColor(description);
        int colorPenalty = color.Length == 0 ? 0 : TryToyColorMatch(toy, color, out bool colorMatches) ? (colorMatches ? 0 : 2) : estimating ? 1 : 0;
        int directionPenalty = 0;
        Vector3 centre = TrySeenBounds(toy, out Bounds bounds) ? bounds.center : toy.position;
        if (TryCorrectionDirection(out string reference, out string direction) &&
            view.TryMatchDirection(reference, direction, centre, out bool directionMatches))
            directionPenalty = directionMatches ? 0 : 1;
        return CorrectionPreferencePenalty(category, colorPenalty, directionPenalty,
            estimating && correctionRejectedSources.Contains(toy));
    }

    // Category, then stated color, then stated side, then historical rejection. Pixel votes break equal descriptions.
    // These are preferences: if no toy satisfies every condition, a remaining candidate can still execute.
    static int CorrectionPreferencePenalty(bool category, int colorPenalty, int directionPenalty, bool previouslyRejected)
    {
        return (category ? 0 : 100) + colorPenalty * 10 + directionPenalty * 3 + (previouslyRejected ? 1 : 0);
    }

    static bool BetterCorrectionEstimate(bool category, int hits, float distance,
        bool bestCategory, int bestHits, float bestDistance)
    {
        if (category != bestCategory) return category;
        if (hits != bestHits) return hits > bestHits;
        return distance < bestDistance;
    }

    // Only infer colour from a visibly rendered, single-colour main body. Textures, multiple body materials,
    // missing properties and unsupported/negated colour words remain unknown rather than becoming hard mismatches.
    bool TryToyColorMatch(Transform toy, string targetDescription, out bool match)
    {
        match = false;
        if (toy == null || string.IsNullOrWhiteSpace(targetDescription))
            return false;
        string requested = LastTargetColor(targetDescription);
        if (requested.Length == 0)
            return false;
        Renderer main = null;
        float largestArea = 0f;
        foreach (Renderer part in toy.GetComponentsInChildren<Renderer>())
        {
            if (!part.enabled || !part.gameObject.activeInHierarchy)
                continue;
            Vector3 size = part.bounds.size;
            float area = size.x * size.y + size.y * size.z + size.z * size.x;
            if (area <= largestArea)
                continue;
            largestArea = area;
            main = part;
        }
        if (main == null)
            return false;
        Material[] materials = main.sharedMaterials;
        if (materials.Length != 1 || materials[0] == null)
            return false;
        Material material = materials[0];
        if ((material.HasProperty("_BaseMap") && material.GetTexture("_BaseMap") != null) ||
            (material.HasProperty("_MainTex") && material.GetTexture("_MainTex") != null))
            return false;
        Color color;
        if (material.HasProperty("_BaseColor"))
            color = material.GetColor("_BaseColor");
        else if (material.HasProperty("_Color"))
            color = material.GetColor("_Color");
        else
            return false;
        if (!(color.r >= 0f && color.r <= 1f && color.g >= 0f && color.g <= 1f && color.b >= 0f && color.b <= 1f) || color.a < .5f)
            return false;
        match = ColorMatchesWord(color, requested);
        return true;
    }

    static string LastTargetColor(string description)
    {
        string text = description ?? string.Empty, requested = string.Empty;
        foreach (Match word in Regex.Matches(text,
            @"\b(?:pink|brown|white|cream|beige|red|orange|yellow|green|blue|purple|black|gray|grey)\b", RegexOptions.IgnoreCase))
            if (!Regex.IsMatch(text.Substring(0, word.Index), @"\b(?:not|except|without)\s+(?:the\s+)?$", RegexOptions.IgnoreCase))
                requested = word.Value.ToLowerInvariant();
        return requested;
    }

    // Broad descriptive bands for untextured toy colours, not identity tags or material names.
    static bool ColorMatchesWord(Color color, string word)
    {
        Color.RGBToHSV(color, out float hue, out float saturation, out float value);
        bool cream = hue >= .06f && hue <= .19f && saturation >= .08f && saturation <= .42f && value >= .84f;
        switch ((word ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "pink": return (hue >= .87f || hue <= .035f) && saturation >= .12f && value >= .68f && color.g >= .40f;
            case "brown": return hue >= .025f && hue <= .15f && saturation >= .25f && value < .84f;
            case "white": return (saturation < .18f && value >= .75f) || cream;
            case "cream": case "beige": return cream || (saturation < .18f && value >= .75f);
            case "red": return (hue <= .035f || hue >= .96f) && saturation > .45f && color.g < .55f && value >= .3f;
            case "orange": return hue >= .025f && hue < .13f && saturation > .45f && value >= .84f;
            case "yellow": return hue >= .13f && hue <= .20f && saturation >= .30f && value >= .65f;
            case "green": return hue > .20f && hue < .48f && saturation >= .20f && value >= .25f;
            case "blue": return hue >= .48f && hue < .72f && saturation >= .20f && value >= .25f;
            case "purple": return hue >= .72f && hue < .87f && saturation >= .20f && value >= .25f;
            case "black": return value < .22f;
            case "gray": case "grey": return saturation < .20f && value >= .22f && value < .80f;
            default: return false;
        }
    }

    // The toy the ray reaches first.
    bool TryToyAlong(Ray ray, out Transform toy)
    {
        toy = null;
        if (!NearestVisionHit(ray, out RaycastHit hit))
            return false;
        Rigidbody body = WholeBody(hit.collider);
        if (body == null || body.isKinematic)
            return false;
        toy = body.transform;
        return true;
    }

    bool TryToyNear(Ray ray, out Transform toy)
    {
        toy = null;
        float best = float.PositiveInfinity;
        foreach (RaycastHit near in Physics.SphereCastAll(ray, CandidateTolerance, RaycastDistance, VisionLayers, QueryTriggerInteraction.Ignore))
        {
            Rigidbody body = WholeBody(near.collider);
            if (body == null || body.isKinematic || IsRobotPart(near.collider) || near.distance >= best)
                continue;
            best = near.distance;
            toy = body.transform;
        }
        return toy != null;
    }

    // The first box along the ray, looking past toys in front of it (and the toy being moved) but not through walls or
    // the floor.
    bool TryBoxAlong(Ray ray, Transform ignore, out Transform box, out Vector3 point)
    {
        box = null;
        point = Vector3.zero;
        RaycastHit[] hits = Physics.RaycastAll(ray, RaycastDistance, VisionLayers, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (RaycastHit hit in hits)
        {
            if (IsRobotPart(hit.collider) || (ignore != null && hit.collider.transform.IsChildOf(ignore)))
                continue;
            if (TryBoxOf(hit.collider, out box))
            {
                if (!TryBoxFloor(box, ignore, out RaycastHit floor))
                    return false;
                point = floor.point;
                return true;
            }
            if (WholeBody(hit.collider) == null)
                return false;
        }
        return false;
    }

    bool NearestVisionHit(Ray ray, out RaycastHit nearest)
    {
        nearest = default;
        bool found = false;
        foreach (RaycastHit hit in Physics.RaycastAll(ray, RaycastDistance, VisionLayers, QueryTriggerInteraction.Ignore))
        {
            if (IsRobotPart(hit.collider) || (found && hit.distance >= nearest.distance))
                continue;
            nearest = hit;
            found = true;
        }
        return found;
    }

    // The robot itself is never what the user points at.
    bool IsRobotPart(Collider collider)
    {
        return robotMove != null && collider.transform.IsChildOf(robotMove.transform);
    }

    static int VisionLayers
    {
        get
        {
            // Debug canvases and the drone's display use UI; they must never become a target.
            int uiLayer = LayerMask.NameToLayer("UI");
            return uiLayer >= 0 ? Physics.DefaultRaycastLayers & ~(1 << uiLayer) : Physics.DefaultRaycastLayers;
        }
    }

    JObject CreateCandidateSchema()
    {
        return new JObject
        {
            ["type"] = "object",
            ["properties"] = new JObject
            {
                ["candidates"] = new JObject { ["type"] = "array", ["maxItems"] = 5, ["items"] = BoxItemSchema() }
            },
            ["required"] = new JArray("candidates")
        };
    }


    // ---------- Showing candidates ----------

    void BeginTour(VisionCommandResult result)
    {
        IsAwaitingClarification = true;
        AttendToUser();
        var intro = new StringBuilder("I will show you the possible " + (tourForDestination ? "boxes" : "ones") + " one at a time: ");
        for (int i = 0; i < tour.Count; i++)
            intro.Append(i == 0 ? "" : ", ").Append(i + 1).Append(") ").Append(tour[i].label);
        Debug.Log("[SceneVision] Showing " + tour.Count + " candidates instead of only asking: " + result.question);
        ShowCandidate(0, intro.Append(". ").ToString());
        ClarificationRequested?.Invoke(ClarificationQuestion);
    }

    void ShowCandidate(int index, string intro = "")
    {
        tourIndex = index;
        Candidate candidate = tour[index];
        // The model is told which box was shown; on the display its name stands below the question.
        ClarificationQuestion = tourForDestination ? "Is this the destination (" + candidate.label + ")?" : CandidateQuestion(candidate);
        conversation.Add(new VisionMessage { role = "assistant", content = intro + ClarificationQuestion });
        LogInteraction("candidate", candidate.label);
        waitingForShowArrival = robotMove != null && robotMove.TryShowTarget(candidate.target);
        // The drone pointing at it is the marker; only when it cannot fly there does a tag mark the candidate.
        DroneDialogUI display = Dialog();
        if (display != null)
        {
            if (waitingForShowArrival)
                display.ClearTags();
            else
            {
                display.ShowTags(new[] { candidate.target }, "?");
                display.HighlightTag(0);
            }
        }
        // The user sees no count of candidates; only the debug overlay shows it.
        if (waitingForShowArrival)
            Say(index == 0 ? "Let me show you..." : "Then maybe this one...", candidate.label);
        else
            AskAboutCandidate();
        LastTaskStatus = "Task: " + CandidateQuestion(candidate) + "\n" + (tourForDestination ? "Destination: " : "Object: ") +
            candidate.label + "\nSay yes or no, or describe it; say cancel to stop.";
        TaskStatusChanged?.Invoke(LastTaskStatus);
        if (debugOverlay != null)
            debugOverlay.ShowMessage("Showing candidate " + Counter() + ": " + candidate.label);
    }

    void AskAboutCandidate()
    {
        waitingForShowArrival = false;
        Candidate candidate = tour[tourIndex];
        // An object is named in the question itself, a box below it.
        Say(CandidateQuestion(candidate), tourForDestination ? candidate.label : null, PointsWithRayOnly
            ? "Say yes or no, or tell me which one; you can point" : speechWithGestures
            ? "Say yes or no, or point at the one you want" : "Say yes or no, or describe the one you want");
    }

    // Is this the "pink bear"? / Is this the destination?
    string CandidateQuestion(Candidate candidate)
    {
        return tourForDestination ? "Is this the destination?" : "Is this the \"" + candidate.label + "\"?";
    }

    string Counter()
    {
        return "(" + (tourIndex + 1) + " of " + tour.Count + ")";
    }

    // Returns false when the reply belongs to the normal path: cancel, a new command, or a description for the model.
    bool HandleTourReply(string reply)
    {
        string text = reply.Trim().TrimEnd(TerminalPunctuation).Trim();
        if (IsCancellation(reply))
            return false;
        if (IsNewTransferCommand(text) && MentionsPlace.IsMatch(text))
        {
            EndTour();
            return false;
        }
        if (TryAnswerTourByRay(text))
            return true;
        Match number = NumberReply.Match(text);
        int chosen = number.Success ? CandidateNumber(number) : 0;
        if (chosen > 0 && chosen <= tour.Count)
            ChooseCandidate(chosen - 1, reply);
        else if (YesReply.IsMatch(text))
            ChooseCandidate(tourIndex, reply);
        else if (NoReply.IsMatch(text))
            RejectCandidate(reply);
        else if (BackReply.IsMatch(text) && tourIndex > 0)
        {
            RecordReply(reply);
            ShowCandidate(tourIndex - 1);
        }
        else
        {
            // A description: let the model decide from a fresh look, with the whole conversation.
            if (StartsWithNo.IsMatch(text))
                Reject(tour[tourIndex].target, tour[tourIndex].label);
            EndTour();
            Say("Let me look again...");
            return false;
        }
        return true;
    }

    void Reject(Transform target, string label)
    {
        rejectedTargets.Add(target);
        rejectedLabels.Add(label);
    }

    int CandidateNumber(Match match)
    {
        string word = (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value).ToLowerInvariant();
        switch (word)
        {
            case "1": case "one": case "first": case "1st": case "一": return 1;
            case "2": case "two": case "second": case "2nd": case "二": return 2;
            case "3": case "three": case "third": case "3rd": case "三": return 3;
            case "4": case "four": case "fourth": case "4th": case "四": return 4;
            case "5": case "five": case "fifth": case "5th": case "五": return 5;
            case "last": return tour.Count;
            default: return 0;
        }
    }

    void RejectCandidate(string reply)
    {
        Reject(tour[tourIndex].target, tour[tourIndex].label);
        RecordReply(reply);
        for (int next = tourIndex + 1; next < tour.Count; next++)
            if (!rejectedTargets.Contains(tour[next].target))
            {
                ShowCandidate(next);
                return;
            }
        // Every candidate was turned down: ask in words, and the model looks again with the whole conversation.
        EndTour();
        BeginClarification(new VisionCommandResult
        {
            needsClarification = true,
            question = "Which one do you want then? Please describe it, for example its color or what it is next to."
        });
    }

    void ChooseCandidate(int index, string reply)
    {
        Candidate chosen = tour[index];
        bool choseDestination = tourForDestination;
        if (choseDestination)
        {
            pinnedDestination = chosen.target;
            pinnedDestinationPoint = chosen.point;
            destinationLabel = chosen.label;
        }
        else
        {
            pinnedSource = chosen.target;
            pinnedSourceRegionView = chosen.view;
            hasPinnedSourceRegionView = true;
            objectLabel = chosen.label;
        }
        Debug.Log("[SceneVision] The user chose candidate " + (index + 1) + ": " + chosen.label + " (" + chosen.target.name + ")");
        LogInteraction("candidate_confirmed", "target=" + chosen.target.name + "; type=" +
            (choseDestination ? "destination" : "source") + "; destination=" + destinationLabel +
            "; originalCommand=" + PendingOriginalCommand);
        RecordReply(reply + " (the " + chosen.label + ")");
        IsAwaitingClarification = false;
        EndTour();
        Say("OK, this one!", chosen.label);
        string command = "Original transfer command: " + PendingOriginalCommand + "\nClarification conversation:" + clarificationHistory;
        StartVisionStep(command, ChoiceStep(command, choseDestination), "Chosen: " + chosen.label);
    }

    // Use what the model already located for the other target; ask it again with the whole conversation only when
    // nothing usable is known. The chosen target stays pinned either way.
    IEnumerator ChoiceStep(string command, bool choseDestination)
    {
        bool otherPinned = choseDestination ? pinnedSource != null : pinnedDestination != null;
        Evidence other = otherPinned ? null : choseDestination ? knownObject : knownDestination;
        // A destination named as a numbered box needs no point from the model either.
        bool boxNamed = !choseDestination && destinationLabel != NotSelected && NumberedBox(destinationLabel) != null;
        if (!otherPinned && other == null && !boxNamed)
        {
            yield return CaptureAndAsk(command);
            yield break;
        }
        var result = new VisionCommandResult
        {
            canExecute = true,
            reason = "Chosen by the user from the candidates the drone showed.",
            objectLabel = objectLabel == NotSelected ? string.Empty : objectLabel,
            destinationLabel = destinationLabel == NotSelected ? string.Empty : destinationLabel,
            objectX = pinnedSource != null ? float.NaN : 0f,
            objectY = pinnedSource != null ? float.NaN : 0f,
            destinationX = pinnedDestination != null ? float.NaN : 0f,
            destinationY = pinnedDestination != null ? float.NaN : 0f
        };
        CapturedView view = default;
        if (other != null)
        {
            view = other.view;
            if (choseDestination)
            {
                result.objectLabel = other.label; result.objectX = other.x; result.objectY = other.y;
            }
            else
            {
                result.destinationLabel = other.label; result.destinationX = other.x; result.destinationY = other.y;
            }
            // A box named by its number is that box (HandleDecision): the user's yes starts the task at once.
            if (refinePointsWithShortQuestions && (choseDestination || NumberedBox(other.label) == null))
            {
                PublishTaskStatus("Locating the " + (choseDestination ? "object" : "destination") + " precisely...");
                yield return RefinePoint(other.image, result, !choseDestination);
            }
        }
        HandleDecision(result, command, view);
    }

    void EndTour()
    {
        if (!Touring && tour.Count == 0)
            return;
        tour.Clear();
        tourIndex = -1;
        waitingForShowArrival = false;
        if (dialog != null)
            dialog.ClearTags();
        if (robotMove != null)
            robotMove.StopShowing();
    }

    void RememberEvidence(VisionCommandResult result, string image, CapturedView view)
    {
        if (!string.IsNullOrWhiteSpace(result.objectLabel) && (result.objectX > 0f || result.objectY > 0f))
            knownObject = new Evidence { label = result.objectLabel, x = result.objectX, y = result.objectY, image = image, view = view };
        if (!string.IsNullOrWhiteSpace(result.destinationLabel) && (result.destinationX > 0f || result.destinationY > 0f))
            knownDestination = new Evidence { label = result.destinationLabel, x = result.destinationX, y = result.destinationY, image = image, view = view };
    }


    // ---------- Correction after a stare ----------

    // Also where the toy lay, so it can be put back if it turns out to be the wrong one. A task that follows a correction
    // (no conversation of its own) keeps the conversation the correction joined.
    void RememberTask(Transform source, Transform destination, Vector3 placePoint)
    {
        if (conversation.Count > 0 || PendingOriginalCommand.Length > 0)
        {
            taskCommand = PendingOriginalCommand;
            taskHistory = clarificationHistory;
            taskConversation.Clear();
            taskConversation.AddRange(conversation);
        }
        taskSource = source;
        taskDestination = destination;
        taskPlacePoint = placePoint;
        RecordRest(source);
    }

    // The task the drone carries out or last finished: what it moves and where, for the study's log.
    public Transform TaskSource => taskSource;
    public Transform TaskDestination => taskDestination;

    // The drone stopped because the user stared at it (or raised a palm, or said stop): continue the task's
    // conversation with a question.
    void OnCorrectionRequested()
    {
        string why = stopCause ?? "You looked at me";
        stopCause = null;
        if (!trackingAvatarTask || robotMove == null || !robotMove.IsAwaitingCorrection)
            return;
        string doing = "taking the " + (objectLabel != NotSelected ? objectLabel : "object") +
            (destinationLabel != NotSelected && destinationLabel.Length > 0 ? " to " + destinationLabel : string.Empty);
        if (why == ListeningCause)
        {
            // Stop To Listen: stopped by the trigger, it turns to the user and listens; the words that follow (trigger
            // let go) are the correction.
            listeningStop = true;
            resumeAt = -1f;
            LogInteraction("stopped", why);
            AttendToUser();
            Say("Yes? I'm listening.", "I was " + doing + ".", ListenHint);
            ForgetGestureMarks();
            return;
        }
        conversation.Clear();
        conversation.AddRange(taskConversation);
        PendingOriginalCommand = taskCommand;
        clarificationHistory = taskHistory;
        LogInteraction("stopped", why);
        BeginClarification(new VisionCommandResult
        {
            needsClarification = true,
            question = why + ", so I stopped. I was " + doing + ". What's wrong?"
        });
        Say("What's wrong?", "I was " + doing + ".", !UsesGestures ? "Say continue, or tell me what to change"
            : PointsWithRayOnly ? "Say continue, or tell me what to change; you can point"
            : speechWithGestures ? "Say continue, or point at another toy or box to change it"
            : "Thumbs up: continue. Point at another toy or box to change it. Thumbs down: cancel");
        ForgetGestureMarks();
        DroneDialogUI display = Dialog();
        if (display != null && taskSource != null)
        {
            display.ShowTags(new[] { taskSource }, "?");
            display.HighlightTag(0);
        }
    }

    // Returns false when the reply belongs to the normal path, after the paused task has been dropped.
    bool HandleCorrectionReply(string reply)
    {
        string text = reply.Trim().TrimEnd(TerminalPunctuation).Trim();
        if (YesReply.IsMatch(text) || ContinueReply.IsMatch(text))
        {
            EndClarification();
            Flash("OK, continuing.");
            if (robotMove.TryResumeTask())
                PublishTaskStatus("Continuing the task.");
            return true;
        }
        // Cancel, a new command, "no" or a description of the right one: the paused task is not a failure.
        trackingAvatarTask = false;
        robotMove.CancelTask("Stopped for a correction.");
        if (dialog != null)
            dialog.ClearTags();
        // "No, the other bear" turns down the object; "wrong box" is about where it goes, not what it carries.
        if (StartsWithNo.IsMatch(text) && !MentionsBox.IsMatch(text) && taskSource != null)
            Reject(taskSource, objectLabel);
        if (!IsCancellation(reply) && !IsNewTransferCommand(text))
            Say("Let me look again...");
        return false;
    }


    // ---------- Shared ----------

    // VoiceManager heard the name on its own: the drone turns to the user and shows that it listens for the command.
    // Not while it works (a bubble then would draw a stare that stops it), asks something, or prompts for pointing.
    public void AnswerName(float seconds)
    {
        if (robotMove == null || isProcessing || robotMove.IsBusy || IsAwaitingClarification ||
            (UsesGestures && gestureStep != GestureStep.Idle))
            return;
        AttendToUser();
        Flash("Yes? I'm listening.", seconds);
    }

    // Keep the drone's face on the user while it asks.
    void AttendToUser()
    {
        if (attentionRobot != null)
            attentionRobot.ClearHeadAttentionTarget(attentionTarget);
        attentionRobot = robotMove;
        attentionTarget = captureCamera != null ? captureCamera.transform : robotMove != null ? robotMove.player : null;
        if (attentionRobot != null && attentionTarget != null)
            attentionRobot.SetHeadAttentionTarget(attentionTarget);
    }

    void RecordReply(string reply)
    {
        clarificationHistory += "\nRobot question: " + ClarificationQuestion + "\nUser clarification: " + reply;
        conversation.Add(new VisionMessage { role = "user", content = reply });
    }

    DroneDialogUI Dialog()
    {
        if (robotMove == null)
            return null;
        if (dialog == null || dialog.gameObject != robotMove.gameObject)
        {
            dialog = robotMove.GetComponent<DroneDialogUI>();
            if (dialog == null)
                dialog = robotMove.gameObject.AddComponent<DroneDialogUI>();
        }
        if (dialog.viewer == null && captureCamera != null)
            dialog.viewer = captureCamera.transform;
        return dialog;
    }

    void Say(string title, string detail = null, string hint = null)
    {
        DroneDialogUI display = Dialog();
        if (display != null)
            display.Say(title, detail, hint);
    }

    void Flash(string title, float seconds = 2.5f)
    {
        DroneDialogUI display = Dialog();
        if (display != null)
            display.Flash(title, seconds);
    }
}
