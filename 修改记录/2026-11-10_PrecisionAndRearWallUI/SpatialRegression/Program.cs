using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

string project = Path.GetFullPath(args[0]), output = Path.GetFullPath(args[1]);
var paths = XDocument.Load(Path.Combine(project, "Assembly-CSharp.csproj"))
    .Descendants("HintPath").Select(x => Path.GetFullPath(x.Value, project)).Where(File.Exists)
    .ToDictionary(x => Path.GetFileNameWithoutExtension(x), x => x, StringComparer.OrdinalIgnoreCase);
foreach (string path in Directory.EnumerateFiles(Path.Combine(project, "Temp/bin/Debug"), "*.dll"))
    paths[Path.GetFileNameWithoutExtension(path)] = path;
AssemblyLoadContext.Default.Resolving += (_, name) => name.Name != null && paths.TryGetValue(name.Name, out string? path)
    ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
var results = new List<object>();
int passed = 0, failed = 0;
string assemblyPath = Path.Combine(project, "Temp/bin/Debug/Assembly-CSharp.dll");
void Check(string name, bool expected, Func<bool> run)
{
    try
    {
        bool actual = run(), ok = actual == expected;
        if (ok) passed++; else failed++;
        results.Add(new { name, expected, actual, passed = ok });
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}: {actual}");
    }
    catch (Exception ex)
    {
        failed++;
        results.Add(new { name, expected, passed = false, error = ex.ToString() });
        Console.WriteLine($"ERROR {name}: {ex.GetBaseException().Message}");
    }
}
try
{
    var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);
    Type vision = assembly.GetType("SceneVision", true)!;
    const BindingFlags statics = BindingFlags.Static | BindingFlags.NonPublic;
    const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
    MethodInfo parse = vision.GetMethod("TryDirectionWords", statics)!;
    MethodInfo spatial = vision.GetMethod("HasSpatialCorrection", statics)!;
    MethodInfo penalty = vision.GetMethod("CorrectionPreferencePenalty", statics)!;
    MethodInfo better = vision.GetMethod("BetterCorrectionEstimate", statics)!;
    MethodInfo lastColor = vision.GetMethod("LastTargetColor", statics)!;
    bool Parse(string? words, string reference, string direction)
    {
        object?[] values = { words, null, null };
        return (bool)parse.Invoke(null, values)! && (string)values[1]! == reference && (string)values[2]! == direction;
    }
    bool Resolved(string? words)
    {
        object?[] values = { words, null, null };
        return (bool)parse.Invoke(null, values)!;
    }
    bool Spatial(string? words) => (bool)spatial.Invoke(null, new object?[] { words })!;
    int Penalty(bool category, int color, int direction, bool rejected) =>
        (int)penalty.Invoke(null, new object[] { category, color, direction, rejected })!;
    bool Better(bool category, int hits, float distance, bool bestCategory, int bestHits, float bestDistance) =>
        (bool)better.Invoke(null, new object[] { category, hits, distance, bestCategory, bestHits, bestDistance })!;
    string Color(string words) => (string)lastColor.Invoke(null, new object[] { words })!;

    foreach (var item in new (string Words, string Reference, string Direction)[]
    {
        ("another one in front of you", "robot", "front"),
        ("another one behind you", "robot", "back"),
        ("the one to the left of you", "robot", "left"),
        ("the one on the right of you", "robot", "right"),
        ("another one in front of it", "toy", "front"),
        ("another one behind it", "toy", "back"),
        ("the one left of it", "toy", "left"),
        ("the one right of it", "toy", "right"),
        ("the one in front of me", "user", "front"),
        ("the one behind me", "user", "back"),
        ("the one on my left", "user", "left"),
        ("the one on my right", "user", "right"),
        ("the one on your left", "robot", "left"),
        ("the one on your right", "robot", "right"),
        ("not in front of you, behind you", "robot", "back"),
        ("in front of you, no, behind you", "robot", "back"),
        ("except behind you, in front of you", "robot", "front"),
        ("on the left", "robot", "left")
    })
        Check("Parse " + item.Words, true, () => Parse(item.Words, item.Reference, item.Direction));
    foreach (string words in new[] { "in front of that bear", "in front of this bear", "left of box four", "on the left of box four",
        "not in front of you", "except behind you", "not on the left" })
    {
        Check("Unresolved direction remains with VLM: " + words, false, () => Resolved(words));
        Check("New unresolved direction blocks old relation: " + words, true, () => Spatial(words));
    }
    Check("Null direction is unresolved", false, () => Resolved(null));
    Check("Null has no spatial rewrite", false, () => Spatial(null));
    Check("Color-only refinement does not reset spatial relation", false, () => Spatial("the pink one"));
    Check("Between is a new spatial relation", true, () => Spatial("between the two bears"));
    Check("Next to is a new spatial relation", true, () => Spatial("next to the box"));
    Check("Negated brown is not a positive color", true, () => Color("not brown") == "");
    Check("Latest positive color follows negated old color", true, () => Color("not brown, pink") == "pink");

    Check("Category outranks color and side penalties", true, () => Penalty(true, 2, 1, true) < Penalty(false, 0, 0, false));
    Check("Correct color outweighs historical rejection", true, () => Penalty(true, 0, 0, true) < Penalty(true, 2, 0, false));
    Check("Correct color outweighs direction plus history", true, () => Penalty(true, 0, 1, true) < Penalty(true, 2, 0, false));
    Check("Correct side outweighs historical rejection", true, () => Penalty(true, 0, 0, true) < Penalty(true, 0, 1, false));
    Check("Historical rejection is below unknown color penalty", true, () => Penalty(true, 0, 0, true) < Penalty(true, 1, 0, false));
    Check("Known mismatch is worse than unknown color", true, () => Penalty(true, 1, 0, false) < Penalty(true, 2, 0, false));
    Check("Color score separates candidates before pixel tie-break", true, () => Penalty(true, 0, 0, false) < Penalty(true, 2, 0, false)
        && Better(true, 3, 0f, true, 0, 100000f));
    Check("Pixel votes break equal description before distance", true, () => Better(true, 3, 100000f, true, 1, 0f));
    Check("Distance cannot beat more pixel votes", false, () => Better(true, 1, 0f, true, 3, 100000f));
    Check("Distance breaks equal description and votes", true, () => Better(true, 1, 10f, true, 1, 100f));

    Type captured = vision.GetNestedType("CapturedView", BindingFlags.NonPublic)!;
    Type vector = AssemblyLoadContext.Default.LoadFromAssemblyPath(paths["UnityEngine.CoreModule"]).GetType("UnityEngine.Vector3", true)!;
    MethodInfo matchDirection = captured.GetMethod("TryMatchDirection", BindingFlags.Public | BindingFlags.Instance)!;
    object Vector(float x, float y, float z) => Activator.CreateInstance(vector, x, y, z)!;
    object capture = Activator.CreateInstance(captured)!;
    void Set(string field, object value) => captured.GetField(field, fields)!.SetValue(capture, value);
    Set("hasDroneReference", true);
    Set("hasToyReference", true);
    Set("dronePosition", Vector(10, 2, 20));
    Set("droneForward", Vector(0, 0, -1));
    Set("droneRight", Vector(-1, 0, 0));
    Set("referenceToyPosition", Vector(3, 1, 10));
    Set("userPosition", Vector(0, 2, 0));
    Set("userForward", Vector(0, 0, 1));
    Set("userRight", Vector(1, 0, 0));
    bool Match(string reference, string direction, float x, float y, float z, bool expectedMatch)
    {
        object?[] values = { reference, direction, Vector(x, y, z), null };
        return (bool)matchDirection.Invoke(capture, values)! && (bool)values[3]! == expectedMatch;
    }
    bool HasReference(string reference, string direction)
    {
        object?[] values = { reference, direction, Vector(1, 0, 1), null };
        return (bool)matchDirection.Invoke(capture, values)!;
    }
    Check("Robot front uses captured -Z", true, () => Match("robot", "front", 10, 0, 19, true));
    Check("Robot behind rejected as front", true, () => Match("robot", "front", 10, 0, 21, false));
    Check("Robot back uses captured +Z", true, () => Match("robot", "back", 10, 0, 21, true));
    Check("Robot left is world +X while facing user", true, () => Match("robot", "left", 11, 0, 20, true));
    Check("Robot right is world -X while facing user", true, () => Match("robot", "right", 9, 0, 20, true));
    Check("Height is ignored for horizontal direction", true, () => Match("robot", "front", 10, 500, 19, true));
    Check("Near reference plane is not a definite side", true, () => Match("robot", "front", 10, 0, 19.98f, false));
    Check("Toy front uses toy's distinct position", true, () => Match("toy", "front", 3, 0, 9, true));
    Check("Toy back can simultaneously be robot front", true, () => Match("toy", "back", 3, 0, 11, true) && Match("robot", "front", 3, 0, 11, true));
    Check("Robot-front candidate need not be toy front", true, () => Match("toy", "front", 3, 0, 11, false));
    Check("Toy left translates drone axis to held position", true, () => Match("toy", "left", 4, 0, 10, true));
    Check("Toy right translates drone axis to held position", true, () => Match("toy", "right", 2, 0, 10, true));
    Check("User front uses camera/user +Z", true, () => Match("user", "front", 0, 0, 1, true));
    Check("User back uses camera/user -Z", true, () => Match("user", "back", 0, 0, -1, true));
    Check("User left uses camera/user -X", true, () => Match("user", "left", -1, 0, 0, true));
    Check("User right uses camera/user +X", true, () => Match("user", "right", 1, 0, 0, true));
    Set("hasToyReference", false);
    Check("Missing toy reference does not impose direction", false, () => HasReference("toy", "front"));
    Set("hasToyReference", true);
    Set("hasDroneReference", false);
    Check("Missing drone reference does not impose robot direction", false, () => HasReference("robot", "front"));
    Check("User reference remains available without drone", true, () => HasReference("user", "front"));
    Set("hasDroneReference", true);
    Set("droneForward", Vector(0, 0, 0));
    Check("Unresolved captured heading does not impose front", false, () => HasReference("robot", "front"));
}
catch (Exception ex)
{
    failed++;
    results.Add(new { name = "harness initialization", passed = false, error = ex.ToString() });
    Console.WriteLine(ex);
}
var report = new
{
    executedAtUtc = DateTime.UtcNow,
    mode = "Reflection against compiled production DLL; only managed struct fields set; no native Unity objects",
    assemblyPath,
    assemblySha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assemblyPath))).ToLowerInvariant(),
    passed, failed, tests = results,
    limitation = "No Unity scene physics, VLM inference, material-renderer/native-object or headset visual validation."
};
Directory.CreateDirectory(Path.GetDirectoryName(output)!);
File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"RESULT: {passed} passed, {failed} failed. {output}");
return failed == 0 ? 0 : 1;
