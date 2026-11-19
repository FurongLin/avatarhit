using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

// Observational provenance only. Receiving a later ignored input never re-labels an already running model step.
public partial class SceneVision
{
    string receivingInputId = string.Empty, visionStepInputId = string.Empty, taskInputId = string.Empty;
    SpokenView receivingSpokenView;

    public string CurrentInputId => !string.IsNullOrEmpty(receivingInputId) ? receivingInputId
        : !string.IsNullOrEmpty(visionStepInputId) ? visionStepInputId : taskInputId;
    public string TaskInputId => taskInputId;

    public void ReceiveUserInput(string text, bool spoken, string inputId, SpokenView spokenView = null)
    {
        string previous = receivingInputId;
        SpokenView previousView = receivingSpokenView;
        receivingInputId = inputId ?? string.Empty;
        receivingSpokenView = spoken ? spokenView : null;
        try { FindObject(text, spoken); }
        finally
        {
            receivingInputId = previous;
            receivingSpokenView = previousView;
        }
    }

    void RecordInputDisposition(string disposition, string detail)
    {
        if (string.IsNullOrEmpty(receivingInputId)) return;
        LogInteraction("input_disposition", JsonConvert.SerializeObject(new
        {
            input_id = receivingInputId, disposition, detail = detail ?? string.Empty
        }));
    }

    void FreezeVisionStepInput()
    {
        if (!string.IsNullOrEmpty(receivingInputId)) visionStepInputId = receivingInputId;
        else if (string.IsNullOrEmpty(visionStepInputId)) visionStepInputId = taskInputId;
    }

    void FinishVisionStepInput(string completedId)
    {
        if (visionStepInputId == completedId) visionStepInputId = string.Empty;
    }

    void FreezeTaskInput() => taskInputId = CurrentInputId ?? string.Empty;

    void ClearInputTrace()
    {
        receivingInputId = visionStepInputId = taskInputId = string.Empty;
    }

    string BeginGestureInputTrace(string gesture = "pointing")
    {
        string previous = receivingInputId;
        receivingInputId = "gesture-" + System.Guid.NewGuid().ToString("N");
        LogInteraction("input_signal", JsonConvert.SerializeObject(new
        {
            input_id = receivingInputId, text = string.Empty, command = string.Empty,
            source = "gesture", gesture, spoken = false, synthetic = false, disposition = "received"
        }));
        return previous;
    }

    void EndGestureInputTrace(string previous) => receivingInputId = previous;

    void RecordModelRequestContext(ViewCapture capture, bool destinationOnly = false)
    {
        if (capture == null) return;
        CapturedView view = capture.view;
        LogInteraction("model_request_context", JsonConvert.SerializeObject(new
        {
            input_id = CurrentInputId, context_basis = "captured-image",
            capture_basis = capture.takenOnTalkRelease ? "talk-release" : "current-view",
            capture_role = destinationOnly ? "destination-only" : "task-view",
            captured_realtime_s = capture.takenAt,
            capture_age_s = Mathf.Max(0f, Time.realtimeSinceStartup - capture.takenAt),
            user_position = TraceVector(view.CapturedUserPosition),
            user_planar_forward = TraceVector(view.CapturedUserPlanarForward),
            user_planar_right = TraceVector(view.CapturedUserPlanarRight),
            drone_position = view.HasCapturedDrone ? TraceVector(view.CapturedDronePosition) : null,
            drone_planar_forward = view.HasCapturedDrone ? TraceVector(view.CapturedDronePlanarForward) : null,
            drone_planar_right = view.HasCapturedDrone ? TraceVector(view.CapturedDronePlanarRight) : null,
            selection_region_active = capture.selectionRegionActive,
            selection_region_center = capture.selectionRegionActive ? TraceVector(capture.selectionRegionCenter) : null,
            selection_region_half_angle_deg = capture.selectionRegionActive ? (float?)capture.selectionRegionHalfAngle : null,
            selection_region_radius_m = capture.selectionRegionActive ? (float?)view.SelectionRegionRadius : null,
            selection_region_basis = capture.selectionRegionActive ? capture.regionFromSpeechRelease ? "talk-release" : "capture-time" : null,
            pointing = capture.pointing,
            pointed_target = capture.pointedTarget != null ? capture.pointedTarget.name : string.Empty,
            pointed_target_type = capture.pointing ? capture.pointedIsBox ? "box" : "toy" : string.Empty
        }));
    }

    void RecordModelDecision(VisionCommandResult result, string stage, bool destinationOnSupplementaryView = false)
    {
        if (result == null) return;
        bool parsed = stage == "parsed" || stage == "single-target-parsed";
        bool adjusted = !parsed && result.objectPointAdjusted;
        LogInteraction("model_decision", JsonConvert.SerializeObject(new
        {
            input_id = CurrentInputId, model = lastModelName, stage, can_execute = result.canExecute,
            needs_clarification = result.needsClarification, reason = result.reason ?? string.Empty,
            question = result.question ?? string.Empty,
            object_label = result.objectLabel ?? string.Empty,
            destination_label = result.destinationLabel ?? string.Empty,
            object_x = TraceCoordinate(result.objectX), object_y = TraceCoordinate(result.objectY),
            raw_object_x = adjusted ? TraceCoordinate(result.rawObjectX) : null,
            raw_object_y = adjusted ? TraceCoordinate(result.rawObjectY) : null,
            destination_x = TraceCoordinate(result.destinationX), destination_y = TraceCoordinate(result.destinationY),
            destination_on_supplementary_view = destinationOnSupplementaryView,
            coordinate_scale = CoordinateScale,
            source_selection_policy = parsed ? "model-response" : adjusted ? "local-pixel-ray-retry" : "fresh-image-model-point",
            destination_selection_policy = parsed ? "model-response" : "fresh-image-model-point"
        }));
    }

    void RecordCorrectionModelDecision(JObject answer, int attempt, bool findBox, bool usablePoint, float x, float y)
    {
        JToken found = answer?["found"];
        LogInteraction("model_decision", JsonConvert.SerializeObject(new
        {
            input_id = CurrentInputId, model = lastModelName, stage = "correction-parsed", attempt,
            target_type = findBox ? "box" : "toy",
            found = found?.Type == JTokenType.Boolean ? (bool?)found : null, point_usable = usablePoint,
            label = TraceText(answer, "label"), kind = TraceText(answer, "kind"),
            x = usablePoint ? TraceCoordinate(x) : null, y = usablePoint ? TraceCoordinate(y) : null,
            coordinate_scale = CoordinateScale, selection_policy = "model-response"
        }));
    }

    void RecordCorrectionResolution(bool findBox, Transform target, bool found, float x, float y, Vector2? modelPoint = null)
    {
        bool adjusted = !findBox && modelPoint.HasValue && modelPoint.Value != new Vector2(x, y);
        LogInteraction("model_decision", JsonConvert.SerializeObject(new
        {
            input_id = CurrentInputId, model = lastModelName, stage = "correction-resolved",
            target_type = findBox ? "box" : "toy", model_found_usable_point = found,
            selected_target = target != null ? target.name : string.Empty,
            x = !found ? null : TraceCoordinate(x), y = !found ? null : TraceCoordinate(y),
            raw_x = adjusted ? TraceCoordinate(modelPoint.Value.x) : null,
            raw_y = adjusted ? TraceCoordinate(modelPoint.Value.y) : null,
            coordinate_scale = CoordinateScale,
            selection_policy = target == null ? "unresolved" : adjusted ? "local-pixel-ray-retry" : "localized-or-ray"
        }));
    }

    static string TraceText(JObject value, string field) => value?[field]?.Type == JTokenType.String
        ? (string)value[field] : string.Empty;
    static float[] TraceVector(Vector3 value) => new[] { value.x, value.y, value.z };
    static float? TraceCoordinate(float value) => float.IsNaN(value) || float.IsInfinity(value) ? (float?)null : value;
}
