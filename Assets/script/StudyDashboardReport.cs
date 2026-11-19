using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// Writes an offline report from the authoritative command CSVs. Only the small, selected
// event timeline is cached; generating a report never scans the large position-sample CSVs.
public sealed class StudyDashboardReport
{
    const string Placeholder = "__DASHBOARD_DATA__";
    const string TrustControlQuestionnaireVersion = "TPSHRI14-PC5-Drone-20261118-v1";
    const string TrustControlTlxQuestionnaireVersion = "TPSHRI14-PC5-RTLX6-Drone-20261119-v1";
    static readonly string[] NasaTlxQuestionIds = { "TLX_MD", "TLX_PD", "TLX_TD", "TLX_OP", "TLX_EF", "TLX_FR" };
    static readonly HashSet<string> TimelineKinds = new HashSet<string>(StringComparer.Ordinal)
    {
        "command_start", "command", "initial_selection", "task_started", "corrected",
        "correction_too_late", "correction_unclear", "correction_failed", "cannot_execute",
        "task_failed", "task_completed", "command_done", "cancelled", "stopped",
        "predefined_trial_configured", "predefined_trial_start", "predefined_first_selection",
        "predefined_correction_received", "predefined_correction_accepted", "predefined_robot_acknowledgement",
        "predefined_trial_completed", "predefined_trial_failed", "predefined_configuration_invalid",
        "robot_first_movement", "target_toy_grasped", "target_toy_placed", "placement_verification", "debug_trial_reset",
        "user_input", "input_disposition", "selection_trace", "robot_task_attempt_failed", "not_listening", "busy",
        "clarification", "candidate", "candidate_confirmed", "confirmed", "rejected", "source_selection_policy",
        "source_estimate_execution", "correction_estimate_execution", "correction_intent", "correction_target_resolved",
        "correction_precision_failed", "selection_region_selected", "selection_region_failed", "ray_overruled",
        "destination_pinned", "returning_toy", "toy_returned"
    };
    static readonly string[] TimelineContextFields =
    {
        "utterance", "trial_uid", "input_id", "trial_id", "trial_attempt", "source_name", "destination_name",
        "source_path", "destination_path", "task_execution_id", "status", "model_snapshot_scope", "model_snapshot_input_id",
        "model_name", "model_latency_ms", "model_object_label", "model_object_x", "model_object_y",
        "model_destination_label", "model_destination_x", "model_destination_y", "ray_hit_name",
        "ray_origin_x", "ray_origin_y", "ray_origin_z", "ray_direction_x", "ray_direction_y", "ray_direction_z",
        "ray_hit_x", "ray_hit_y", "ray_hit_z", "selection_region_active", "selection_region_center", "selection_region_center_x",
        "selection_region_center_y", "selection_region_center_z", "selection_region_half_angle_deg",
        "selection_region_radius_m", "monotonic_s", "trial_state"
    };

    readonly string root, mode, sessionId, template;
    readonly JObject cache;
    readonly Dictionary<string, JObject> timeline = new Dictionary<string, JObject>(StringComparer.Ordinal);
    readonly HashSet<string> eventIds = new HashSet<string>(StringComparer.Ordinal);

    public StudyDashboardReport(string root, string mode, string sessionId, string template)
    {
        this.root = Path.GetFullPath(root);
        this.mode = NormalizeMode(mode);
        this.sessionId = ValidateSessionId(sessionId);
        this.template = ValidateTemplate(template);
        string cachePath = CachePath(this.root, this.mode, sessionId);
        cache = File.Exists(cachePath) ? ReadCache(cachePath, this.mode, sessionId) : new JObject
        {
            ["version"] = 2, ["mode"] = this.mode, ["session_id"] = sessionId,
            ["experiment_complete"] = false, ["trials"] = new JArray()
        };
        foreach (JObject trial in (JArray)cache["trials"])
        {
            string key = CacheTrialKey(trial);
            if (timeline.ContainsKey(key))
                throw new InvalidDataException("Duplicate task in the dashboard timeline cache.");
            timeline.Add(key, trial);
            foreach (JObject item in (JArray)trial["events"])
                eventIds.Add(EventKey((string)item["event_id"], (string)item["time_utc"]));
        }
    }

    // Called after the event CSV write. Non-timeline events return before parsing or allocating
    // any of the large toy_state_json field used by historical state samples.
    public void RecordEvent(string kind, string csvRow, string csvHeader = null)
    {
        bool completion = kind == "experiment_complete";
        if (!completion && !TimelineKinds.Contains(kind))
            return;
        using (var reader = new StringReader(csvRow ?? string.Empty))
        {
            CsvRecord record = ReadCsv(reader).FirstOrDefault();
            if (record == null || record.Fields.Length < 10)
                throw new InvalidDataException("Incomplete event row for the dashboard timeline.");
            string[] fields = record.Fields;
            Dictionary<string, string> named = null;
            if (!string.IsNullOrEmpty(csvHeader))
            {
                CsvRecord header;
                using (var headerReader = new StringReader(csvHeader)) header = ReadCsv(headerReader).FirstOrDefault();
                if (header == null || header.Fields.Length != fields.Length || header.Fields.Distinct(StringComparer.Ordinal).Count() != header.Fields.Length)
                    throw new InvalidDataException("Dashboard event header does not match its row.");
                named = new Dictionary<string, string>(StringComparer.Ordinal);
                for (int i = 0; i < fields.Length; i++) named[header.Fields[i]] = fields[i];
            }
            if (fields[1] != sessionId || fields[8] != kind)
                throw new InvalidDataException("Dashboard event does not match its session or kind.");
            if (completion)
            {
                cache["experiment_complete"] = true;
                return;
            }
            if (fields[2].Length == 0 || fields[3].Length == 0 || fields[4].Length == 0)
                return;
            if (!eventIds.Add(EventKey(fields[5], fields[6])))
                return;
            string uid = named != null && named.TryGetValue("trial_uid", out string value) ? value : string.Empty;
            string key = string.IsNullOrEmpty(uid) ? TrialKey(fields[2], fields[3], fields[4]) : "uid:" + uid;
            if (!timeline.TryGetValue(key, out JObject trial))
            {
                trial = new JObject
                {
                    ["condition"] = fields[2], ["run"] = fields[3], ["command"] = fields[4],
                    ["trial_uid"] = uid,
                    ["events"] = new JArray()
                };
                timeline.Add(key, trial);
                ((JArray)cache["trials"]).Add(trial);
            }
            var item = new JObject
            {
                ["event_id"] = fields[5], ["time_utc"] = fields[6], ["event"] = kind,
                ["detail"] = fields[9], ["trial_elapsed_s"] = fields[7]
            };
            if (named != null)
                foreach (string field in TimelineContextFields)
                    if (named.TryGetValue(field, out string context)) item[field] = context;
            ((JArray)trial["events"]).Add(item);
            cache["version"] = 2;
        }
    }

    public void Publish()
    {
        AtomicWrite(CachePath(root, mode, sessionId), cache.ToString(Formatting.None));
        PublishFromDisk(root, template);
    }

    // Also used after migrating earlier mixed-mode CSVs. No running UserStudy is required.
    public static void PublishFromDisk(string root, string template)
    {
        template = ValidateTemplate(template);
        root = Path.GetFullPath(root);
        JObject data = BuildDataFromDisk(root);
        string json = data.ToString(Formatting.None)
            .Replace("<", "\\u003c").Replace(">", "\\u003e").Replace("&", "\\u0026")
            .Replace("\u2028", "\\u2028").Replace("\u2029", "\\u2029");
        AtomicWrite(Path.Combine(root, "Analysis", "condition_dashboard.html"), template.Replace(Placeholder, json));
    }

    public static JObject BuildDataFromDisk(string root)
    {
        root = Path.GetFullPath(root);
        var sessions = new JArray();
        var trials = new JArray();
        var questionnaireWarnings = new JArray();
        string defaultSession = string.Empty, latestFormalStart = string.Empty, latestStart = string.Empty, latestSession = string.Empty;
        foreach (string mode in new[] { "debug", "experiment" })
        {
            string folderName = ModeFolder(mode), folder = Path.Combine(root, folderName);
            if (!Directory.Exists(folder))
                continue;
            foreach (string file in Directory.GetFiles(folder, "*_commands.csv").OrderBy(p => p, StringComparer.Ordinal))
            {
                string filename = Path.GetFileName(file);
                string id = ValidateSessionId(filename.Substring(0, filename.Length - "_commands.csv".Length));
                string cachePath = CachePath(root, mode, id);
                JObject cached = File.Exists(cachePath) ? ReadCache(cachePath, mode, id) : null;
                var fileRows = new List<JObject>();
                string participant = string.Empty;
                int count = 0;
                using (var stream = OpenShared(file))
                using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                {
                    string[] header = null;
                    foreach (CsvRecord record in ReadCsv(reader))
                    {
                        if (header == null)
                        {
                            header = record.Fields;
                            if (header.Distinct(StringComparer.Ordinal).Count() != header.Length ||
                                new[] { "participant", "session_id", "condition", "run", "command", "started_utc", "seconds", "result" }.Any(f => !header.Contains(f)))
                                throw new InvalidDataException("Invalid command CSV header: " + filename);
                            continue;
                        }
                        if (record.Fields.Length != header.Length)
                            throw new InvalidDataException("Incomplete command CSV row: " + filename + ":" + record.StartLine);
                        var row = new JObject();
                        for (int i = 0; i < header.Length; i++)
                            row[header[i]] = record.Fields[i];
                        if ((string)row["session_id"] != id)
                            throw new InvalidDataException("Command CSV session does not match its filename: " + filename);
                        row["mode"] = mode;
                        row["source_file"] = folderName + "/" + filename;
                        row["csv_line"] = record.StartLine;
                        row["mode_evidence"] = new JObject { ["basis"] = "Explicit logging folder: " + folderName };
                        fileRows.Add(row);
                        trials.Add(row);
                        participant = (string)row["participant"];
                        count++;
                        string started = (string)row["started_utc"];
                        if (string.CompareOrdinal(started, latestStart) >= 0)
                        {
                            latestStart = started;
                            latestSession = id;
                        }
                        if (mode == "experiment" && string.CompareOrdinal(started, latestFormalStart) >= 0)
                        {
                            latestFormalStart = started;
                            defaultSession = id;
                        }
                    }
                }
                AttachTrialEvidence(fileRows, cached);
                sessions.Add(new JObject
                {
                    ["id"] = id, ["mode"] = mode, ["participant"] = participant,
                    ["command_file"] = folderName + "/" + filename,
                    ["event_file"] = folderName + "/" + id + "_events.csv",
                    ["trial_count"] = count, ["formal_trial_count"] = mode == "experiment" ? count : 0,
                    ["debug_trial_count"] = mode == "debug" ? count : 0,
                    ["experiment_complete"] = (bool?)cached?["experiment_complete"] ?? false
                });
            }
        }
        JArray questionnaires = ReadQuestionnaires(root, sessions, questionnaireWarnings);
        foreach (JObject session in sessions)
        {
            JObject[] forms = questionnaires.OfType<JObject>().Where(form =>
                (string)session["mode"] == "experiment" && (string)form["session_id"] == (string)session["id"]).ToArray();
            session["questionnaire_count"] = forms.Length;
            session["post_condition_questionnaire_count"] = forms.Count(form => (string)form["questionnaire_type"] == "post_condition");
            session["post_experiment_questionnaire_count"] = forms.Count(form => (string)form["questionnaire_type"] == "post_experiment");
            session["soas_questionnaire_count"] = forms.Count(form => (string)form["questionnaire_version"] == "SoAS-13-Tapal2017-v1");
            session["hdi_questionnaire_count"] = forms.Count(form => (string)form["questionnaire_version"] == "HDI-20261110-v1" &&
                (string)form["questionnaire_type"] == "post_condition");
            session["trust_control_questionnaire_count"] = forms.Count(form => (string)form["questionnaire_version"] == TrustControlQuestionnaireVersion &&
                (string)form["questionnaire_type"] == "post_condition");
            session["trust_control_tlx_questionnaire_count"] = forms.Count(form => (string)form["questionnaire_version"] == TrustControlTlxQuestionnaireVersion &&
                (string)form["questionnaire_type"] == "post_condition");
            session["comparative_questionnaire_saved"] = forms.Any(form => (string)form["questionnaire_type"] == "comparative" &&
                (string)form["questionnaire_version"] != StudyQuestionnaireData.ComparativeWrittenVersion);
        }
        return new JObject
        {
            ["sessions"] = sessions, ["trials"] = trials, ["questionnaires"] = questionnaires,
            ["questionnaire_warnings"] = questionnaireWarnings,
            ["review"] = new JObject
            {
                ["default_session"] = defaultSession.Length > 0 ? defaultSession : latestSession,
                ["default_mode"] = defaultSession.Length > 0 ? "experiment" : "debug",
                ["all_trials"] = trials.Count,
                ["generated_utc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                ["update_policy"] = "Updated by Unity after a task or questionnaire is saved; reload this same HTML to view the latest saved records.",
                ["mode_source"] = "Debug / Experiment log directories; historical files were split using event markers.",
                ["accuracy"] = "Blank correctness labels are unavailable, not zero. Correction events do not establish true selection error."
            }
        };
    }

    // Questionnaires are small, independently and atomically saved CSVs. A damaged form must not
    // suppress the task report or cause missing answers to become zero ratings.
    static JArray ReadQuestionnaires(string root, JArray sessions, JArray warnings)
    {
        var result = new JArray();
        string folder = Path.Combine(root, "Experiment", "Questionnaires");
        if (!Directory.Exists(folder)) return result;
        var formalSessions = new HashSet<string>(sessions.OfType<JObject>()
            .Where(session => (string)session["mode"] == "experiment").Select(session => (string)session["id"]), StringComparer.Ordinal);
        var seenForms = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in Directory.GetFiles(folder, "*_questionnaire.csv").OrderBy(path => path, StringComparer.Ordinal))
        {
            string filename = Path.GetFileName(file), relative = "Experiment/Questionnaires/" + filename;
            string inferredSession = formalSessions.FirstOrDefault(id => filename.StartsWith(id + "_", StringComparison.Ordinal)) ?? string.Empty;
            try
            {
                var answers = new JArray();
                using (var stream = OpenShared(file))
                using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                {
                    string[] header = null;
                    foreach (CsvRecord record in ReadCsv(reader))
                    {
                        if (header == null)
                        {
                            header = record.Fields;
                            string[] required = { "schema_version", "questionnaire_version", "participant", "session_id", "mode", "questionnaire_id",
                                "questionnaire_type", "condition", "run", "condition_order", "condition_position", "question_id", "question_category",
                                "question_text", "response_type", "rating", "selected_option", "selected_condition", "free_text", "started_utc", "answered_utc", "submitted_utc" };
                            if (header.Distinct(StringComparer.Ordinal).Count() != header.Length || required.Any(field => !header.Contains(field)))
                                throw new InvalidDataException("Invalid questionnaire CSV header.");
                            continue;
                        }
                        if (record.Fields.Length != header.Length)
                            throw new InvalidDataException("Incomplete questionnaire CSV row at line " + record.StartLine + ".");
                        var answer = new JObject();
                        for (int i = 0; i < header.Length; i++) answer[header[i]] = record.Fields[i];
                        answer["csv_line"] = record.StartLine;
                        answers.Add(answer);
                    }
                }
                if (answers.Count == 0) throw new InvalidDataException("Questionnaire has no saved answers.");
                var first = (JObject)answers[0];
                string sessionId = (string)first["session_id"], type = (string)first["questionnaire_type"], condition = (string)first["condition"];
                if (!formalSessions.Contains(sessionId) || (string)first["mode"] != "Experiment")
                    throw new InvalidDataException("Questionnaire does not match a formal experiment session.");
                string version = (string)first["questionnaire_version"];
                bool nasaTlx = version == TrustControlTlxQuestionnaireVersion;
                bool writtenComparative = version == StudyQuestionnaireData.ComparativeWrittenVersion;
                bool currentComparative = writtenComparative || version == StudyQuestionnaireData.ComparativeChoicesVersion;
                IReadOnlyList<StudyQuestionnaireQuestion> comparativeQuestions = writtenComparative
                    ? StudyQuestionnaireData.ComparisonTextQuestions : StudyQuestionnaireData.ComparisonChoiceQuestions;
                bool soas = version == "SoAS-13-Tapal2017-v1", hdi = version == "HDI-20261110-v1",
                    trustControl = version == TrustControlQuestionnaireVersion || nasaTlx;
                if ((string)first["schema_version"] != (trustControl || currentComparative ? "2" : "1") ||
                    (!soas && !hdi && !trustControl && !currentComparative) ||
                    string.IsNullOrWhiteSpace((string)first["questionnaire_id"]))
                    throw new InvalidDataException("Questionnaire schema or identifier is missing or unsupported.");
                bool comparative = type == "comparative", overall = type == "post_experiment";
                string[] conditions = { "Post-hoc", "During (no feedback)", "During (feedback)" };
                if (type != "post_condition" && !comparative && !overall || currentComparative && !comparative ||
                    comparative && !hdi && !trustControl && !currentComparative || overall && !soas ||
                    (comparative || overall) && condition != "All conditions" ||
                    !comparative && !overall && !conditions.Contains(condition))
                    throw new InvalidDataException("Questionnaire type or condition is invalid.");
                if (!int.TryParse((string)first["run"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int run) ||
                    (comparative || overall) && run != 0 || !comparative && !overall && run < 1)
                    throw new InvalidDataException("Questionnaire run is invalid.");
                if (!int.TryParse((string)first["condition_position"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int position) ||
                    (comparative || overall) && position != 0 || !comparative && !overall && (position < 1 || position > 3))
                    throw new InvalidDataException("Questionnaire condition position is invalid.");
                string expectedFilename = sessionId + (comparative ? "_comparative_" : overall ? "_soas_" : "_condition_") + (string)first["questionnaire_id"] + "_questionnaire.csv";
                if (filename != expectedFilename) throw new InvalidDataException("Questionnaire filename does not match its metadata.");
                string[] expected = currentComparative ? comparativeQuestions.Select(question => question.Id).ToArray()
                    : comparative ? new[] { "Q1", "Q2", "Q3", "Q4", "Q5" }
                    : soas ? Enumerable.Range(1, 13).Select(index => "SoAS" + index.ToString("D2", CultureInfo.InvariantCulture)).ToArray()
                    : trustControl ? Enumerable.Range(1, 14).Select(index => "T" + index.ToString(CultureInfo.InvariantCulture))
                        .Concat(Enumerable.Range(1, 5).Select(index => "PC" + index.ToString(CultureInfo.InvariantCulture)))
                        .Concat(nasaTlx ? NasaTlxQuestionIds : Array.Empty<string>()).ToArray()
                    : new[] { "T1", "T2", "T3", "C1", "C2", "C3", "P1", "P2", "P3", "F1", "F2", "F3" };
                if (answers.Count != expected.Length || answers.Select(answer => (string)answer["question_id"]).Distinct(StringComparer.Ordinal).Count() != expected.Length ||
                    expected.Any(id => !answers.Any(answer => (string)answer["question_id"] == id)))
                    throw new InvalidDataException("Questionnaire is incomplete or has duplicate question IDs.");
                string[] metadata = { "schema_version", "questionnaire_version", "participant", "session_id", "mode", "questionnaire_id",
                    "questionnaire_type", "condition", "run", "condition_order", "condition_position", "started_utc", "submitted_utc" };
                foreach (JObject answer in answers)
                {
                    if (metadata.Any(field => (string)answer[field] != (string)first[field]))
                        throw new InvalidDataException("Questionnaire metadata changes between answers.");
                    foreach (string timestamp in new[] { "started_utc", "answered_utc", "submitted_utc" })
                        if (!DateTimeOffset.TryParse((string)answer[timestamp], CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                            throw new InvalidDataException("Questionnaire is missing a valid save or answer timestamp.");
                    string itemId = (string)answer["question_id"];
                    StudyQuestionnaireQuestion comparativeQuestion = currentComparative
                        ? comparativeQuestions.Single(question => question.Id == itemId) : null;
                    string expectedCategory = comparativeQuestion?.Category ?? QuestionnaireCategory(itemId, comparative, soas, trustControl);
                    if ((string)answer["question_category"] != expectedCategory || string.IsNullOrWhiteSpace((string)answer["question_text"]))
                        throw new InvalidDataException("Questionnaire item category or text does not match its version.");
                    if (!comparative)
                    {
                        bool percentage = trustControl && expectedCategory == "Trust";
                        bool workload = nasaTlx && expectedCategory == "NASA-TLX";
                        if ((string)answer["response_type"] != (percentage ? "percentage_10" : workload ? "nasa_tlx_5" : "likert_7") ||
                            !int.TryParse((string)answer["rating"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int rating) ||
                            (percentage || workload ? rating < 0 || rating > 100 || rating % (workload ? 5 : 10) != 0 : rating < 1 || rating > 7))
                            throw new InvalidDataException(percentage
                                ? "Trust rating must be an answered percentage from 0 to 100 in steps of 10."
                                : workload ? "NASA-TLX rating must be an answered value from 0 to 100 in steps of 5."
                                : "Questionnaire rating must be an answered value from 1 to 7.");
                        if (trustControl)
                        {
                            bool reverse = itemId == "T9" || itemId == "T11" || itemId == "T14" || itemId == "PC3";
                            int scored = reverse ? (percentage ? 100 : 8) - rating : rating;
                            string reverseText = (string)answer["reverse_scored"];
                            bool reverseValid = bool.TryParse(reverseText, out bool savedReverse)
                                ? savedReverse == reverse : reverseText == (reverse ? "1" : "0");
                            if (!reverseValid ||
                                !int.TryParse((string)answer["scored_rating"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int savedScore) || savedScore != scored ||
                                (string)answer["condition_id"] != ((char)('A' + Array.IndexOf(conditions, condition))).ToString())
                                throw new InvalidDataException("Questionnaire reverse score or condition ID does not match its raw answer and condition.");
                            // Recompute from original ratings rather than trusting saved score columns.
                            answer["reverse_scored"] = reverse;
                            answer["scored_rating"] = scored;
                        }
                    }
                    else if (writtenComparative || !currentComparative && itemId == "Q5")
                    {
                        string writtenAnswer = (string)answer["free_text"];
                        if ((string)answer["response_type"] != "free_text" || (writtenComparative
                            ? !StudyQuestionnaireData.IsValidComparativeText(writtenAnswer) : string.IsNullOrWhiteSpace(writtenAnswer)))
                            throw new InvalidDataException("The final written answer for " + itemId + " is missing or invalid.");
                        if (writtenComparative) answer["question_text_zh"] = comparativeQuestion.ChineseText;
                    }
                    else if ((string)answer["response_type"] != "single_choice" || !conditions.Contains((string)answer["selected_condition"]))
                        throw new InvalidDataException("The final comparison is missing a valid choice.");
                }
                string key = new JArray(sessionId, version, type, condition, (string)first["run"]).ToString(Formatting.None);
                var form = new JObject();
                foreach (string field in metadata) form[field] = first[field].DeepClone();
                form["mode"] = "experiment";
                form["source_file"] = relative;
                form["answers"] = new JArray(expected.Select(id => answers.Single(answer => (string)answer["question_id"] == id).DeepClone()));
                form["scale_family"] = comparative ? "comparative" : soas ? "SoAS" : nasaTlx ? "TrustControlTlx" : trustControl ? "TrustControl" : "HDI";
                form["instrument_status"] = currentComparative || nasaTlx && !comparative ? "current" : "historical";
                if (trustControl && !comparative)
                {
                    var means = new JObject();
                    foreach (string category in nasaTlx ? new[] { "Trust", "Perceived Control", "NASA-TLX" } : new[] { "Trust", "Perceived Control" })
                    {
                        JObject[] items = answers.OfType<JObject>().Where(answer => (string)answer["question_category"] == category).ToArray();
                        double mean = items.Average(answer => (double)answer["scored_rating"]);
                        foreach (JObject answer in items)
                        {
                            if (!double.TryParse((string)answer["subscale_mean"], NumberStyles.Float, CultureInfo.InvariantCulture, out double savedMean) ||
                                double.IsNaN(savedMean) || double.IsInfinity(savedMean) || Math.Abs(savedMean - mean) > 0.000001)
                                throw new InvalidDataException("Questionnaire subscale mean does not match its scored answers.");
                        }
                        means[category] = mean;
                    }
                    form["condition_id"] = first["condition_id"].DeepClone();
                    form["subscale_means"] = means;
                }
                if (soas)
                    form["subscale_means"] = new JObject
                    {
                        ["SoPA"] = answers.Where(answer => (string)answer["question_category"] == "SoPA").Average(answer => (double)answer["rating"]),
                        ["SoNA"] = answers.Where(answer => (string)answer["question_category"] == "SoNA").Average(answer => (double)answer["rating"])
                    };
                if (!seenForms.Add(key)) throw new InvalidDataException("A questionnaire for this session, condition and run is already included.");
                result.Add(form);
            }
            catch (Exception exception)
            {
                warnings.Add(new JObject { ["source_file"] = relative, ["session_id"] = inferredSession,
                    ["mode"] = "experiment", ["message"] = exception.Message });
            }
        }
        return result;
    }

    static string QuestionnaireCategory(string id, bool comparative, bool soas, bool trustControl)
    {
        if (comparative)
            return id == "Q1" ? "Comparative Control" : id == "Q2" ? "Comparative Trust" :
                id == "Q3" ? "Comparative Naturalness" : id == "Q4" ? "Comparative Preference" : "Comparative Comments";
        if (soas)
            return new[] { "SoAS01", "SoAS04", "SoAS08", "SoAS09", "SoAS12", "SoAS13" }.Contains(id) ? "SoPA" : "SoNA";
        if (trustControl)
            return id.StartsWith("TLX_", StringComparison.Ordinal) ? "NASA-TLX" :
                id.StartsWith("PC", StringComparison.Ordinal) ? "Perceived Control" : "Trust";
        return id[0] == 'T' ? "Trust" : id[0] == 'C' ? "Collaboration" :
            id[0] == 'P' ? "Perceived Control" : "Feedback and Interaction Experience";
    }

    static string NormalizeMode(string mode)
    {
        if (string.Equals(mode, "debug", StringComparison.OrdinalIgnoreCase)) return "debug";
        if (string.Equals(mode, "experiment", StringComparison.OrdinalIgnoreCase)) return "experiment";
        throw new ArgumentException("Dashboard mode must be debug or experiment.", nameof(mode));
    }

    static string ModeFolder(string mode) => NormalizeMode(mode) == "debug" ? "Debug" : "Experiment";

    static string ValidateSessionId(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id == "." || id == ".." || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            id.IndexOf('/') >= 0 || id.IndexOf('\\') >= 0)
            throw new ArgumentException("A session ID must be a filename, without path separators.", nameof(id));
        return id;
    }

    static string CachePath(string root, string mode, string id) =>
        Path.Combine(root, "Analysis", ".cache", ModeFolder(mode), ValidateSessionId(id) + ".json");

    static string TrialKey(string condition, string run, string command) => new JArray(condition, run, command).ToString(Formatting.None);
    static string CacheTrialKey(JObject trial) => string.IsNullOrEmpty((string)trial["trial_uid"])
        ? TrialKey((string)trial["condition"], (string)trial["run"], (string)trial["command"]) : "uid:" + (string)trial["trial_uid"];
    static string EventKey(string eventId, string time) => (eventId ?? string.Empty) + "\n" + (time ?? string.Empty);

    sealed class CachedEvent
    {
        public string group, uid;
        public JObject item;
    }

    // A reset is another attempt, not another view of the same complete event list. Current rows join by a unique
    // trial_uid; legacy cache groups are sliced only when their UTC recording window can identify the attempt.
    static void AttachTrialEvidence(List<JObject> rows, JObject cached)
    {
        var events = new List<CachedEvent>();
        if (cached != null)
            foreach (JObject trial in (JArray)cached["trials"])
                foreach (JObject item in (JArray)trial["events"])
                    events.Add(new CachedEvent
                    {
                        group = TrialKey((string)trial["condition"], (string)trial["run"], (string)trial["command"]),
                        uid = (string)item["trial_uid"] ?? (string)trial["trial_uid"] ?? string.Empty, item = item
                    });
        foreach (JObject row in rows)
        {
            string group = TrialKey((string)row["condition"], (string)row["run"], (string)row["command"]);
            string uid = (string)row["trial_uid"] ?? string.Empty;
            var notes = new JArray();
            string association = "unavailable";
            IEnumerable<CachedEvent> selected = Enumerable.Empty<CachedEvent>();
            bool duplicateUid = uid.Length > 0 && rows.Count(other => (string)other["trial_uid"] == uid) > 1;
            if (duplicateUid)
                notes.Add("duplicate_trial_uid");
            else if (uid.Length > 0 && events.Any(item => item.uid == uid))
            {
                selected = events.Where(item => item.uid == uid && item.group == group);
                association = "trial_uid";
            }
            else if (TryUtc((string)row["started_utc"], out DateTimeOffset start))
            {
                JObject[] siblings = rows.Where(other => TrialKey((string)other["condition"], (string)other["run"],
                    (string)other["command"]) == group).ToArray();
                bool ambiguous = siblings.Count(other => TryUtc((string)other["started_utc"], out DateTimeOffset time) && time == start) > 1;
                if (ambiguous)
                    notes.Add("ambiguous_legacy_attempt_window");
                else if (double.TryParse((string)row["seconds"], NumberStyles.Float, CultureInfo.InvariantCulture, out double duration) &&
                    !double.IsNaN(duration) && !double.IsInfinity(duration) && duration >= 0 && duration <= 315576000)
                {
                    DateTimeOffset end = start.AddSeconds(duration).AddMilliseconds(20);
                    DateTimeOffset? next = siblings.Select(other => TryUtc((string)other["started_utc"], out DateTimeOffset time)
                        ? (DateTimeOffset?)time : null).Where(time => time.HasValue && time.Value > start).OrderBy(time => time).FirstOrDefault();
                    selected = events.Where(item => item.group == group && item.uid.Length == 0 &&
                        TryUtc((string)item.item["time_utc"], out DateTimeOffset time) && time >= start && time <= end &&
                        (!next.HasValue || time < next.Value));
                    association = "legacy_utc_window";
                    notes.Add("legacy_cache_is_selected_evidence_not_a_complete_transcript");
                }
                else notes.Add("legacy_attempt_duration_unavailable");
            }
            else notes.Add("legacy_attempt_start_unavailable");
            var matched = new JArray(selected.GroupBy(item => EventKey((string)item.item["event_id"], (string)item.item["time_utc"]))
                .Select(items => items.First().item.DeepClone()));
            row["events"] = matched;
            var trace = new JObject { ["event_association"] = association, ["notes"] = notes };
            row["trace_metadata"] = trace;
            row["user_inputs"] = ReadTraceArray(row, "user_inputs_json", "inputs_source", trace,
                () => LegacyInputs(matched));
            row["selection_history"] = ReadTraceArray(row, "selection_history_json", "selections_source", trace,
                () => LegacySelections(matched));
            row["task_instruction_display"] = (string)row["task_instruction"] ?? (string)row["instruction"] ?? string.Empty;
        }
    }

    static JArray ReadTraceArray(JObject row, string field, string sourceField, JObject trace, Func<JArray> fallback)
    {
        string raw = (string)row[field];
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                JArray parsed;
                using (var text = new StringReader(raw))
                using (var json = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None }) parsed = JArray.Load(json);
                if (parsed.Any(item => !(item is JObject))) throw new InvalidDataException("Trace entries must be objects.");
                trace[sourceField] = parsed.Count == 0 ? "commands_csv_empty" : "commands_csv";
                return parsed;
            }
            catch (Exception exception)
            {
                ((JArray)trace["notes"]).Add("invalid_" + field + ": " + exception.Message);
            }
        }
        JArray recovered = fallback();
        trace[sourceField] = recovered.Count > 0 ? "legacy_cache" : "unavailable";
        return recovered;
    }

    static bool TryUtc(string value, out DateTimeOffset result) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out result);

    static JArray LegacyInputs(JArray events)
    {
        var result = new JArray();
        var byId = new Dictionary<string, JObject>(StringComparer.Ordinal);
        var canonical = events.OfType<JObject>().Where(item => (string)item["event"] == "user_input").ToArray();
        foreach (JObject item in canonical.Length > 0 ? canonical : events.OfType<JObject>().Where(item => (string)item["event"] == "command"))
        {
            JObject input = (string)item["event"] == "user_input" ? ParseObject((string)item["detail"]) : null;
            if (input == null)
                input = new JObject
                {
                    ["text"] = !string.IsNullOrEmpty((string)item["utterance"]) ? (string)item["utterance"] : (string)item["detail"] ?? string.Empty,
                    ["source"] = "legacy command event", ["disposition"] = "legacy-recorded", ["spoken"] = null,
                    ["text_origin"] = "legacy_log_text_may_include_source_prefix"
                };
            if (input["input_id"] == null) input["input_id"] = input["id"] ?? "legacy-event-" + (string)item["event_id"];
            if (input["time_utc"] == null) input["time_utc"] = item["time_utc"];
            if (input["trial_elapsed_s"] == null) input["trial_elapsed_s"] = item["trial_elapsed_s"];
            string receivedUid = (string)item["trial_uid"];
            string originUid = (string)input["trial_trace_id"];
            if (!string.IsNullOrEmpty(receivedUid))
            {
                if (input["received_trial_trace_id"] == null) input["received_trial_trace_id"] = receivedUid;
                if (!string.IsNullOrEmpty(originUid) && originUid != receivedUid)
                {
                    input["late_from_other_trial"] = true;
                    input["phase"] = "late_arrival";
                }
            }
            string id = (string)input["input_id"];
            if (!string.IsNullOrEmpty(id) && byId.TryGetValue(id, out JObject existing))
            {
                if (input["disposition"] != null) existing["disposition"] = input["disposition"].DeepClone();
                continue;
            }
            result.Add(input);
            if (!string.IsNullOrEmpty(id)) byId.Add(id, input);
        }
        foreach (JObject update in events.OfType<JObject>().Where(item => (string)item["event"] == "input_disposition"))
        {
            JObject change = ParseObject((string)update["detail"]);
            if (change == null) continue;
            string id = (string)change["input_id"] ?? (string)change["id"] ?? (string)update["input_id"];
            JObject input = result.OfType<JObject>().FirstOrDefault(item => (string)item["input_id"] == id);
            if (input != null && change["disposition"] != null) input["disposition"] = change["disposition"].DeepClone();
        }
        return result;
    }

    static JArray LegacySelections(JArray events)
    {
        var result = new JArray();
        foreach (JObject item in events.OfType<JObject>().Where(item => new[]
            { "selection_trace", "task_started", "initial_selection", "corrected", "task_completed", "cannot_execute", "task_failed" }.Contains((string)item["event"])))
        {
            JObject selection = (string)item["event"] == "selection_trace" ? ParseObject((string)item["detail"]) : null;
            if (selection == null)
            {
                bool execution = (string)item["event"] == "task_started" || (string)item["event"] == "initial_selection";
                selection = new JObject { ["event"] = item["event"], ["detail"] = item["detail"],
                    ["role"] = execution ? "task" : "legacy-observation", ["executed"] = execution,
                    ["how"] = "legacy cached event; missing context is not reconstructed" };
                if (execution)
                {
                    selection["source_name"] = item["source_name"] ?? string.Empty;
                    selection["destination_name"] = item["destination_name"] ?? string.Empty;
                }
                foreach (string field in TimelineContextFields.Where(field => field.StartsWith("model_", StringComparison.Ordinal) ||
                    field.StartsWith("ray_", StringComparison.Ordinal) || field.StartsWith("selection_region", StringComparison.Ordinal)))
                    if (item[field] != null) selection[field] = item[field].DeepClone();
            }
            if (selection["time_utc"] == null) selection["time_utc"] = item["time_utc"];
            if (selection["trial_elapsed_s"] == null) selection["trial_elapsed_s"] = item["trial_elapsed_s"];
            if (selection["input_id"] == null) selection["input_id"] = item["input_id"] ?? string.Empty;
            result.Add(selection);
        }
        return result;
    }

    static JObject ParseObject(string value)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            using (var text = new StringReader(value))
            using (var json = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None }) return JObject.Load(json);
        }
        catch (JsonException) { return null; }
    }

    static JObject ReadCache(string path, string mode, string id)
    {
        JObject value;
        using (var stream = OpenShared(path))
        using (var reader = new StreamReader(stream, Encoding.UTF8, true))
        using (var json = new JsonTextReader(reader) { DateParseHandling = DateParseHandling.None })
            value = JObject.Load(json);
        if (((int?)value["version"] != 1 && (int?)value["version"] != 2) || (string)value["mode"] != mode || (string)value["session_id"] != id || !(value["trials"] is JArray))
            throw new InvalidDataException("Invalid dashboard timeline cache: " + Path.GetFileName(path));
        foreach (JToken trial in (JArray)value["trials"])
            if (!(trial is JObject) || !(trial["events"] is JArray) || trial["condition"] == null || trial["run"] == null || trial["command"] == null)
                throw new InvalidDataException("Invalid task in the dashboard timeline cache.");
        return value;
    }

    static FileStream OpenShared(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    static string ValidateTemplate(string template)
    {
        if (template == null || template.IndexOf(Placeholder, StringComparison.Ordinal) < 0 ||
            template.IndexOf(Placeholder, StringComparison.Ordinal) != template.LastIndexOf(Placeholder, StringComparison.Ordinal))
            throw new ArgumentException("The dashboard template must contain exactly one data placeholder.", nameof(template));
        return template;
    }

    static void AtomicWrite(string destination, string contents)
    {
        string directory = Path.GetDirectoryName(destination);
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, ".dashboard-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(contents);
                writer.Flush();
                stream.Flush(true);
            }
            if (File.Exists(destination))
                File.Replace(temporary, destination, null);
            else
                File.Move(temporary, destination);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    sealed class CsvRecord
    {
        public readonly string[] Fields;
        public readonly int StartLine;
        public CsvRecord(List<string> fields, int line) { Fields = fields.ToArray(); StartLine = line; }
    }

    static IEnumerable<CsvRecord> ReadCsv(TextReader reader)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        bool quoted = false, closedQuote = false, started = false;
        int line = 1, recordLine = 1, next;
        while ((next = reader.Read()) != -1)
        {
            char c = (char)next;
            if (quoted)
            {
                if (c == '"')
                {
                    if (reader.Peek() == '"') { reader.Read(); field.Append('"'); }
                    else { quoted = false; closedQuote = true; }
                }
                else
                {
                    field.Append(c);
                    if (c == '\r') { if (reader.Peek() == '\n') field.Append((char)reader.Read()); line++; }
                    else if (c == '\n') line++;
                }
                continue;
            }
            if (c == ',')
            {
                fields.Add(field.ToString()); field.Clear(); closedQuote = false; started = true;
            }
            else if (c == '\r' || c == '\n')
            {
                if (c == '\r' && reader.Peek() == '\n') reader.Read();
                if (started || fields.Count > 0 || field.Length > 0)
                {
                    fields.Add(field.ToString());
                    yield return new CsvRecord(fields, recordLine);
                }
                fields.Clear(); field.Clear(); closedQuote = false; started = false;
                recordLine = ++line;
            }
            else if (c == '"' && field.Length == 0 && !closedQuote)
            {
                quoted = true; started = true;
            }
            else
            {
                if (closedQuote || c == '"') throw new InvalidDataException("Invalid quote in CSV at line " + line);
                field.Append(c); started = true;
            }
        }
        if (quoted) throw new InvalidDataException("Unterminated quoted CSV field at line " + line);
        if (started || fields.Count > 0 || field.Length > 0)
        {
            fields.Add(field.ToString());
            yield return new CsvRecord(fields, recordLine);
        }
    }
}
