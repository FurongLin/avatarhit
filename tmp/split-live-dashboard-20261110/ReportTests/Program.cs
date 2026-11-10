using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal static class Program
{
    private const string Session = "P01_20261110_180000_001";
    private const string Template = "<!doctype html><html><head><meta charset=\"utf-8\"></head><body><script id=\"dashboard-data\" type=\"application/json\">__DASHBOARD_DATA__</script><div>Offline dashboard</div></body></html>";
    private static readonly string[] Fields = ("participant,session_id,condition,run,command,started_utc,seconds,result,inputs,pointings,pointing_errors," +
        "mean_pointing_offset_deg,changes,clarifications,failures,cancels,stops,instruction,meant,moved,toy_correct,box_correct,planned_error," +
        "corrections,late_corrections,unclear_corrections,first_correction_s,initial_source_name,initial_destination_name,initial_toy_correct,initial_box_correct,initial_selection_error").Split(',');
    private static readonly List<string> Passed = new List<string>();
    private static string Work = string.Empty;
    private static string Fixture = string.Empty;

    private static int Main(string[] args)
    {
        Work = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../.."));
        Fixture = Path.Combine(Work, "fixtures", DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff") + "_" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(Fixture);
        try
        {
            Run();
            SaveReport(true, null);
            Console.WriteLine("PASS: " + Passed.Count + " checks; fixture=" + Fixture);
            return 0;
        }
        catch (Exception exception)
        {
            SaveReport(false, exception.ToString());
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static void Run()
    {
        string formalFolder = Path.Combine(Fixture, "Experiment"), debugFolder = Path.Combine(Fixture, "Debug");
        Directory.CreateDirectory(formalFolder);
        Directory.CreateDirectory(debugFolder);
        string formalPath = Path.Combine(formalFolder, Session + "_commands.csv");
        string debugPath = Path.Combine(debugFolder, Session + "_commands.csv");
        string[] first = Row(1), second = Row(2), debug = Row(1);
        string tricky = "Bear, \"quoted\" & </script><script>alert(1)</script>\u2028tail";
        Set(first, "instruction", tricky);
        Set(first, "initial_source_name", "Bear, \"quoted\"");
        Set(first, "corrections", "1");
        Set(second, "corrections", "2");
        Set(debug, "condition", "During (feedback)");
        Set(debug, "seconds", "3.50");

        var report = new StudyDashboardReport(Fixture, "experiment", Session, Template);
        using (var stream = new FileStream(formalPath, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(true)) { AutoFlush = true })
        {
            writer.WriteLine(string.Join(",", Fields));
            writer.WriteLine(Csv(first));
            report.RecordEvent("state_sample", "not valid csv\"" + new string('x', 1000000));
            report.RecordEvent("command_start", Event("command_start", "1", "1", "start"));
            string correction = Event("corrected", "2", "1", "pick \"the other\", please");
            report.RecordEvent("corrected", correction);
            report.RecordEvent("corrected", correction);
            report.Publish();
            JObject initial = ReadData();
            Check("Publish reads currently open AutoFlush CSV", Trials(initial).Count == 1);
            Check("UTF-8 BOM header does not become a participant key", Trials(initial)[0]! ["participant"]!.Value<string>() == "P01");
            Check("Quoted commas, quotes, script text and Unicode survive JSON round-trip", Trials(initial)[0]! ["instruction"]!.Value<string>() == tricky);
            Check("Blank accuracy remains blank", new[] { "initial_selection_error", "initial_toy_correct", "initial_box_correct", "toy_correct", "box_correct" }.All(k => Trials(initial)[0]![k]!.Value<string>() == ""));
            Check("Source path and CSV line identify the source record", Trials(initial)[0]! ["source_file"]!.Value<string>() == "Experiment/" + Session + "_commands.csv" && Trials(initial)[0]! ["csv_line"]!.Value<int>() == 2);
            JArray firstEvents = (JArray)Trials(initial)[0]!["events"]!;
            Check("State samples excluded and repeated event deduplicated", firstEvents.Count == 2 && firstEvents.All(e => e["event"]!.Value<string>() != "state_sample"));
            Check("Quoted event details survive parsing", firstEvents.Last!["detail"]!.Value<string>() == "pick \"the other\", please");
            string firstHtml = File.ReadAllText(HtmlPath(), Encoding.UTF8);
            Check("Template placeholder replaced once", !firstHtml.Contains("__DASHBOARD_DATA__") && firstHtml.Contains("Offline dashboard"));
            Check("Embedded script payload uses safe HTML escapes", firstHtml.IndexOf("\\u003c", StringComparison.OrdinalIgnoreCase) >= 0 && !firstHtml.Contains("<script>alert(1)</script>"));
            Check("Unicode line separator escaped", firstHtml.IndexOf("\\u2028", StringComparison.OrdinalIgnoreCase) >= 0 && !firstHtml.Contains('\u2028'));

            writer.WriteLine(Csv(second));
            report.RecordEvent("command_start", Event("command_start", "3", "2", "second trial"));
            report.Publish();
            JObject afterAppend = ReadData();
            Check("New saved trial appears in same HTML path", Trials(afterAppend).Count == 2 && Trials(afterAppend).Any(r => r["command"]!.Value<string>() == "2"));
            Check("First trial remains intact when second trial is appended", Trials(afterAppend)[0]!["events"]!.Count() == 2);
            report.Publish();
            Check("Repeated publishing does not duplicate trials", Trials(ReadData()).Count == 2);
        }

        File.WriteAllText(debugPath, string.Join(",", Fields) + "\r\n" + Csv(debug) + "\r\n", new UTF8Encoding(true));
        var debugReport = new StudyDashboardReport(Fixture, "debug", Session, Template);
        debugReport.RecordEvent("command_start", Event("command_start", "1", "1", "debug start", "During (feedback)"));
        debugReport.Publish();
        JObject mixed = ReadData();
        Check("Same session ID remains distinct across Debug and Experiment", Trials(mixed).Count == 3 && Trials(mixed).Count(r => r["mode"]!.Value<string>() == "experiment") == 2 && Trials(mixed).Count(r => r["mode"]!.Value<string>() == "debug") == 1);
        Check("Sessions preserve mode-specific CSV provenance", mixed["sessions"]!.Count() == 2 && mixed["sessions"]!.Any(s => s["command_file"]!.Value<string>()!.StartsWith("Debug/", StringComparison.Ordinal)) && mixed["sessions"]!.Any(s => s["command_file"]!.Value<string>()!.StartsWith("Experiment/", StringComparison.Ordinal)));
        Check("Debug event does not leak into formal timeline", Trials(mixed).Where(r => r["mode"]!.Value<string>() == "experiment").All(r => !r["events"]!.Any(e => e["detail"]!.Value<string>() == "debug start")));

        var reopened = new StudyDashboardReport(Fixture, "experiment", Session, Template);
        reopened.RecordEvent("corrected", Event("corrected", "2", "1", "pick \"the other\", please"));
        reopened.RecordEvent("command_done", Event("command_done", "4", "1", "done"));
        reopened.Publish();
        JObject reopenedData = ReadData();
        JToken firstFormal = Trials(reopenedData).Single(r => r["mode"]!.Value<string>() == "experiment" && r["command"]!.Value<string>() == "1");
        Check("Reopened exporter reloads cache without duplication", firstFormal["events"]!.Count() == 3);
        Check("Cached event timestamps preserve their exact CSV strings", firstFormal["events"]!.All(e => e["time_utc"]!.Type == JTokenType.String && e["time_utc"]!.Value<string>()!.EndsWith(".000Z", StringComparison.Ordinal)));
        Check("Cache lives under Analysis rather than data CSV folders", File.Exists(Path.Combine(Fixture, "Analysis", ".cache", "Experiment", Session + ".json")) && File.Exists(Path.Combine(Fixture, "Analysis", ".cache", "Debug", Session + ".json")));

        string intact = File.ReadAllText(HtmlPath(), Encoding.UTF8);
        bool invalidTemplateRejected = false;
        try { StudyDashboardReport.PublishFromDisk(Fixture, "No data placeholder"); }
        catch (Exception) { invalidTemplateRejected = true; }
        Check("Missing-placeholder template rejected with previous HTML preserved", invalidTemplateRejected && File.ReadAllText(HtmlPath(), Encoding.UTF8) == intact);

        string validCsv = File.ReadAllText(formalPath, Encoding.UTF8);
        File.WriteAllText(formalPath, string.Join(",", Fields) + "\r\n\"unterminated CSV", new UTF8Encoding(true));
        bool invalidCsvRejected = false;
        try { StudyDashboardReport.PublishFromDisk(Fixture, Template); }
        catch (Exception) { invalidCsvRejected = true; }
        Check("Malformed CSV cannot replace a valid existing report", invalidCsvRejected && File.ReadAllText(HtmlPath(), Encoding.UTF8) == intact);
        File.WriteAllText(formalPath, validCsv, new UTF8Encoding(true));

        File.WriteAllText(formalPath, string.Join(",", Fields) + "\r\n" + Csv(second) + "\r\n", new UTF8Encoding(true));
        StudyDashboardReport.PublishFromDisk(Fixture, Template);
        JObject authoritative = ReadData();
        Check("CSV remains authoritative when a row is removed", Trials(authoritative).Count == 2 && !Trials(authoritative).Any(r => r["mode"]!.Value<string>() == "experiment" && r["command"]!.Value<string>() == "1"));
        string saved = HtmlPath() + ".held";
        File.Move(HtmlPath(), saved);
        StudyDashboardReport.PublishFromDisk(Fixture, Template);
        Check("Missing HTML can be rebuilt from CSV and compact cache", File.Exists(HtmlPath()) && Trials(ReadData()).Count == 2);
        Check("No temporary files left after atomic writes", !Directory.EnumerateFiles(Path.Combine(Fixture, "Analysis"), "*.tmp", SearchOption.AllDirectories).Any());
        Check("Raw CSV schema still has exactly its original 32 fields", ReadFirstLine(formalPath).Split(',').SequenceEqual(Fields));
    }

    private static string[] Row(int number)
    {
        var values = new string[Fields.Length];
        for (int i = 0; i < values.Length; i++) values[i] = "";
        foreach (string field in new[] { "inputs", "pointings", "pointing_errors", "changes", "clarifications", "failures", "cancels", "stops", "corrections", "late_corrections", "unclear_corrections" }) Set(values, field, "0");
        Set(values, "participant", "P01"); Set(values, "session_id", Session); Set(values, "condition", "Post-hoc");
        Set(values, "run", "1"); Set(values, "command", number.ToString()); Set(values, "started_utc", "2026-11-10T18:00:0" + number + ".000Z");
        Set(values, "seconds", "12.25"); Set(values, "result", "completed");
        Set(values, "initial_source_name", "Bear"); Set(values, "initial_destination_name", "Box 1");
        return values;
    }
    private static string Event(string kind, string id, string command, string detail, string condition = "Post-hoc") =>
        Csv(new[] { "P01", Session, condition, "1", command, id, "2026-11-10T18:00:" + id.PadLeft(2, '0') + ".000Z", "1.25", kind, detail });
    private static void Set(string[] values, string field, string value) => values[Array.IndexOf(Fields, field)] = value;
    private static string Csv(IEnumerable<string> values) => string.Join(",", values.Select(value => value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value));
    private static string HtmlPath() => Path.Combine(Fixture, "Analysis", "condition_dashboard.html");
    private static JArray Trials(JObject data) => (JArray)data["trials"]!;
    private static JObject ReadData()
    {
        string html = File.ReadAllText(HtmlPath(), Encoding.UTF8);
        Match match = Regex.Match(html, "<script id=\"dashboard-data\" type=\"application/json\">(.*?)</script>", RegexOptions.Singleline);
        if (!match.Success) throw new InvalidDataException("Dashboard JSON script was not found.");
        using var text = new StringReader(match.Groups[1].Value);
        using var reader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None };
        return JObject.Load(reader);
    }
    private static string ReadFirstLine(string path) { using var reader = new StreamReader(path, Encoding.UTF8, true); return reader.ReadLine()!; }
    private static void Check(string name, bool condition)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + name);
        Passed.Add(name); Console.WriteLine("PASS: " + name);
    }
    private static void SaveReport(bool passed, string? error)
    {
        var result = new { passed, checkedUtc = DateTime.UtcNow.ToString("o"), fixture = Fixture, checks = Passed, count = Passed.Count, error, scope = "Pure production C# class linked into a .NET 9 console harness. No Unity/editor/headset runtime exercised." };
        File.WriteAllText(Path.Combine(Work, "report-exporter-tests.json"), JsonConvert.SerializeObject(result, Formatting.Indented), new UTF8Encoding(false));
    }
}
