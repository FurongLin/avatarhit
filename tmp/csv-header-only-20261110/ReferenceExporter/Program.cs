using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using System.Xml.Linq;

string root = Path.GetFullPath(args[0]);
var paths = XDocument.Load(Path.Combine(root, "Assembly-CSharp.csproj")).Descendants("HintPath")
    .Select(x => Path.GetFullPath(x.Value, root)).Where(File.Exists)
    .ToDictionary(x => Path.GetFileNameWithoutExtension(x), x => x, StringComparer.OrdinalIgnoreCase);
foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "Temp/bin/Debug"), "*.dll"))
    paths[Path.GetFileNameWithoutExtension(path)] = path;
AssemblyLoadContext.Default.Resolving += (_, name) => name.Name != null && paths.TryGetValue(name.Name, out string? path)
    ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
Type study = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(root, "Temp/bin/Debug/Assembly-CSharp.dll"))
    .GetType("UserStudy", true)!;
string source = File.ReadAllText(Path.Combine(root, "Assets/script/UserStudy.cs"));
string Header(string name)
{
    string declaration = Regex.Match(source, @"string " + name + @" = ([\s\S]*?);").Groups[1].Value;
    return string.Concat(Regex.Matches(declaration, "\"([^\"]*)\"").Select(m => m.Groups[1].Value));
}
string folder = Path.Combine(root, "ExperimentData");
string eventHeader = Header("eventHeader"), trialHeader = Header("trialHeader");
foreach (string fileType in new[] { "events", "commands" })
    foreach (string path in Directory.EnumerateFiles(folder, "*_" + fileType + ".csv"))
    {
        using var reader = new StreamReader(path);
        if (reader.ReadLine() != (fileType == "events" ? eventHeader : trialHeader))
            throw new Exception("Existing CSV schema differs: " + Path.GetFileName(path));
    }
study.GetMethod("WriteCsvHeaderReference", BindingFlags.Static | BindingFlags.NonPublic)!
    .Invoke(null, new object[] { folder, eventHeader, trialHeader });
Console.WriteLine("Generated shared header_translation.csv using the compiled production exporter.");
Console.WriteLine($"Existing English CSV headers match: events={eventHeader.Split(',').Length}, commands={trialHeader.Split(',').Length}.");
