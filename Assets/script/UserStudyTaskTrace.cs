using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

// One trace per actual Trial attempt. This observes input/execution; it never supplies targets to perception.
public partial class UserStudy
{
    StudyTaskTrace taskTrace;
    bool taskTraceOpen;
    int traceSelectionNumber;
    string eventCsvHeader, traceExecutionId = string.Empty, traceObservedRole = string.Empty;
    string traceLastForwardedInputId = string.Empty;
    string traceLastModelInputId = string.Empty;
    Transform traceObservedSource, traceObservedDestination, traceFinalSource, traceFinalDestination;
    Transform traceExpectedSource, traceExpectedDestination;
    JObject traceLastExecutionSnapshot;
    bool traceExpectedToyConfigured, traceExpectedBoxConfigured, traceInitialObserved;
    string traceInitialSourceName = string.Empty, traceInitialDestinationName = string.Empty;
    string traceInitialToyCorrect = string.Empty, traceInitialBoxCorrect = string.Empty, traceInitialError = string.Empty;
    readonly Dictionary<Transform, string> traceOriginalPaths = new Dictionary<Transform, string>();

    public string CurrentTrialTraceId => taskTraceOpen && (stage == Stage.Command || stage == Stage.TrialReady)
        ? taskTrace?.TrialUid ?? string.Empty : string.Empty;

    const string TaskTraceEventHeader = ",trial_uid,input_id";
    const string TaskTraceTrialHeader = ",trial_uid,task_instruction,user_inputs_json,selection_history_json," +
        "final_source_name,final_destination_name,final_source_path,final_destination_path,final_selection_status";

    void BeginTaskTrace(StudyTask task)
    {
        taskTrace = new StudyTaskTrace(Guid.NewGuid().ToString("N"), task?.instruction ?? string.Empty);
        taskTraceOpen = true;
        traceSelectionNumber = 0;
        traceExecutionId = traceObservedRole = traceLastForwardedInputId = traceLastModelInputId = string.Empty;
        traceObservedSource = traceObservedDestination = traceFinalSource = traceFinalDestination = null;
        traceLastExecutionSnapshot = null;
        traceExpectedSource = task?.toy;
        traceExpectedDestination = task?.box;
        traceExpectedToyConfigured = traceExpectedSource != null;
        traceExpectedBoxConfigured = traceExpectedDestination != null;
        traceInitialObserved = false;
        traceInitialSourceName = traceInitialDestinationName = traceInitialToyCorrect = traceInitialBoxCorrect = traceInitialError = string.Empty;
        traceOriginalPaths.Clear();
        // A grasp reparents its toy to the claw. Keep its original room identity in the trace.
        foreach (ToyPose pose in startPoses)
            if (pose.body != null)
                traceOriginalPaths[pose.body.transform] = JoinTracePath(pose.parent, pose.body.transform.name);
    }

    static string JoinTracePath(Transform parent, string name) => parent != null
        ? PredefinedTaskSequence.ScenePath(parent) + "/" + name : name;

    string TracePath(Transform target)
    {
        if (target == null) return string.Empty;
        if (traceOriginalPaths.TryGetValue(target, out string original)) return original;
        string path = PredefinedTaskSequence.ScenePath(target);
        traceOriginalPaths[target] = path;
        return path;
    }

    static JObject ParseTraceJson(string detail)
    {
        try { return JObject.Parse(detail ?? string.Empty); }
        catch (JsonException) { return null; }
    }

    string TraceInputId(string kind, string detail)
    {
        if (kind == "user_input" || kind == "input_disposition" || kind == "input_signal" ||
            kind == "selection_trace" || kind == "model_decision" || kind == "model_request_context")
            return (string)ParseTraceJson(detail)?["input_id"] ?? string.Empty;
        if (kind == "command" && traceLastForwardedInputId.Length > 0) return traceLastForwardedInputId;
        if (vision != null)
        {
            string id = kind == "task_completed" || kind == "task_failed" || kind == "robot_state"
                ? vision.TaskInputId : vision.CurrentInputId;
            if (!string.IsNullOrEmpty(id)) return id;
            if (!string.IsNullOrEmpty(vision.TaskInputId)) return vision.TaskInputId;
        }
        return string.Empty;
    }

    static string TraceUtterance(string kind, string detail)
    {
        if (kind != "user_input") return string.Empty;
        JObject input = ParseTraceJson(detail);
        return input != null && input.Value<bool?>("synthetic") != true ? (string)input["text"] ?? string.Empty : string.Empty;
    }

    void TrackTaskTrace(string kind, string detail)
    {
        if (!taskTraceOpen || taskTrace == null || (stage != Stage.Command && stage != Stage.TrialReady)) return;
        if (kind == "user_input")
        {
            JObject input = ParseTraceJson(detail);
            if (input == null || input.Value<bool?>("synthetic") == true) return;
            input["time_utc"] = TimelineUtc(Time.realtimeSinceStartupAsDouble).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            input["trial_elapsed_s"] = Math.Max(0, Time.realtimeSinceStartupAsDouble - commandStartedSeconds);
            string origin = (string)input["trial_trace_id"] ?? string.Empty;
            input["received_trial_trace_id"] = taskTrace.TrialUid;
            bool late = origin.Length > 0 && origin != taskTrace.TrialUid;
            input["late_from_other_trial"] = late;
            input["origin_association"] = origin.Length == 0 ? "outside_or_unknown" : late ? "other_trial" : "current_trial";
            input["phase"] = origin.Length == 0 ? "origin_unavailable" : late ? "late_arrival"
                : taskStarted ? "after_first_selection" : "before_first_selection";
            taskTrace.RecordInput(input);
            if ((string)input["disposition"] == "submitted" || (string)input["disposition"] == "forwarded")
                traceLastForwardedInputId = (string)input["input_id"] ?? string.Empty;
            return;
        }
        if (kind == "input_disposition")
        {
            JObject update = ParseTraceJson(detail);
            if (update != null) taskTrace.UpdateInputDisposition((string)update["input_id"], (string)update["disposition"], (string)update["detail"]);
            return;
        }
        if (kind == "input_signal")
        {
            JObject signal = ParseTraceJson(detail);
            if ((string)signal?["disposition"] == "submitted")
                traceLastForwardedInputId = (string)signal["input_id"] ?? string.Empty;
        }
        if (kind == "task_started")
        {
            RobotTaskRunner runner = vision != null ? vision.robotMove : null;
            Transform source = runner != null && runner.CurrentSource != null ? runner.CurrentSource : vision?.TaskSource;
            Transform destination = runner != null && runner.CurrentDestination != null ? runner.CurrentDestination : vision?.TaskDestination;
            if (!traceInitialObserved) FreezeInitialTrace(source, destination);
            RecordActualTrace(kind, source, destination,
                vision != null && vision.IsReturningToy ? "return" : "task", "selected", detail, true);
            return;
        }
        if (kind == "corrected")
        {
            // Adopt can name a follow-up before it starts. An accepted request is not proof of execution.
            RecordTraceObservation(kind, detail, "intent", vision?.TaskSource, vision?.TaskDestination);
            ObserveActualChange(kind, detail);
            return;
        }
        if (kind == "returning_toy") { ObserveActualChange(kind, detail); return; }
        if (kind == "correction_failed") ObserveActualChange("execution_target_observed_after_failed_correction", detail);
        if (kind == "model_decision") traceLastModelInputId = TraceInputId(kind, detail);
        if (TraceObservationKinds.Contains(kind)) RecordTraceObservation(kind, detail, "observation", null, null);
    }

    static readonly HashSet<string> TraceObservationKinds = new HashSet<string>(StringComparer.Ordinal)
    {
        "model_decision", "model_request_context", "source_selection_policy", "source_estimate_execution",
        "correction_estimate_execution", "region_execution_fallback", "ray_overruled", "destination_pinned",
        "candidate_confirmed", "candidate", "clarification", "correction_target_resolved", "correction_precision_failed",
        "correction_failed", "correction_unclear", "correction_too_late", "cannot_execute", "task_failed",
        "cancelled", "confirmed", "no_change", "not_listening", "busy", "input_signal"
    };

    void ObserveActualChange(string kind, string detail)
    {
        RobotTaskRunner runner = vision != null ? vision.robotMove : null;
        if (runner == null || !runner.IsBusy || runner.CurrentSource == null) return;
        string role = vision.IsReturningToy ? "return" : "task";
        if (runner.CurrentSource == traceObservedSource && runner.CurrentDestination == traceObservedDestination && role == traceObservedRole) return;
        RecordActualTrace(kind, runner.CurrentSource, runner.CurrentDestination, role, role == "return" ? "returning" : "selected", detail, false);
    }

    void TrackTaskMilestone(RobotTaskRunner.TaskMilestone milestone)
    {
        if (!taskTraceOpen || taskTrace == null || stage != Stage.Command) return;
        string role = vision != null && vision.IsReturningToy ? "return" : "task";
        string status;
        switch (milestone.kind)
        {
            case RobotTaskRunner.MilestoneKind.MovementStarted: status = "moving"; break;
            case RobotTaskRunner.MilestoneKind.SourceApproached: status = "approaching"; break;
            case RobotTaskRunner.MilestoneKind.PlacementStarted: status = "placing"; break;
            case RobotTaskRunner.MilestoneKind.SourceGrasped: status = "grasped"; break;
            case RobotTaskRunner.MilestoneKind.ObjectReleased: status = "released"; break;
            case RobotTaskRunner.MilestoneKind.Completed: status = "completed"; break;
            case RobotTaskRunner.MilestoneKind.Failed:
                string reason = vision != null && vision.robotMove != null ? vision.robotMove.LastTaskError : string.Empty;
                status = reason.StartsWith("Stopped", StringComparison.OrdinalIgnoreCase) || reason.IndexOf("cancel", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "cancelled" : "failed";
                break;
            default: status = milestone.kind.ToString(); break;
        }
        RecordActualTrace("execution_" + milestone.kind.ToString(), milestone.source, milestone.destination, role, status, string.Empty, false);
    }

    void RecordActualTrace(string kind, Transform source, Transform destination, string role, string status, string detail, bool forceNew)
    {
        if (taskTrace == null) return;
        // Unity's destroyed-object references compare equal to null. Terminal evidence still belongs to
        // the existing execution, including its original return/task role and already observed identities.
        bool terminal = status == "failed" || status == "cancelled" || status == "completed";
        bool preserveIdentity = terminal && (source == null || destination == null) && traceLastExecutionSnapshot != null &&
            !string.IsNullOrEmpty(traceExecutionId) && (source == null || source == traceObservedSource);
        if (source == null && !preserveIdentity) return;
        if (preserveIdentity) role = traceObservedRole;
        if (!preserveIdentity && (forceNew || source != traceObservedSource || destination != traceObservedDestination || role != traceObservedRole))
            traceExecutionId = Guid.NewGuid().ToString("N");
        if (!preserveIdentity) { traceObservedSource = source; traceObservedDestination = destination; }
        traceObservedRole = role;
        JObject item = TraceSelectionItem(kind, detail, role, source, destination);
        if (preserveIdentity)
        {
            if (source == null) CopyTraceIdentity(item, "source");
            if (destination == null) CopyTraceIdentity(item, "destination");
        }
        item["executed"] = true;
        item["status"] = status;
        item["task_execution_id"] = traceExecutionId;
        if (vision != null && !string.IsNullOrEmpty(vision.TaskInputId)) item["input_id"] = vision.TaskInputId;
        traceLastExecutionSnapshot = (JObject)item.DeepClone();
        taskTrace.RecordSelection(item);
        if (role == "task") { traceFinalSource = source; traceFinalDestination = destination; }
        Log("selection_trace", item.ToString(Formatting.None));
    }

    void CopyTraceIdentity(JObject item, string prefix)
    {
        foreach (string suffix in new[] { "_name", "_path" })
            if (traceLastExecutionSnapshot[prefix + suffix] != null)
                item[prefix + suffix] = traceLastExecutionSnapshot[prefix + suffix].DeepClone();
    }

    void FreezeInitialTrace(Transform source, Transform destination)
    {
        traceInitialObserved = true;
        traceInitialSourceName = source != null ? source.name : string.Empty;
        traceInitialDestinationName = destination != null ? destination.name : string.Empty;
        traceInitialToyCorrect = Correct(traceExpectedSource, source, true);
        traceInitialBoxCorrect = Correct(traceExpectedDestination, destination, true);
        traceInitialError = traceInitialToyCorrect == "no" || traceInitialBoxCorrect == "no" ? "yes"
            : (traceExpectedToyConfigured || traceExpectedBoxConfigured) &&
              (!traceExpectedToyConfigured || traceInitialToyCorrect == "yes") &&
              (!traceExpectedBoxConfigured || traceInitialBoxCorrect == "yes") ? "no" : string.Empty;
    }

    void RecordTraceObservation(string kind, string detail, string role, Transform source, Transform destination)
    {
        JObject item = TraceSelectionItem(kind, detail, role, source, destination);
        item["executed"] = false;
        JObject structured = ParseTraceJson(detail);
        if (structured != null) item["context"] = structured;
        taskTrace.RecordSelection(item);
    }

    JObject TraceSelectionItem(string kind, string detail, string role, Transform source, Transform destination)
    {
        var item = new JObject
        {
            ["id"] = taskTrace.TrialUid + ":" + (++traceSelectionNumber).ToString(CultureInfo.InvariantCulture),
            ["input_id"] = TraceInputId(kind, detail),
            ["time_utc"] = TimelineUtc(Time.realtimeSinceStartupAsDouble).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            ["trial_elapsed_s"] = Math.Max(0, Time.realtimeSinceStartupAsDouble - commandStartedSeconds),
            ["event"] = kind, ["role"] = role, ["how"] = detail ?? string.Empty,
            ["source_name"] = source != null ? source.name : string.Empty,
            ["destination_name"] = destination != null ? destination.name : string.Empty,
            ["source_path"] = TracePath(source), ["destination_path"] = TracePath(destination)
        };
        if (vision != null)
        {
            item["model_snapshot_scope"] = kind == "model_decision" ? "decision_for_input" : "last_observed_model_result";
            item["model_snapshot_input_id"] = traceLastModelInputId;
            item["model_name"] = vision.LastModelName;
            item["model_latency_ms"] = vision.LastModelLatencyMs >= 0 ? (JToken)new JValue(vision.LastModelLatencyMs) : JValue.CreateNull();
            item["model_object_label"] = vision.LastModelObjectLabel;
            item["model_destination_label"] = vision.LastModelDestinationLabel;
            item["model_object_x"] = TraceNumber(vision.LastModelObjectX); item["model_object_y"] = TraceNumber(vision.LastModelObjectY);
            item["model_destination_x"] = TraceNumber(vision.LastModelDestinationX); item["model_destination_y"] = TraceNumber(vision.LastModelDestinationY);
            item["selection_region_active"] = vision.SelectionRegionActive;
            if (vision.SelectionRegionActive)
            {
                item["selection_region_center"] = new JArray(vision.SelectionRegionCenter.x, vision.SelectionRegionCenter.y, vision.SelectionRegionCenter.z);
                item["selection_region_radius_m"] = vision.SelectionRegionRadiusMeters;
                item["selection_region_half_angle_deg"] = vision.SelectionRegionHalfAngleDegrees;
            }
        }
        // These are event-time pointing observations, not a substitute for the frozen model image context.
        if (hands != null && hands.TryGetPointingRay(out Ray ray) && Physics.Raycast(ray, out RaycastHit hit, 20f))
            item["ray_hit_name"] = hit.collider != null ? hit.collider.name : string.Empty;
        return item;
    }

    static JToken TraceNumber(float number) => float.IsNaN(number) || float.IsInfinity(number) ? JValue.CreateNull() : new JValue(number);

    void AppendTaskTraceEventColumns(List<string> columns, string kind, string detail, bool inCommand)
    {
        columns.Add(Csv(inCommand && taskTrace != null ? taskTrace.TrialUid : string.Empty));
        columns.Add(Csv(inCommand ? TraceInputId(kind, detail) : string.Empty));
    }

    string TaskTraceTrialColumns()
    {
        JObject selected = taskTrace?.LastSelection;
        return "," + string.Join(",", new[]
        {
            Csv(taskTrace?.TrialUid), Csv(taskTrace?.TaskInstruction), Csv(taskTrace?.UserInputsJson), Csv(taskTrace?.SelectionHistoryJson),
            Csv((string)selected?["source_name"]), Csv((string)selected?["destination_name"]),
            Csv((string)selected?["source_path"]), Csv((string)selected?["destination_path"]), Csv((string)selected?["status"])
        });
    }

    string TraceFinalMoveSummary()
    {
        JObject selected = taskTrace?.LastSelection;
        return selected == null ? string.Empty : ((string)selected["source_name"] ?? "?") + " -> " + ((string)selected["destination_name"] ?? "?");
    }
}
