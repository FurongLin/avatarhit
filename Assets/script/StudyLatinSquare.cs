using System;
using System.Globalization;

// Participant numbers assign the study's three conditions to ABC, CAB, BCA, repeating every three people.
// The caller maps indices 0/1/2 to its A/B/C conditions; no Unity state or scene configuration is mutated here.
public static class StudyLatinSquare
{
    public static bool TryParseParticipantNumber(string text, out int participantNumber)
    {
        participantNumber = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        foreach (char character in text)
            if (character < '0' || character > '9') return false;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out participantNumber) && participantNumber > 0;
    }

    // Zero-based row for logging and applying the matching order.
    public static int RowFor(int participantNumber)
    {
        if (participantNumber <= 0) throw new ArgumentOutOfRangeException(nameof(participantNumber));
        return (participantNumber - 1) % 3;
    }

    public static int[] OrderFor(int participantNumber)
    {
        switch (RowFor(participantNumber))
        {
            case 0: return new[] { 0, 1, 2 };
            case 1: return new[] { 2, 0, 1 };
            default: return new[] { 1, 2, 0 };
        }
    }

    // The task-set rotation changes only after all three condition-order rows have been used.
    // Crossing the two rotations gives nine schedules rather than locking one task set to a condition.
    public static int TaskSetRowFor(int participantNumber)
    {
        if (participantNumber <= 0) throw new ArgumentOutOfRangeException(nameof(participantNumber));
        return ((participantNumber - 1) / 3) % 3;
    }

    // Indices of X/Y/Z for the fixed conditions A/B/C, independently of their presentation order.
    public static int[] TaskSetIndicesFor(int participantNumber)
    {
        int row = TaskSetRowFor(participantNumber);
        return new[] { row, (row + 1) % 3, (row + 2) % 3 };
    }
}
