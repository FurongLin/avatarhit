using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// A data-only record of one trial attempt. Expected targets, requests and actual execution stay distinct.
// All inputs/observations are copied on entry and all snapshots are copied on exit.
public sealed class StudyTaskTrace
{
    readonly JArray userInputs = new JArray();
    readonly JArray selectionHistory = new JArray();
    readonly Dictionary<string, JObject> inputsById = new Dictionary<string, JObject>(StringComparer.Ordinal);
    readonly HashSet<string> selectionIds = new HashSet<string>(StringComparer.Ordinal);
    JObject lastSelection;

    public string TrialUid { get; }
    public string TaskInstruction { get; }
    public int UserInputCount => userInputs.Count;
    public int SelectionCount => selectionHistory.Count;
    public JObject LastSelection => lastSelection == null ? null : (JObject)lastSelection.DeepClone();
    public string UserInputsJson => userInputs.ToString(Formatting.None);
    public string SelectionHistoryJson => selectionHistory.ToString(Formatting.None);

    public StudyTaskTrace(string trialUid, string taskInstruction)
    {
        TrialUid = trialUid ?? string.Empty;
        TaskInstruction = taskInstruction ?? string.Empty;
    }

    // A final user input is recorded once per explicit input_id. Two distinct inputs may have identical words.
    // Missing IDs do not justify guessing whether repeated words were the same utterance.
    public void RecordInput(JObject item)
    {
        if (item == null) return;
        string inputId = Text(item, "input_id");
        if (!string.IsNullOrWhiteSpace(inputId) && inputsById.ContainsKey(inputId)) return;
        var copy = (JObject)item.DeepClone();
        userInputs.Add(copy);
        if (!string.IsNullOrWhiteSpace(inputId)) inputsById.Add(inputId, copy);
    }

    // Processing an already-recorded input can refine its disposition without duplicating its text or identity.
    // A disposition with no observed input is not a new utterance.
    public void UpdateInputDisposition(string inputId, string disposition, string detail)
    {
        if (string.IsNullOrWhiteSpace(inputId) || !inputsById.TryGetValue(inputId, out JObject item)) return;
        item["disposition"] = disposition ?? string.Empty;
        item["disposition_detail"] = detail ?? string.Empty;
    }

    // Every observation can be shown in the history. Only a real task execution observation can become the final
    // selection; an intended follow-up or a wrong toy's return must never replace the last actual task selection.
    public void RecordSelection(JObject item)
    {
        if (item == null) return;
        string id = Text(item, "id");
        if (string.IsNullOrWhiteSpace(id)) id = Text(item, "event_id");
        if (!string.IsNullOrWhiteSpace(id) && !selectionIds.Add(id)) return;
        var copy = (JObject)item.DeepClone();
        selectionHistory.Add(copy);
        if (Text(copy, "role") != "task" || copy["executed"]?.Type != JTokenType.Boolean || !(bool)copy["executed"])
            return;
        bool hasSource = !string.IsNullOrWhiteSpace(Text(copy, "source_name")) ||
            !string.IsNullOrWhiteSpace(Text(copy, "source_path"));
        if (hasSource)
        {
            // The caller supplies a complete actual-source snapshot. Unknown destinations remain unknown.
            lastSelection = (JObject)copy.DeepClone();
            return;
        }
        // A status-only observation may update the same execution only when its explicit identity agrees.
        // Names, timestamps and expected targets are not enough to guess that identity.
        if (lastSelection == null || !SameExecution(lastSelection, copy)) return;
        foreach (var property in copy.Properties())
        {
            if ((property.Name == "source_name" || property.Name == "source_path" ||
                 property.Name == "destination_name" || property.Name == "destination_path") &&
                (property.Value.Type == JTokenType.Null || property.Value.Type == JTokenType.String &&
                    string.IsNullOrWhiteSpace((string)property.Value))) continue;
            lastSelection[property.Name] = property.Value.DeepClone();
        }
    }

    static bool SameExecution(JObject left, JObject right)
    {
        foreach (string key in new[] { "task_execution_id", "selection_id" })
        {
            string first = Text(left, key), next = Text(right, key);
            if (!string.IsNullOrWhiteSpace(first) && !string.IsNullOrWhiteSpace(next))
                return string.Equals(first, next, StringComparison.Ordinal);
        }
        return false;
    }

    static string Text(JObject item, string key) => item[key]?.Type == JTokenType.String ? (string)item[key] : null;
}
