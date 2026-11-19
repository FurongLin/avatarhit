using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

// Shared image-grounded hit resolution, current-task context and drone dialogue.
public partial class SceneVision
{
    private DroneDialogUI dialog;

    // The running task's conversation, restored when the user stops the drone to correct it.
    private readonly List<VisionMessage> taskConversation = new List<VisionMessage>();
    private string taskCommand = string.Empty, taskHistory = string.Empty;
    private Transform taskSource, taskDestination;
    private Vector3 taskPlacePoint;

    // Whole replies only, after trailing punctuation is removed: "yes, the pink one" is a description, not a bare yes.
    private static readonly Regex YesReply = new Regex(
        @"^(?:yes|yeah|yep|yup|sure|ok|okay|correct|right|exactly|this one|that one|it is|that'?s (?:it|right|correct|the one)|是|是的|对|对的|没错|就是它|就是这个|好的?)" +
        @"(?:[\s,.!]+(?:please|thanks|thank you|this one|that one|it is|that'?s (?:it|right|the one)|go ahead|continue))*$",
        RegexOptions.IgnoreCase);
    private static readonly Regex NoReply = new Regex(
        @"^(?:no|nope|nah|not (?:this|that|it)(?: one)?|wrong(?: one)?|next(?: one)?|the next one|another one|不是|不对|错了|下一个|换一个)" +
        @"(?:[\s,.!]+(?:please|thanks|no|nope|next(?: one)?|not (?:this|that|it)(?: one)?|wrong(?: one)?|another one))*$",
        RegexOptions.IgnoreCase);
    private static readonly Regex ContinueReply = new Regex(
        @"^(?:continue|go on|go ahead|keep going|carry on|proceed|fine|it'?s fine|that'?s fine|nothing|nothing'?s wrong|no problem|all good|" +
        @"it'?s (?:ok|okay|all right|alright)|继续|没事|没问题|没什么)(?:[\s,.!]+(?:please|thanks))*$",
        RegexOptions.IgnoreCase);
    // "No" or "no, the brown one": either way the one shown is not it.
    private static readonly Regex StartsWithNo = new Regex(@"^(?:(?:no|nope|nah|not (?:this|that|it)|wrong)\b|不是|不对|错了)", RegexOptions.IgnoreCase);
    private static readonly Regex MentionsPlace = new Regex(@"\b(?:in|into|on|onto|to|inside)\b|里|上", RegexOptions.IgnoreCase);
    private static readonly Regex MentionsBox = new Regex(@"\b(?:box|boxes|destination)\b|盒|箱", RegexOptions.IgnoreCase);


    void Update()
    {
        UpdateCorrections();
        UpdateGestures();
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

    // One model point with a small image-space tolerance, never an object-list estimate or a vote.
    // Probe only after a room-floor hit or MISS; labels and predefined task targets are not consulted.
    bool TrySourcePixelRetry(CapturedView view, Vector2 modelPoint, bool notThisToy, int captureId,
        out Vector2 rayPoint, out RaycastHit selectedHit)
    {
        rayPoint = modelPoint;
        selectedHit = default;
        var directions = new[] { new Vector2(0, -1), new Vector2(-1, 0), new Vector2(1, 0), new Vector2(0, 1),
            new Vector2(-1, -1).normalized, new Vector2(1, -1).normalized,
            new Vector2(-1, 1).normalized, new Vector2(1, 1).normalized };
        int probes = 0;
        foreach (float radius in new[] { 4f, 8f })
            foreach (Vector2 direction in directions)
            {
                Vector2 offset = direction * radius;
                Vector2 candidate = modelPoint + new Vector2(offset.x * CoordinateScale / view.ImageWidth,
                    offset.y * CoordinateScale / view.ImageHeight);
                if (candidate.x < 0 || candidate.x > CoordinateScale || candidate.y < 0 || candidate.y > CoordinateScale)
                    continue;
                probes++;
                Ray ray = view.ViewportPointToRay(candidate.x / CoordinateScale, 1f - candidate.y / CoordinateScale);
                if (!NearestVisionHit(ray, out RaycastHit hit)) continue;
                Rigidbody body = WholeBody(hit.collider);
                if (body == null || body.isKinematic || (notThisToy && body.transform == taskSource)) continue;
                rayPoint = candidate;
                if (debugOverlay != null && (captureId == 0 || debugOverlay.IsShowingCapture(captureId)))
                    debugOverlay.ShowRetriedSourcePoint(modelPoint, candidate);
                if (!RaycastFromVLM(candidate.x, candidate.y, "OBJECT", view, null, out selectedHit, captureId)) continue;
                LogInteraction("source_pixel_ray_retry", Newtonsoft.Json.JsonConvert.SerializeObject(new {
                    input_id = CurrentInputId, raw_x = modelPoint.x, raw_y = modelPoint.y,
                    used_x = candidate.x, used_y = candidate.y, offset_pixels_x = offset.x, offset_pixels_y = offset.y,
                    image_width = view.ImageWidth, image_height = view.ImageHeight, max_radius_pixels = 8,
                    probes, hit = body.transform.name, selection_policy = "local-pixel-ray-retry"
                }));
                return true;
            }
        LogInteraction("source_pixel_ray_retry", Newtonsoft.Json.JsonConvert.SerializeObject(new {
            input_id = CurrentInputId, raw_x = modelPoint.x, raw_y = modelPoint.y,
            image_width = view.ImageWidth, image_height = view.ImageHeight, max_radius_pixels = 8,
            probes, hit = string.Empty, selection_policy = "local-pixel-ray-retry", result = "no-pickable-hit"
        }));
        return false;
    }

    void AdjustNearSourcePoint(VisionCommandResult result, CapturedView view, int captureId)
    {
        if (result.objectPointAdjusted || (string.IsNullOrWhiteSpace(result.objectLabel) && result.objectX == 0 && result.objectY == 0) ||
            !(result.objectX >= 0 && result.objectX <= CoordinateScale && result.objectY >= 0 && result.objectY <= CoordinateScale)) return;
        Ray ray = view.ViewportPointToRay(result.objectX / CoordinateScale, 1f - result.objectY / CoordinateScale);
        bool hit = NearestVisionHit(ray, out RaycastHit primary);
        if (hit && !IsSceneFloor(primary.collider)) return;
        Vector2 modelPoint = new Vector2(result.objectX, result.objectY);
        if (!TrySourcePixelRetry(view, modelPoint, false, captureId, out Vector2 retried, out _)) return;
        result.rawObjectX = result.objectX; result.rawObjectY = result.objectY;
        result.objectX = retried.x; result.objectY = retried.y;
        result.objectPointAdjusted = true;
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

    bool NearestVisionHit(Ray ray, out RaycastHit nearest, Transform ignore = null)
    {
        nearest = default;
        bool found = false;
        foreach (RaycastHit hit in Physics.RaycastAll(ray, RaycastDistance, VisionLayers, QueryTriggerInteraction.Ignore))
        {
            if (IsRobotPart(hit.collider) || (ignore != null && hit.collider.transform.IsChildOf(ignore)) ||
                (found && hit.distance >= nearest.distance))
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
        if (SilentExecution)
        {
            StopAttending();
            robotMove.TryResumeTask();
            return;
        }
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
            SayCorrectionFeedback("Yes? I'm listening.", "I was " + doing + ".", ListenHint);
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
            : "Point at another toy or box to change it, or say continue; say cancel to stop");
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
        if (!IsCancellation(reply) && !IsNewTransferCommand(text))
            Say("Let me look again...");
        return false;
    }


    // ---------- Shared ----------

    // VoiceManager heard the name on its own: the drone turns to the user and shows that it listens for the command.
    // Not while it works (a bubble then would draw a stare that stops it), asks something, or prompts for pointing.
    public void AnswerName(float seconds)
    {
        if (SilentExecution || robotMove == null || isProcessing || robotMove.IsBusy || IsAwaitingClarification ||
            (UsesGestures && gestureStep != GestureStep.Idle))
            return;
        AttendToUser();
        Flash("Yes? I'm listening.", seconds);
    }

    // Keep the drone's face on the user while it asks.
    void AttendToUser()
    {
        if (SilentExecution)
        {
            StopAttending();
            return;
        }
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
        if (SilentExecution)
            return;
        DroneDialogUI display = Dialog();
        if (display != null)
            display.Say(title, detail, hint);
    }

    void Flash(string title, float seconds = 2.5f)
    {
        if (SilentExecution)
            return;
        DroneDialogUI display = Dialog();
        if (display != null)
            display.Flash(title, seconds);
    }
}
