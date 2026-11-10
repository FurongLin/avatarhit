using System.Text.RegularExpressions;

partial class Harness
{
    private static readonly char[] TerminalPunctuation = { '.', '!', '?', ',', '。', '！', '？' };

    private static readonly Regex ContinueReply = new Regex(
        @"^(?:continue|go on|go ahead|keep going|carry on|proceed|fine|it'?s fine|that'?s fine|nothing|nothing'?s wrong|no problem|all good|" +
        @"it'?s (?:ok|okay|all right|alright)|继续|没事|没问题|没什么)(?:[\s,.!]+(?:please|thanks))*$",
        RegexOptions.IgnoreCase);

    private static readonly Regex NoReply = new Regex(
        @"^(?:no|nope|nah|not (?:this|that|it)(?: one)?|wrong(?: one)?|next(?: one)?|the next one|another one|不是|不对|错了|下一个|换一个)" +
        @"(?:[\s,.!]+(?:please|thanks|no|nope|next(?: one)?|not (?:this|that|it)(?: one)?|wrong(?: one)?|another one))*$",
        RegexOptions.IgnoreCase);

    private static readonly Regex YesReply = new Regex(
        @"^(?:yes|yeah|yep|yup|sure|ok|okay|correct|right|exactly|this one|that one|it is|that'?s (?:it|right|correct|the one)|是|是的|对|对的|没错|就是它|就是这个|好的?)" +
        @"(?:[\s,.!]+(?:please|thanks|thank you|this one|that one|it is|that'?s (?:it|right|the one)|go ahead|continue))*$",
        RegexOptions.IgnoreCase);

    bool SourcePointInsideRegion(CapturedView view, float x, float y)
    {
        if (!view.HasSelectionRegion)
            return true;
        if (x < 0f || x > CoordinateScale || y < 0f || y > CoordinateScale || float.IsNaN(x) || float.IsNaN(y))
            return false;
        Ray ray = view.ViewportPointToRay(x / CoordinateScale, 1f - y / CoordinateScale);
        return TryToyAlong(ray, out Transform toy) ? view.IsTargetInsideSelectionRegion(toy) : view.IsInsideSelectionRegion(x, y);
    }

    bool SourceSelectionInsideRegion(CapturedView view, Transform source, float x, float y)
    {
        return !view.HasSelectionRegion || (source != null
            ? view.IsTargetInsideSelectionRegion(source) : SourcePointInsideRegion(view, x, y));
    }

    static bool IsUnscopedConfirmation(string words, bool awaitingClarification)
    {
        string text = (words ?? string.Empty).Trim().TrimEnd(TerminalPunctuation).Trim();
        return !awaitingClarification && (YesReply.IsMatch(text) || NoReply.IsMatch(text) || ContinueReply.IsMatch(text));
    }

    bool TryPrepareRegionExecution(VisionCommandResult result, string command, CapturedView view)
    {
        if (!ExecuteBestRegionCandidateOnMiss || !view.HasSelectionRegion)
            return false;
        string transfer = string.IsNullOrWhiteSpace(PendingOriginalCommand) ? command : PendingOriginalCommand;
        if (!HasTransferAction(transfer))
            return false;
        Transform destination = pinnedDestination != null ? pinnedDestination : NumberedBox(result.destinationLabel);
        if (destination == null || !TryBoxFloor(destination, null, out RaycastHit floor))
            return false;
        string description = string.IsNullOrWhiteSpace(result.objectLabel) ? transfer : result.objectLabel;
        if (!TryRegionExecutionFallback(view, description, null, out Transform source, out string reason))
            return false;
        pinnedSource = source;
        pinnedSourceRegionView = view;
        hasPinnedSourceRegionView = true;
        pinnedDestination = destination;
        pinnedDestinationPoint = floor.point;
        objectLabel = result.objectLabel = FriendlyName(source);
        destinationLabel = result.destinationLabel = FriendlyName(destination);
        result.canExecute = true;
        result.needsClarification = false;
        result.question = string.Empty;
        result.reason = "Executing an uncertain source estimate inside the pointing region.";
        result.objectX = result.objectY = float.NaN;
        LogInteraction("source_estimate_execution", reason + "; destination=" + destination.name);
        return true;
    }

    static bool HasTransferAction(string command)
    {
        string text = (command ?? string.Empty).Trim();
        if (Regex.IsMatch(text, @"\b(?:don't|do not|never)\s+(?:put|place|move|take|bring|pick|set)\b|不要(?:移动|放|拿)|别(?:移动|放|拿)", RegexOptions.IgnoreCase) ||
            Regex.IsMatch(text, @"^(?:what|why|where|who|when|how|suppose|imagine)\b", RegexOptions.IgnoreCase))
            return false;
        return Regex.IsMatch(text, @"\b(?:put|place|move|take|bring|pick up|set)\b|把|将|移动|放进", RegexOptions.IgnoreCase);
    }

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
}
