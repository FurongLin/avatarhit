using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

// Questionnaire content, answer validation and persistence are independent of drone control.
public sealed class StudyQuestionnaireQuestion
{
    public readonly string Id, Category, Text, ChineseText;
    public readonly int Minimum, Maximum, Step;
    public readonly bool ReverseScored;
    public string ResponseType => Category == "NASA-TLX" ? "nasa_tlx_5"
        : Maximum == 100 ? "percentage_10" : "likert_7";
    public string LowerAnchor => Category == "NASA-TLX" ? Id == "TLX_OP" ? "Perfect" : "Very Low" : string.Empty;
    public string UpperAnchor => Category == "NASA-TLX" ? Id == "TLX_OP" ? "Failure" : "Very High" : string.Empty;

    public StudyQuestionnaireQuestion(string id, string category, string text,
        int minimum = 1, int maximum = 7, int step = 1, bool reverseScored = false, string chineseText = "")
    {
        Id = id;
        Category = category;
        Text = text;
        ChineseText = chineseText;
        Minimum = minimum;
        Maximum = maximum;
        Step = step;
        ReverseScored = reverseScored;
    }

    public bool IsValidRating(int rating) => rating >= Minimum && rating <= Maximum &&
        (rating - Minimum) % Step == 0;

    public string RatingLabel(int rating)
    {
        if (!IsValidRating(rating)) throw new ArgumentOutOfRangeException(nameof(rating));
        if (Category == "NASA-TLX") return rating.ToString(CultureInfo.InvariantCulture);
        return Maximum == 100 ? rating.ToString(CultureInfo.InvariantCulture) + "%"
            : StudyQuestionnaireData.RatingLabels[rating - 1];
    }

    public int Score(int rating)
    {
        if (!IsValidRating(rating)) throw new ArgumentOutOfRangeException(nameof(rating));
        return ReverseScored ? Minimum + Maximum - rating : rating;
    }
}

public static class StudyQuestionnaireData
{
    public const string Version = "TPSHRI14-PC5-RTLX6-Drone-20261119-v1";
    public const string ComparativeChoicesVersion = "Drone-Comparative-Choices-20261119-v2";
    public const string ComparativeWrittenVersion = "Drone-Comparative-Written-20261119-v2";
    public const int MaxComparativeTextLength = 4000;
    public const string HistoricalTrustControlVersion = "TPSHRI14-PC5-Drone-20261118-v1";
    // Kept for readers of previously saved forms. Historical SoAS data remain a different instrument.
    public const string LegacyVersion = "HDI-20261110-v1";
    public const string HistoricalSoasVersion = "SoAS-13-Tapal2017-v1";
    public const string InstrumentName = "Trust, Perceived Control and Raw NASA-TLX, 25 items";
    public const string TrustInstruction = "During the task you have just completed, what percentage of the time did the drone...";
    public const string ControlInstruction = "Please indicate how much you agree with the following statements about your interaction with the drone during the task you have just completed.";
    public const string NasaTlxInstruction = "Please rate your workload during the condition you have just completed. Consider each scale separately and select one rating from 0 to 100 in steps of 5.";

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

    // Contextualised for the drone task; these are not verbatim, unmodified instruments.
    // Trust: Schaefer (2016), TPS-HRI 14-item short form, distinct from the validated 40-item scale.
    // Perceived Control: adapted from Delgosha & Hajihheydari (2021), Appendix 1, five items.
    // Full citations, wording changes and limits of validation are recorded in the project questionnaire document.
    public static readonly IReadOnlyList<StudyQuestionnaireQuestion> ConditionQuestions = Array.AsReadOnly(new[]
    {
        new StudyQuestionnaireQuestion("T1", "Trust", "Successfully complete the task?", 0, 100, 10),
        new StudyQuestionnaireQuestion("T2", "Trust", "Act consistently?", 0, 100, 10),
        new StudyQuestionnaireQuestion("T3", "Trust", "Be reliable?", 0, 100, 10),
        new StudyQuestionnaireQuestion("T4", "Trust", "Be predictable?", 0, 100, 10),
        new StudyQuestionnaireQuestion("T5", "Trust", "Be dependable?", 0, 100, 10),
        new StudyQuestionnaireQuestion("T6", "Trust", "Follow your instructions?", 0, 100, 10),
        new StudyQuestionnaireQuestion("T7", "Trust", "Meet the needs of the task?", 0, 100, 10),
        new StudyQuestionnaireQuestion("T8", "Trust", "Perform exactly as instructed?", 0, 100, 10),
        new StudyQuestionnaireQuestion("T9", "Trust", "Make errors?", 0, 100, 10, true),
        new StudyQuestionnaireQuestion("T10", "Trust", "Provide appropriate information?", 0, 100, 10),
        new StudyQuestionnaireQuestion("T11", "Trust", "Malfunction?", 0, 100, 10, true),
        new StudyQuestionnaireQuestion("T12", "Trust", "Communicate with people?", 0, 100, 10),
        new StudyQuestionnaireQuestion("T13", "Trust", "Provide feedback?", 0, 100, 10),
        new StudyQuestionnaireQuestion("T14", "Trust", "Be unresponsive?", 0, 100, 10, true),
        new StudyQuestionnaireQuestion("PC1", "Perceived Control", "I felt that I had control over the drone during this task."),
        new StudyQuestionnaireQuestion("PC2", "Perceived Control", "During this interaction, I felt in control."),
        new StudyQuestionnaireQuestion("PC3", "Perceived Control", "I felt that I had no control over the drone's actions during this task.", 1, 7, 1, true),
        new StudyQuestionnaireQuestion("PC4", "Perceived Control", "I felt in control while interacting with the drone."),
        new StudyQuestionnaireQuestion("PC5", "Perceived Control", "Overall, I felt that I had control over the drone during this task."),
        // NASA-TLX six dimensions (NASA Ames rating scale); Raw TLX omits the 15 pairwise weights.
        // Hart (2006), NASA-Task Load Index (NASA-TLX); 20 Years Later. See the questionnaire document.
        // Performance already runs from Perfect (0) to Failure (100); do not reverse it a second time.
        new StudyQuestionnaireQuestion("TLX_MD", "NASA-TLX", "Mental Demand: How mentally demanding was the task?", 0, 100, 5),
        new StudyQuestionnaireQuestion("TLX_PD", "NASA-TLX", "Physical Demand: How physically demanding was the task?", 0, 100, 5),
        new StudyQuestionnaireQuestion("TLX_TD", "NASA-TLX", "Temporal Demand: How hurried or rushed was the pace of the task?", 0, 100, 5),
        new StudyQuestionnaireQuestion("TLX_OP", "NASA-TLX", "Performance: How successful were you in accomplishing what you were asked to do?", 0, 100, 5),
        new StudyQuestionnaireQuestion("TLX_EF", "NASA-TLX", "Effort: How hard did you have to work to accomplish your level of performance?", 0, 100, 5),
        new StudyQuestionnaireQuestion("TLX_FR", "NASA-TLX", "Frustration: How insecure, discouraged, irritated, stressed, and annoyed were you?", 0, 100, 5)
    });

    public static readonly IReadOnlyList<StudyQuestionnaireQuestion> ComparisonChoiceQuestions = Array.AsReadOnly(new[]
    {
        new StudyQuestionnaireQuestion("VR_Q1", "Comparative Control", "Which interaction method gave you the greatest sense of control?"),
        new StudyQuestionnaireQuestion("VR_Q2", "Comparative Trust", "Which interaction method made you trust the drone the most?"),
        new StudyQuestionnaireQuestion("VR_Q3", "Comparative Naturalness", "Which interaction method felt the most natural?"),
        new StudyQuestionnaireQuestion("VR_Q4", "Comparative Preference", "Which interaction method would you prefer to use in a real-world situation?")
    });

    public static readonly IReadOnlyList<StudyQuestionnaireQuestion> ComparisonTextQuestions = Array.AsReadOnly(new[]
    {
        new StudyQuestionnaireQuestion("Q1", "Comparative Most Preferred", "Which condition did you prefer the most, and why?",
            chineseText: "你最喜欢哪个条件？为什么？"),
        new StudyQuestionnaireQuestion("Q2", "Comparative Least Preferred", "Which condition did you prefer the least, and why?",
            chineseText: "你最不喜欢哪个条件？为什么？"),
        new StudyQuestionnaireQuestion("Q3", "Comparative Experience", "How did you feel about interacting with the drone across the three conditions?",
            chineseText: "在三个条件中，你对与无人机交互的整体感受如何？"),
        new StudyQuestionnaireQuestion("Q4", "Comparative Perceived Control", "Did you feel that you had enough control over the drone's actions? Why or why not?",
            chineseText: "你觉得自己是否能够充分控制无人机的行为？为什么？"),
        new StudyQuestionnaireQuestion("Q5", "Comparative Comments", "Was there anything frustrating, confusing, or particularly helpful during the interaction?",
            chineseText: "交互过程中有没有什么让你感到困惑、沮丧或者特别有帮助的地方？")
    });

    public static bool IsValidComparativeText(string text) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= MaxComparativeTextLength;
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
    string savedContents;
    DateTime submittedUtc;

    public readonly string QuestionnaireId = Guid.NewGuid().ToString("N");
    public readonly DateTime StartedUtc = DateTime.UtcNow;
    public bool IsComparative { get; private set; }
    public bool Comparative => IsComparative;
    public string QuestionnaireType { get; private set; }
    public string QuestionnaireVersion => IsComparative ? StudyQuestionnaireData.ComparativeChoicesVersion : StudyQuestionnaireData.Version;
    public string ParticipantId => metadata.participantId;
    public string Condition => metadata.condition;
    public string ConditionId => IsComparative ? string.Empty :
        metadata.condition == "Post-hoc" ? "A" : metadata.condition == "During (no feedback)" ? "B" :
        metadata.condition == "During (feedback)" ? "C" : string.Empty;
    public bool IsSaved { get; private set; }
    public string SavedPath { get; private set; } = string.Empty;
    public IReadOnlyList<StudyQuestionnaireQuestion> Questions => IsComparative
        ? StudyQuestionnaireData.ComparisonChoiceQuestions : StudyQuestionnaireData.ConditionQuestions;
    public int QuestionCount => Questions.Count;
    public int ComparisonChoicesAnswered
    {
        get
        {
            int count = 0;
            foreach (int option in options)
                if (option >= 0) count++;
            return count;
        }
    }
    public StudyQuestionnaireResponse(StudyQuestionnaireMetadata about, bool comparative, string questionnaireType = "post_condition")
    {
        if (about == null) throw new ArgumentNullException(nameof(about));
        if (!comparative && questionnaireType != "post_condition")
            throw new ArgumentException("The research questionnaire is administered after each condition.", nameof(questionnaireType));
        QuestionnaireType = comparative ? "comparative" : questionnaireType;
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
        for (int i = 0; i < ratings.Length; i++) ratings[i] = -1;
        options = IsComparative ? new int[StudyQuestionnaireData.ComparisonChoiceQuestions.Count] : Array.Empty<int>();
        for (int i = 0; i < options.Length; i++) options[i] = -1;
        answeredUtc = new DateTime[QuestionCount];
    }

    public bool SetRating(int index, int rating)
    {
        if (IsSaved || IsComparative || index < 0 || index >= ratings.Length || !Questions[index].IsValidRating(rating))
            return false;
        ratings[index] = rating;
        answeredUtc[index] = DateTime.UtcNow;
        return true;
    }

    public int GetRating(int index) => ratings[index];

    // Compatibility for callers that previously requested SoAS means. Current project-specific questions
    // are a different instrument and must never be scored as SoPA / SoNA.
    public bool TryGetSubscaleMeans(out double positive, out double negative)
    {
        positive = negative = double.NaN;
        return false;
    }

    // Scores retain each instrument's scale. Do not combine Trust, Control and workload.
    public bool TryGetConditionMeans(out double trust, out double control)
    {
        trust = control = double.NaN;
        if (IsComparative || !IsComplete) return false;
        double trustTotal = 0d, controlTotal = 0d;
        for (int i = 0; i < ratings.Length; i++)
        {
            int score = Questions[i].Score(ratings[i]);
            if (Questions[i].Category == "Trust") trustTotal += score;
            else if (Questions[i].Category == "Perceived Control") controlTotal += score;
        }
        trust = trustTotal / 14d;
        control = controlTotal / 5d;
        return true;
    }

    public bool TryGetRawNasaTlxMean(out double workload)
    {
        workload = double.NaN;
        if (IsComparative || !IsComplete) return false;
        double total = 0d;
        int count = 0;
        for (int i = 0; i < ratings.Length; i++)
            if (Questions[i].Category == "NASA-TLX")
            {
                total += ratings[i];
                count++;
            }
        if (count != 6) return false;
        workload = total / 6d;
        return true;
    }

    public bool SetOption(int index, int option)
    {
        if (IsSaved || !CanChooseComparisonOption(index) || option < 0 ||
            option >= StudyQuestionnaireData.ComparisonOptions.Count)
            return false;
        options[index] = option;
        answeredUtc[index] = DateTime.UtcNow;
        return true;
    }

    public int GetOption(int index) => options[index];

    public bool CanChooseComparisonOption(int index)
    {
        if (!IsComparative || index < 0 || index >= options.Length) return false;
        if (index != options.Length - 1) return true;
        for (int earlier = 0; earlier < index; earlier++)
            if (options[earlier] < 0) return false;
        return true;
    }

    public int AnsweredCount
    {
        get
        {
            if (IsComparative) return ComparisonChoicesAnswered;
            int count = 0;
            for (int i = 0; i < ratings.Length; i++)
                if (Questions[i].IsValidRating(ratings[i])) count++;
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
        TryGetConditionMeans(out double trustMean, out double controlMean);
        TryGetRawNasaTlxMean(out double workloadMean);
        var contents = new StringBuilder();
        contents.Append(StudyQuestionnaireCsvStore.Header).Append("\r\n");
        for (int i = 0; i < QuestionCount; i++)
        {
            StudyQuestionnaireQuestion question = Questions[i];
            var fields = new[]
            {
                "2", QuestionnaireVersion, metadata.participantId, metadata.sessionId,
                metadata.interfaceMode, QuestionnaireId, QuestionnaireType,
                metadata.condition, metadata.conditionRun.ToString(CultureInfo.InvariantCulture),
                metadata.conditionOrder, metadata.conditionPosition.ToString(CultureInfo.InvariantCulture),
                question.Id, question.Category, question.Text, IsComparative ? "single_choice" : question.ResponseType,
                IsComparative ? string.Empty : ratings[i].ToString(CultureInfo.InvariantCulture),
                IsComparative ? StudyQuestionnaireData.ComparisonOptions[options[i]] : question.RatingLabel(ratings[i]),
                IsComparative ? StudyQuestionnaireData.ComparisonConditionNames[options[i]] : string.Empty,
                string.Empty, Timestamp(StartedUtc), Timestamp(answeredUtc[i]), Timestamp(submittedUtc),
                IsComparative ? string.Empty : question.ReverseScored ? "true" : "false",
                IsComparative ? string.Empty : question.Score(ratings[i]).ToString(CultureInfo.InvariantCulture),
                IsComparative ? string.Empty : (question.Category == "Trust" ? trustMean
                    : question.Category == "NASA-TLX" ? workloadMean : controlMean).ToString("G17", CultureInfo.InvariantCulture),
                ConditionId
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
        "response_type,rating,selected_option,selected_condition,free_text,started_utc,answered_utc,submitted_utc," +
        "reverse_scored,scored_rating,subscale_mean,condition_id";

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
