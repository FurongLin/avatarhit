using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

string root = Path.GetFullPath(args[0]);
string output = Path.GetFullPath(args[1]);
var paths = XDocument.Load(Path.Combine(root, "Assembly-CSharp.csproj")).Descendants("HintPath")
    .Select(x => Path.GetFullPath(x.Value, root)).Where(File.Exists)
    .ToDictionary(x => Path.GetFileNameWithoutExtension(x), x => x, StringComparer.OrdinalIgnoreCase);
foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "Temp/bin/Debug"), "*.dll"))
    paths[Path.GetFileNameWithoutExtension(path)] = path;
AssemblyLoadContext.Default.Resolving += (_, name) => name.Name != null && paths.TryGetValue(name.Name, out string? path)
    ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
string assemblyPath = Path.Combine(root, "Temp/bin/Debug/Assembly-CSharp.dll");
Type vision = AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath).GetType("SceneVision", true)!;
const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
Regex boxNumber = (Regex)vision.GetField("BoxNumberInText", flags)!.GetValue(null)!;
MethodInfo explicitDestination = vision.GetMethod("TryExplicitCorrectionDestination", flags)!;
MethodInfo sourceLocation = vision.GetMethod("BoxNumberIsSourceLocation", flags)!;
var tests = new List<object>();
int passed = 0, failed = 0;
void Check(string name, string input, string expected, bool applySourceGuard)
{
    object?[] explicitArgs = { input, null };
    bool explicitBox = (bool)explicitDestination.Invoke(null, explicitArgs)!;
    bool source = (bool)sourceLocation.Invoke(null, new object[] { input })!;
    string parsed = explicitBox ? (string)explicitArgs[1]! : input;
    Match match = boxNumber.Match(parsed);
    string actual = applySourceGuard && !explicitBox && source ? "blocked-source-location" :
        match.Success ? match.Groups["n"].Value : "no-number";
    bool ok = actual == expected;
    if (ok) passed++; else failed++;
    tests.Add(new { name, input, explicitBox, sourceLocation = source, matchedText = match.Value, expected, actual, passed = ok });
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}: {actual}");
}
string combined = "Original transfer command: Put the pink bear into the box for...\nClarification conversation:" +
    "\nRobot question: Is this the destination (box 1)?\nUser clarification: No, I mean the box four.";
Check("Old combined history reproduces robot-question box 1", combined, "1", false);
Check("Latest raw user clarification resolves box four", "No, I mean the box four.", "four", true);
Check("Explicit numeric latest user destination", "No, into box 4.", "4", true);
Check("Front-of-box source relation does not pin destination", "Take the bear in front of box four.", "blocked-source-location", true);
Check("Next-to-box source relation does not pin destination", "Take the bear next to box four.", "blocked-source-location", true);
Check("Explicit destination survives a separate source reference", "Take the bear in front of box four into box five.", "five", true);
string sourceCode = File.ReadAllText(Path.Combine(root, "Assets/script/SceneVision.cs"));
var report = new {
    checkedAtUtc = DateTime.UtcNow,
    mode = "Reflection against production regex and static parsing methods, plus read-only review of FindObject/PinExplicitDestination call site. No Unity scene or physics test.",
    assemblySha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assemblyPath))).ToLowerInvariant(),
    sceneVisionSourceSha256 = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sourceCode))).ToLowerInvariant(),
    codeReview = new {
        latestUserWordsCapturedAfterTrim = sourceCode.Contains("userCommand = userCommand.Trim();\n        string latestUserWords = userCommand;") || sourceCode.Contains("userCommand = userCommand.Trim();\r\n        string latestUserWords = userCommand;"),
        pinUsesLatestRawWords = sourceCode.Contains("PinExplicitDestination(latestUserWords);"),
        pinGuardsSourceLocation = sourceCode.Contains("(!explicitDestination && BoxNumberIsSourceLocation(command))"),
        result = "The latest user's raw words are retained before history concatenation. Pinning reads only those words; source-location box references remain excluded unless a separate explicit destination is present."
    },
    passed, failed, tests
};
File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Environment.ExitCode = failed == 0 ? 0 : 1;
