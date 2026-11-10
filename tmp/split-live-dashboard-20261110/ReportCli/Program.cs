using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
if (args.Length < 2) throw new ArgumentException("Usage: ReportCli data-root template-path [data-json-output]");
string root = Path.GetFullPath(args[0]);
string template = File.ReadAllText(args[1]);
StudyDashboardReport.PublishFromDisk(root, template);
JObject data = StudyDashboardReport.BuildDataFromDisk(root);
if (args.Length > 2) File.WriteAllText(args[2], data.ToString(Formatting.Indented));
Console.WriteLine(new JObject {
    ["html"] = Path.Combine(root,"Analysis","condition_dashboard.html"),
    ["trials"] = ((JArray)data["trials"]).Count,
    ["debugTrials"] = data["trials"].Count(r => (string)r["mode"] == "debug"),
    ["experimentTrials"] = data["trials"].Count(r => (string)r["mode"] == "experiment"),
    ["defaultSession"] = data["review"]["default_session"]
}.ToString(Formatting.None));
