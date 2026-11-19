using System;

// Keep the interaction evidence while avoiding full-room snapshots at tracking frequency.
// The byte thresholds shed optional diagnostics, never task/command/correction/questionnaire records.
public static class StudyEventLogPolicy
{
    public const float StateSampleSeconds = 2f;
    public const long StateSampleBudgetBytes = 80000000;
    public const long DiagnosticBudgetBytes = 90000000;
    public const long TargetMaximumBytes = 100000000;

    public static bool ShouldKeepEvent(string kind, long writtenBytes)
    {
        if (string.Equals(kind, "state_sample", StringComparison.Ordinal))
            return writtenBytes < StateSampleBudgetBytes;
        return writtenBytes < DiagnosticBudgetBytes || !IsOptionalDiagnostic(kind);
    }

    public static bool ShouldIncludeToyState(string kind, long writtenBytes = 0)
    {
        if (writtenBytes >= StateSampleBudgetBytes)
            return false;
        return kind == "command_start" || kind == "command_done" || kind == "task_failed" ||
            kind == "layout_snapshot";
    }

    public static bool IsOptionalDiagnostic(string kind)
    {
        // Do not broaden this to prefixes such as correction_*: those are experiment evidence.
        return kind == "mixed_input_status" || kind == "mixed_input_state" ||
            kind == "pointing_in_view" || kind == "capture_view" || kind == "capture_frozen_view";
    }
}
