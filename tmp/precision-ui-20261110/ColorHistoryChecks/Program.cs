using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

string project = Path.GetFullPath(args[0]);
string output = Path.GetFullPath(args[1]);
var paths = XDocument.Load(Path.Combine(project, "Assembly-CSharp.csproj"))
    .Descendants("HintPath").Select(x => Path.GetFullPath(x.Value, project))
    .Where(File.Exists).ToDictionary(x => Path.GetFileNameWithoutExtension(x), x => x, StringComparer.OrdinalIgnoreCase);
foreach (string path in Directory.EnumerateFiles(Path.Combine(project, "Temp", "bin", "Debug"), "*.dll"))
    paths[Path.GetFileNameWithoutExtension(path)] = path;
AssemblyLoadContext.Default.Resolving += (_, name) => name.Name != null && paths.TryGetValue(name.Name, out string? path)
    ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
string assemblyPath = Path.Combine(project, "Temp/bin/Debug/Assembly-CSharp.dll");
Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);
Type vision = assembly.GetType("SceneVision", true)!;
const BindingFlags statics = BindingFlags.NonPublic | BindingFlags.Static;
const BindingFlags fields = BindingFlags.NonPublic | BindingFlags.Instance;
MethodInfo colorMatch = vision.GetMethod("ColorMatchesWord", statics)!;
MethodInfo colorWord = vision.GetMethod("LastTargetColor", statics)!;
Type colorType = colorMatch.GetParameters()[0].ParameterType;
var results = new List<object>();
int passed = 0, failed = 0;
void Check(string name, Func<bool> run)
{
    try
    {
        bool ok = run();
        if (ok) passed++; else failed++;
        results.Add(new { name, passed = ok });
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}");
    }
    catch (Exception ex)
    {
        failed++;
        results.Add(new { name, passed = false, error = ex.GetBaseException().ToString() });
        Console.WriteLine($"ERROR {name}: {ex.GetBaseException().Message}");
    }
}
bool Matches(string hex, string word)
{
    float r = Convert.ToInt32(hex.Substring(0, 2), 16) / 255f;
    float g = Convert.ToInt32(hex.Substring(2, 2), 16) / 255f;
    float b = Convert.ToInt32(hex.Substring(4, 2), 16) / 255f;
    object color = Activator.CreateInstance(colorType, r, g, b, 1f)!;
    return (bool)colorMatch.Invoke(null, new[] { color, word })!;
}
string Last(string words) => (string)colorWord.Invoke(null, new object[] { words })!;
foreach ((string hex, string word) in new[] {
    ("E8B4C8", "pink"), ("FF86B0", "pink"), ("F0D9A8", "cream"), ("F0D9A8", "white"),
    ("B5733E", "brown"), ("9C6B3C", "brown"), ("FFFFFF", "white"), ("222222", "black"),
    ("808080", "gray"), ("D83838", "red"), ("F5A623", "orange"), ("FFD43B", "yellow"),
    ("409940", "green"), ("3377DD", "blue"), ("A050C0", "purple") })
    Check($"Material #{hex} matches {word}", () => Matches(hex, word));
foreach (string hex in new[] { "F0D9A8", "B5733E", "9C6B3C", "FFFFFF", "222222" })
    Check($"Material #{hex} is not pink", () => !Matches(hex, "pink"));
Check("Pink material is not brown", () => !Matches("E8B4C8", "brown"));
Check("Cream material is not brown", () => !Matches("F0D9A8", "brown"));
Check("Latest explicit color replaces previous", () => Last("pink bear; actually the brown one") == "brown");
Check("Description without another color retains pink", () => Last("pink bear; another bear") == "pink");
Check("Negated color does not replace requested brown", () => Last("brown bear; not pink") == "brown");
Check("Missing color is unknown", () => Last("another bear in front") == "");
Check("Negated-only color is unknown", () => Last("not the pink one") == "");

Check("Correction dialogue grows once per unique correction and resets", () =>
{
    object instance = RuntimeHelpers.GetUninitializedObject(vision);
    FieldInfo Field(string name) => vision.GetField(name, fields)!;
    void Set(string name, object? value) => Field(name).SetValue(instance, value);
    object? Get(string name) => Field(name).GetValue(instance);
    foreach (string name in new[] { "conversation", "taskConversation", "correctionBaseConversation", "correctionInstructions", "correctionRejectedSources" })
        Set(name, Activator.CreateInstance(Field(name).FieldType));
    Set("taskHistory", "BASE_TASK_HISTORY");
    Set("taskCommand", "Put the pink bear into box four.");
    Set("objectLabel", "pink bear");
    Set("destinationLabel", "box four");
    MethodInfo begin = vision.GetMethod("BeginCorrectionConversation", fields)!;
    var instructions = (IList)Get("correctionInstructions")!;
    for (int i = 0; i < 5; i++)
    {
        string reply = "UNIQUE_CORRECTION_" + i;
        instructions.Add(reply);
        begin.Invoke(instance, new object[] { reply });
        string history = (string)Get("clarificationHistory")!;
        if (history.Split("BASE_TASK_HISTORY").Length != 2) return false;
        for (int j = 0; j <= i; j++)
            if (history.Split("UNIQUE_CORRECTION_" + j).Length != 2) return false;
        if ((string)Get("correctionBaseHistory")! != "BASE_TASK_HISTORY") return false;
        // This is the task-history handoff done after a successful correction, not a duplicate of the method under test.
        Set("taskHistory", history);
        var task = (IList)Get("taskConversation")!;
        task.Clear();
        foreach (object message in (IList)Get("conversation")!) task.Add(message);
    }
    vision.GetMethod("ClearCorrectionEvidence", fields)!.Invoke(instance, null);
    return Get("correctionBaseHistory") == null && ((IList)Get("correctionBaseConversation")!).Count == 0 && instructions.Count == 0;
});
Directory.CreateDirectory(Path.GetDirectoryName(output)!);
File.WriteAllText(output, JsonSerializer.Serialize(new {
    executedAtUtc = DateTime.UtcNow.ToString("O"), mode = "reflection against production assembly; pure colour/history checks",
    assemblyPath, assemblySha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assemblyPath))).ToLowerInvariant(),
    passed, failed, tests = results,
    limits = "Does not instantiate scene renderers or verify textured-material handling, VLM output or VR UI."
}, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"RESULT: {passed} passed, {failed} failed.");
Environment.ExitCode = failed == 0 ? 0 : 1;
