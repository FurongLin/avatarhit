using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

static class Program
{
    static readonly List<string> checks = new List<string>();

    static void Check(bool passed, string name)
    {
        if (!passed) throw new InvalidOperationException(name);
        checks.Add(name);
    }

    static StudyQuestionnaireMetadata Metadata(string condition = "Post-hoc") => new StudyQuestionnaireMetadata
    {
        participantId = "TEST_ONLY", sessionId = "TEST_ONLY_20261110_0001", interfaceMode = "Experiment",
        condition = condition, conditionOrder = "During (feedback) > Post-hoc > During (no feedback)",
        conditionRun = 2, conditionPosition = 2
    };

    static List<string[]> ReadCsv(string contents)
    {
        var rows = new List<string[]>();
        var cells = new List<string>();
        var cell = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < contents.Length; i++)
        {
            char character = contents[i];
            if (character == '"')
            {
                if (quoted && i + 1 < contents.Length && contents[i + 1] == '"') { cell.Append('"'); i++; }
                else quoted = !quoted;
            }
            else if (!quoted && character == ',') { cells.Add(cell.ToString()); cell.Clear(); }
            else if (!quoted && (character == '\r' || character == '\n'))
            {
                if (character == '\r' && i + 1 < contents.Length && contents[i + 1] == '\n') i++;
                cells.Add(cell.ToString()); cell.Clear(); rows.Add(cells.ToArray()); cells.Clear();
            }
            else cell.Append(character);
        }
        if (cell.Length > 0 || cells.Count > 0) { cells.Add(cell.ToString()); rows.Add(cells.ToArray()); }
        Check(!quoted, "CSV quoting is balanced");
        return rows;
    }

    static void Main()
    {
        string output = Path.GetFullPath("tmp/questionnaire-20261110/data-regression-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        Check(StudyQuestionnaireData.ConditionQuestions.Count == 12 &&
            StudyQuestionnaireData.ConditionQuestions.Select(question => question.Id).Distinct().Count() == 12,
            "Twelve unique condition questions");
        Check(StudyQuestionnaireData.ConditionQuestions.GroupBy(question => question.Category).All(group => group.Count() == 3),
            "Four categories contain three items each");
        Check(StudyQuestionnaireData.RatingLabels.Count == 7 && StudyQuestionnaireData.RatingLabels[0] == "Strongly disagree" &&
            StudyQuestionnaireData.RatingLabels[6] == "Strongly agree", "Seven Likert labels preserve specified endpoints");

        var about = Metadata();
        var response = new StudyQuestionnaireResponse(about, false);
        about.condition = "Unexpected later condition";
        Check(response.AnsweredCount == 0 && !response.IsComplete && !response.IsSaved, "New form has no default answers");
        Check(!StudyQuestionnaireCsvStore.TrySave(output, response, out _, out string error) && error.Length > 0 &&
            Directory.GetFiles(output).Length == 0, "Incomplete condition form cannot write a CSV");
        Check(!response.SetRating(0, 0) && !response.SetRating(0, 8) && !response.SetRating(-1, 4) &&
            !response.SetOption(0, 0), "Out-of-range and wrong-form answers are rejected");
        for (int i = 0; i < 11; i++) response.SetRating(i, i % 7 + 1);
        Check(response.AnsweredCount == 11 && !response.IsComplete, "Eleven of twelve answers remains incomplete");
        response.SetRating(11, 7);
        bool savedCondition = StudyQuestionnaireCsvStore.TrySave(output, response, out string conditionPath, out error);
        Check(response.IsComplete && savedCondition,
            "A complete condition questionnaire saves successfully");
        var bytes = File.ReadAllBytes(conditionPath);
        Check(bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "CSV uses UTF-8 with BOM");
        var rows = ReadCsv(File.ReadAllText(conditionPath, Encoding.UTF8));
        Check(rows.Count == 13 && rows.All(row => row.Length == 22), "Condition CSV has twelve complete rows and 22 columns");
        Check(rows.Skip(1).All(row => row[2] == "TEST_ONLY" && row[3] == about.sessionId && row[7] == "Post-hoc" &&
            row[8] == "2" && row[10] == "2"), "CSV preserves participant/session/run/order and captured condition metadata");
        Check(rows.Skip(1).All(row => int.Parse(row[15], CultureInfo.InvariantCulture) >= 1 &&
            int.Parse(row[15], CultureInfo.InvariantCulture) <= 7 && row[20].EndsWith("Z") && row[21].EndsWith("Z")),
            "Ratings and per-question UTC timestamps are populated");
        string original = File.ReadAllText(conditionPath, Encoding.UTF8);
        DateTime originalWrite = File.GetLastWriteTimeUtc(conditionPath);
        Check(StudyQuestionnaireCsvStore.TrySave(output, response, out string duplicatePath, out error) &&
            duplicatePath == conditionPath && Directory.GetFiles(output, "*.csv").Length == 1 &&
            File.GetLastWriteTimeUtc(conditionPath) == originalWrite, "Repeated submit is idempotent and never appends duplicate rows");
        Check(!response.SetRating(0, 7) && response.GetRating(0) == 1, "Saved answers cannot be mutated");
        Check(!StudyQuestionnaireCsvStore.TrySave(Path.Combine(output, "other"), response, out _, out error),
            "A saved form cannot be duplicated into another folder");

        foreach (string condition in new[] { "During (no feedback)", "During (feedback)" })
        {
            var next = new StudyQuestionnaireResponse(Metadata(condition), false);
            for (int i = 0; i < 12; i++) next.SetRating(i, 4);
            Check(StudyQuestionnaireCsvStore.TrySave(output, next, out string nextPath, out error) &&
                ReadCsv(File.ReadAllText(nextPath, Encoding.UTF8))[1][7] == condition,
                "Each correction condition writes an independently labelled CSV: " + condition);
        }

        var final = new StudyQuestionnaireResponse(Metadata(), true);
        for (int i = 0; i < 4; i++) final.SetOption(i, i % 3);
        final.FreeText = " \r\n ";
        Check(final.AnsweredCount == 4 && !final.IsComplete &&
            !StudyQuestionnaireCsvStore.TrySave(output, final, out _, out error), "Blank final comment cannot be submitted");
        final.FreeText = "Helpful, \"clear\" responses.\r\n有反馈更容易理解。";
        string blocked = Path.Combine(output, "blocked-folder");
        File.WriteAllText(blocked, "test write failure");
        Check(!StudyQuestionnaireCsvStore.TrySave(blocked, final, out _, out error) && !final.IsSaved && error.Length > 0,
            "Write failure leaves a complete form unsaved and retryable");
        Check(final.SetOption(0, 2), "Answers remain editable after a save failure");
        Check(StudyQuestionnaireCsvStore.TrySave(output, final, out string finalPath, out error), "Saving can succeed after an earlier write failure");
        var finalRows = ReadCsv(File.ReadAllText(finalPath, Encoding.UTF8));
        Check(finalRows.Count == 6 && finalRows.All(row => row.Length == 22), "Final CSV has exactly five answer rows");
        Check(finalRows[1][16] == "During, feedback" && finalRows[1][17] == "During (feedback)" && finalRows[1][15] == string.Empty,
            "Final choices preserve participant labels and canonical condition IDs separately");
        Check(finalRows[5][18] == final.FreeText && finalRows[5][14] == "free_text", "Unicode, commas, quotes and multiline free text round-trip losslessly");
        Check(Directory.GetFiles(output, "*.tmp", SearchOption.AllDirectories).Length == 0, "Successful and failed saves leave no temporary files");

        var missing = new StudyQuestionnaireResponse(new StudyQuestionnaireMetadata(), false);
        for (int i = 0; i < 12; i++) missing.SetRating(i, 4);
        Check(!StudyQuestionnaireCsvStore.TrySave(output, missing, out _, out error), "Missing session metadata cannot produce an untraceable CSV");
        string result = JsonSerializer.Serialize(new { passed = true, check_count = checks.Count, checks, test_output = output },
            new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText("tmp/questionnaire-20261110/data-regression-results.json", result, Encoding.UTF8);
        Console.WriteLine(result);
    }
}
