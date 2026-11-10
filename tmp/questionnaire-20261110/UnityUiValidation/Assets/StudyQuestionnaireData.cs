using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

// Questionnaire content, answer validation and persistence are independent of drone control.
public sealed class StudyQuestionnaireQuestion
{
    public readonly string Id, Category, Text;

    public StudyQuestionnaireQuestion(string id, string category, string text)
    {
        Id = id;
        Category = category;
        Text = text;
    }
}

public static class StudyQuestionnaireData
{
    public const string Version = "HDI-20261110-v1";

    public static readonly IReadOnlyList<string> RatingLabels = Array.AsReadOnly(new[]
    {
        "Strongly disagree", "Disagree", "Somewhat disagree", "Neither agree nor disagree",
        "Somewhat agree", "Agree", "Strongly agree"
    });

    public static readonly IReadOnlyList<string> ComparisonOptions = Array.AsReadOnly(new[]
    {
        "Post-hoc", "During, no feedback", "During, feedback"
    });

    // These values match UserStudy's CSV condition names, independently of participant-facing labels.
    public static readonly IReadOnlyList<string> ComparisonConditionNames = Array.AsReadOnly(new[]
    {
        "Post-hoc", "During (no feedback)", "During (feedback)"
    });

    public static readonly IReadOnlyList<StudyQuestionnaireQuestion> ConditionQuestions = Array.AsReadOnly(new[]
    {
        new StudyQuestionnaireQuestion("T1", "Trust", "I trusted the drone to carry out the task as intended."),
        new StudyQuestionnaireQuestion("T2", "Trust", "I was confident that the drone understood my corrections."),
        new StudyQuestionnaireQuestion("T3", "Trust", "I felt that I could rely on the drone to respond appropriately to my input."),
        new StudyQuestionnaireQuestion("C1", "Collaboration", "The drone and I worked effectively together."),
        new StudyQuestionnaireQuestion("C2", "Collaboration", "I was able to coordinate my actions with the drone."),
        new StudyQuestionnaireQuestion("C3", "Collaboration", "The correction mechanism helped us achieve the task goal."),
        new StudyQuestionnaireQuestion("P1", "Perceived Control", "I felt in control of the task while the drone was operating."),
        new StudyQuestionnaireQuestion("P2", "Perceived Control", "I could intervene when I needed to."),
        new StudyQuestionnaireQuestion("P3", "Perceived Control", "I felt that the drone responded to my corrections in a predictable way."),
        new StudyQuestionnaireQuestion("F1", "Feedback and Interaction Experience", "It was clear whether the drone had received and understood my correction."),
        new StudyQuestionnaireQuestion("F2", "Feedback and Interaction Experience", "The drone's behaviour after my correction was predictable."),
        new StudyQuestionnaireQuestion("F3", "Feedback and Interaction Experience", "Overall, I was satisfied with the interaction.")
    });

    public static readonly IReadOnlyList<StudyQuestionnaireQuestion> FinalQuestions = Array.AsReadOnly(new[]
    {
        new StudyQuestionnaireQuestion("Q1", "Comparative Control", "Which interaction method gave you the greatest sense of control?"),
        new StudyQuestionnaireQuestion("Q2", "Comparative Trust", "Which interaction method made you trust the drone the most?"),
        new StudyQuestionnaireQuestion("Q3", "Comparative Naturalness", "Which interaction method felt the most natural?"),
        new StudyQuestionnaireQuestion("Q4", "Comparative Preference", "Which interaction method would you prefer to use in a real-world situation?"),
        new StudyQuestionnaireQuestion("Q5", "Comparative Comments", "What did you find most frustrating or helpful about the interaction methods?")
    });
}

// Captured when a questionnaire opens, so subsequent condition changes cannot relabel its answers.
public sealed class StudyQuestionnaireMetadata
{
    public string participantId = string.Empty, sessionId = string.Empty, interfaceMode = string.Empty;
    public string condition = string.Empty, conditionOrder = string.Empty;
    public int conditionRun = 1, conditionPosition = 1;
}

public sealed class StudyQuestionnaireResponse
{
    readonly StudyQuestionnaireMetadata metadata;
    readonly int[] ratings, options;
    readonly DateTime[] answeredUtc;
    string freeText = string.Empty;
    string savedContents;
    DateTime submittedUtc;

    public readonly string QuestionnaireId = Guid.NewGuid().ToString("N");
    public readonly DateTime StartedUtc = DateTime.UtcNow;
    public bool IsComparative { get; private set; }
    public bool Comparative => IsComparative;
    public bool IsSaved { get; private set; }
    public string SavedPath { get; private set; } = string.Empty;
    public IReadOnlyList<StudyQuestionnaireQuestion> Questions => IsComparative
        ? StudyQuestionnaireData.FinalQuestions : StudyQuestionnaireData.ConditionQuestions;
    public int QuestionCount => Questions.Count;

    public StudyQuestionnaireResponse(StudyQuestionnaireMetadata about, bool comparative)
    {
        if (about == null) throw new ArgumentNullException(nameof(about));
        metadata = new StudyQuestionnaireMetadata
        {
            participantId = about.participantId ?? string.Empty,
            sessionId = about.sessionId ?? string.Empty,
            interfaceMode = about.interfaceMode ?? string.Empty,
            condition = comparative ? "All conditions" : about.condition ?? string.Empty,
            conditionOrder = about.conditionOrder ?? string.Empty,
            conditionRun = about.conditionRun,
            conditionPosition = about.conditionPosition
        };
        IsComparative = comparative;
        ratings = new int[StudyQuestionnaireData.ConditionQuestions.Count];
        options = new[] { -1, -1, -1, -1 };
        answeredUtc = new DateTime[QuestionCount];
    }

    public string FreeText
    {
        get => freeText;
        set
        {
            if (IsSaved || !IsComparative) return;
            string next = value ?? string.Empty;
            if (freeText == next) return;
            freeText = next;
            answeredUtc[4] = DateTime.UtcNow;
        }
    }

    public bool SetRating(int index, int rating)
    {
        if (IsSaved || IsComparative || index < 0 || index >= ratings.Length || rating < 1 || rating > 7)
            return false;
        ratings[index] = rating;
        answeredUtc[index] = DateTime.UtcNow;
        return true;
    }

    public int GetRating(int index) => ratings[index];

    public bool SetOption(int index, int option)
    {
        if (IsSaved || !IsComparative || index < 0 || index >= options.Length || option < 0 ||
            option >= StudyQuestionnaireData.ComparisonOptions.Count)
            return false;
        options[index] = option;
        answeredUtc[index] = DateTime.UtcNow;
        return true;
    }

    public int GetOption(int index) => options[index];

    public int AnsweredCount
    {
        get
        {
            int count = 0;
            if (IsComparative)
            {
                foreach (int option in options)
                    if (option >= 0 && option < StudyQuestionnaireData.ComparisonOptions.Count) count++;
                if (!string.IsNullOrWhiteSpace(freeText)) count++;
            }
            else
                foreach (int rating in ratings)
                    if (rating >= 1 && rating <= 7) count++;
            return count;
        }
    }

    public bool IsComplete => AnsweredCount == QuestionCount;

    internal string FileName
    {
        get
        {
            string kind = IsComparative ? "comparative" : "condition";
            return SafeName(metadata.sessionId) + "_" + kind + "_" + QuestionnaireId + "_questionnaire.csv";
        }
    }

    internal string SaveContents()
    {
        if (savedContents != null) return savedContents;
        if (!IsComplete) throw new InvalidOperationException("Please answer every question before submitting.");
        if (string.IsNullOrWhiteSpace(metadata.sessionId))
            throw new InvalidOperationException("The questionnaire has no study session ID.");
        if (string.IsNullOrWhiteSpace(metadata.interfaceMode))
            throw new InvalidOperationException("The questionnaire has no study mode.");
        if (!IsComparative && string.IsNullOrWhiteSpace(metadata.condition))
            throw new InvalidOperationException("The questionnaire has no experimental condition.");

        submittedUtc = DateTime.UtcNow;
        var contents = new StringBuilder();
        contents.Append(StudyQuestionnaireCsvStore.Header).Append("\r\n");
        for (int i = 0; i < QuestionCount; i++)
        {
            StudyQuestionnaireQuestion question = Questions[i];
            bool choice = IsComparative && i < options.Length;
            bool text = IsComparative && !choice;
            var fields = new[]
            {
                "1", StudyQuestionnaireData.Version, metadata.participantId, metadata.sessionId,
                metadata.interfaceMode, QuestionnaireId, IsComparative ? "comparative" : "post_condition",
                metadata.condition, metadata.conditionRun.ToString(CultureInfo.InvariantCulture),
                metadata.conditionOrder, metadata.conditionPosition.ToString(CultureInfo.InvariantCulture),
                question.Id, question.Category, question.Text, text ? "free_text" : choice ? "single_choice" : "likert_7",
                IsComparative ? string.Empty : ratings[i].ToString(CultureInfo.InvariantCulture),
                !IsComparative ? StudyQuestionnaireData.RatingLabels[ratings[i] - 1] : choice
                    ? StudyQuestionnaireData.ComparisonOptions[options[i]] : string.Empty,
                choice ? StudyQuestionnaireData.ComparisonConditionNames[options[i]] : string.Empty,
                text ? freeText : string.Empty, Timestamp(StartedUtc), Timestamp(answeredUtc[i]), Timestamp(submittedUtc)
            };
            for (int column = 0; column < fields.Length; column++)
            {
                if (column > 0) contents.Append(',');
                contents.Append(Csv(fields[column]));
            }
            contents.Append("\r\n");
        }
        return contents.ToString();
    }

    internal void MarkSaved(string path, string contents)
    {
        SavedPath = path;
        savedContents = contents;
        IsSaved = true;
    }

    static string Timestamp(DateTime value) => value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    static string Csv(string value)
    {
        string text = value ?? string.Empty;
        return text.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }

    static string SafeName(string value)
    {
        var safe = new StringBuilder();
        foreach (char character in value ?? string.Empty)
            safe.Append(char.IsLetterOrDigit(character) || character == '-' || character == '_' ? character : '_');
        if (safe.Length > 100) safe.Length = 100;
        return safe.Length > 0 ? safe.ToString() : "session";
    }
}

public static class StudyQuestionnaireCsvStore
{
    public const string Header = "schema_version,questionnaire_version,participant,session_id,mode,questionnaire_id," +
        "questionnaire_type,condition,run,condition_order,condition_position,question_id,question_category,question_text," +
        "response_type,rating,selected_option,selected_condition,free_text,started_utc,answered_utc,submitted_utc";

    // A complete form is one independently usable CSV. Same-directory rename prevents partial final files;
    // failed writes leave the answers editable for retry, and successful forms cannot be submitted twice.
    public static bool TrySave(string directory, StudyQuestionnaireResponse response, out string path, out string error)
    {
        path = string.Empty;
        error = string.Empty;
        string temporary = null;
        try
        {
            if (response == null) throw new ArgumentNullException(nameof(response));
            if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("The questionnaire folder is not configured.");
            string contents = response.SaveContents();
            string folder = Path.GetFullPath(directory);
            Directory.CreateDirectory(folder);
            path = Path.Combine(folder, response.FileName);
            if (response.IsSaved && !string.Equals(path, response.SavedPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("This questionnaire has already been saved to a different folder.");
            if (File.Exists(path))
            {
                if (!string.Equals(File.ReadAllText(path, Encoding.UTF8), contents, StringComparison.Ordinal))
                    throw new IOException("An existing questionnaire file has different contents; it was not overwritten.");
                response.MarkSaved(path, contents);
                return true;
            }

            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var writer = new StreamWriter(stream, new UTF8Encoding(true), 4096, true))
                {
                    writer.Write(contents);
                    writer.Flush();
                }
                stream.Flush(true);
            }
            File.Move(temporary, path);
            temporary = null;
            response.MarkSaved(path, contents);
            return true;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            return false;
        }
        finally
        {
            if (temporary != null)
            {
                try { File.Delete(temporary); }
                catch (Exception) { /* Retain the original save failure for the participant's retry. */ }
            }
        }
    }
}
