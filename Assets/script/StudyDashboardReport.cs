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
    static readonly HashSet<string> TimelineKinds = new HashSet<string>(StringComparer.Ordinal)
    {
        "command_start", "command", "initial_selection", "task_started", "corrected",
        "correction_too_late", "correction_unclear", "correction_failed", "cannot_execute",
        "task_failed", "task_completed", "command_done", "cancelled", "stopped"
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
            ["version"] = 1, ["mode"] = this.mode, ["session_id"] = sessionId,
            ["experiment_complete"] = false, ["trials"] = new JArray()
        };
        foreach (JObject trial in (JArray)cache["trials"])
        {
            string key = TrialKey((string)trial["condition"], (string)trial["run"], (string)trial["command"]);
            if (timeline.ContainsKey(key))
                throw new InvalidDataException("Duplicate task in the dashboard timeline cache.");
            timeline.Add(key, trial);
            foreach (JObject item in (JArray)trial["events"])
                eventIds.Add(EventKey((string)item["event_id"], (string)item["time_utc"]));
        }
    }

    // Called after the event CSV write. Non-timeline events return before parsing or allocating
    // any of the large toy_state_json field used by the ten-per-second state samples.
    public void RecordEvent(string kind, string csvRow)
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
            string key = TrialKey(fields[2], fields[3], fields[4]);
            if (!timeline.TryGetValue(key, out JObject trial))
            {
                trial = new JObject
                {
                    ["condition"] = fields[2], ["run"] = fields[3], ["command"] = fields[4],
                    ["events"] = new JArray()
                };
                timeline.Add(key, trial);
                ((JArray)cache["trials"]).Add(trial);
            }
            ((JArray)trial["events"]).Add(new JObject
            {
                ["event_id"] = fields[5], ["time_utc"] = fields[6], ["event"] = kind,
                ["detail"] = fields[9], ["trial_elapsed_s"] = fields[7]
            });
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
                var cachedTrials = new Dictionary<string, JArray>(StringComparer.Ordinal);
                if (cached != null)
                    foreach (JObject trial in (JArray)cached["trials"])
                        cachedTrials[TrialKey((string)trial["condition"], (string)trial["run"], (string)trial["command"])] = (JArray)trial["events"];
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
                        string key = TrialKey((string)row["condition"], (string)row["run"], (string)row["command"]);
                        row["events"] = cachedTrials.TryGetValue(key, out JArray events) ? events.DeepClone() : new JArray();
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
        return new JObject
        {
            ["sessions"] = sessions, ["trials"] = trials,
            ["review"] = new JObject
            {
                ["default_session"] = defaultSession.Length > 0 ? defaultSession : latestSession,
                ["default_mode"] = defaultSession.Length > 0 ? "experiment" : "debug",
                ["all_trials"] = trials.Count,
                ["generated_utc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                ["update_policy"] = "Updated by Unity after a task is saved; reload this same HTML to view the latest saved tasks.",
                ["mode_source"] = "Debug / Experiment log directories; historical files were split using event markers.",
                ["accuracy"] = "Blank correctness labels are unavailable, not zero. Correction events do not establish true selection error."
            }
        };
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
    static string EventKey(string eventId, string time) => (eventId ?? string.Empty) + "\n" + (time ?? string.Empty);

    static JObject ReadCache(string path, string mode, string id)
    {
        JObject value;
        using (var stream = OpenShared(path))
        using (var reader = new StreamReader(stream, Encoding.UTF8, true))
        using (var json = new JsonTextReader(reader) { DateParseHandling = DateParseHandling.None })
            value = JObject.Load(json);
        if ((int?)value["version"] != 1 || (string)value["mode"] != mode || (string)value["session_id"] != id || !(value["trials"] is JArray))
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
