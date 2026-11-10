using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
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

var results = new List<object>();
int passed = 0, failed = 0;
string assemblyPath = Path.Combine(project, "Temp", "bin", "Debug", "Assembly-CSharp.dll");
void Check(string name, bool expected, Func<bool> run)
{
    try
    {
        bool actual = run();
        bool ok = actual == expected;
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
    Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);
    Type vision = assembly.GetType("SceneVision", true)!;
    const BindingFlags statics = BindingFlags.NonPublic | BindingFlags.Static;
    MethodInfo wantsBox = vision.GetMethod("CorrectionWantsBox", statics)!;
    MethodInfo better = vision.GetMethod("BetterCorrectionEstimate", statics)!;
    MethodInfo sourceLocation = vision.GetMethod("BoxNumberIsSourceLocation", statics)!;
    MethodInfo explicitDestination = vision.GetMethod("TryExplicitCorrectionDestination", statics)!;
    MethodInfo targetClause = vision.GetMethod("TargetToyClause", statics)!;
    Regex place = (Regex)vision.GetField("PlaceDeixis", statics)!.GetValue(null)!;
    Regex another = (Regex)vision.GetField("AnotherToy", statics)!.GetValue(null)!;
    bool Route(string words, bool namesToy = false, bool? previous = null, bool pointedBox = false, bool actualBox = false)
    {
        object?[] explicitArgs = { words, null };
        bool explicitBox = (bool)explicitDestination.Invoke(null, explicitArgs)!;
        bool source = (bool)sourceLocation.Invoke(null, new object[] { words })! && !explicitBox;
        return (bool)wantsBox.Invoke(null, new object?[] { words, source, actualBox, namesToy, another.IsMatch(words), previous, pointedBox })!;
    }
    bool Better(bool category, int hits, float distance, bool bestCategory, int bestHits, float bestDistance) =>
        (bool)better.Invoke(null, new object[] { category, hits, distance, bestCategory, bestHits, bestDistance })!;

    foreach (string words in new[] { "There's another one in front of you.", "There\u2019s another one in front of you.",
        "There is another one in front of you.", "There are two bears in front of it.", "There was another one.", "There were two bears." })
        Check("Existential is not a place: " + words, false, () => place.IsMatch(words));
    Check("Put it there retains destination routing", true, () => Route("Put it there.", previous: false));
    Check("Put it here retains destination routing", true, () => Route("Put it here.", previous: false));
    Check("Put this bear there retains destination routing", true, () => Route("Put this bear there.", namesToy: true, previous: false));
    Check("Put this one there retains destination routing", true, () => Route("Put this one there.", previous: false));
    Check("Bring the other bear here retains destination routing", true, () => Route("Bring the other bear here.", namesToy: true, previous: false));
    Check("Another one overrides previous box=true", false, () => Route("Put another one in front of it.", previous: true, pointedBox: true));
    Check("The other one overrides previous box=true", false, () => Route("Take the other one.", previous: true));
    Check("A different toy overrides previous box=true", false, () => Route("Take a different toy.", previous: true));
    Check("Named bear overrides previous box=true", false, () => Route("The brown bear in front of it.", namesToy: true, previous: true));
    Check("Toy in front of box is source location", false, () => Route("Take the bear in front of box four.", namesToy: true, previous: true));
    Check("Explicit box keeps destination", true, () => Route("Put it into box five.", previous: false));
    Check("Explicit destination overrides source relation", true, () => Route("Take the bear in front of box four into box five.", namesToy: true, previous: false));
    Check("Another toy with explicit box keeps destination", true, () => Route("Put another one into box five.", previous: false));
    Check("This box remains destination", true, () => Route("This box.", previous: false));
    foreach (string relation in new[] { "in front of", "behind", "left of", "right of", "to the left of", "on the right side of",
        "next to", "near", "beside", "between", "above", "below", "under", "over", "closest to" })
    {
        string words = "Put another one " + relation + " the robot.";
        Check("Target clause excludes reference category: " + relation, true,
            () => ((string)targetClause.Invoke(null, new object[] { words })!).Trim() == "Put another one");
    }
    Check("Target clause keeps explicit bear and excludes robot reference", true,
        () => ((string)targetClause.Invoke(null, new object[] { "Take the brown bear in front of the robot." })!).Trim() == "Take the brown bear");
    Check("Original bear command preserves named target clause", true,
        () => ((string)targetClause.Invoke(null, new object[] { "Put the pink bear into box four." })!) == "Put the pink bear into box four.");
    Check("Target clause handles missing text", true,
        () => ((string)targetClause.Invoke(null, new object?[] { null })!) == string.Empty);
    Check("Category outranks more model hits", true, () => Better(true, 0, 100000f, false, 3, 0f));
    Check("Nonmatching category cannot beat matching category", false, () => Better(false, 3, 0f, true, 0, 100000f));
    Check("Model hits outrank distance within category", true, () => Better(true, 2, 100000f, true, 1, 0f));
    Check("Fewer model hits cannot beat nearer distance", false, () => Better(true, 1, 0f, true, 2, 100000f));
    Check("Distance breaks same category and hit count", true, () => Better(true, 1, 10f, true, 1, 20f));
    Check("Exact tie preserves earlier candidate", false, () => Better(true, 1, 10f, true, 1, 10f));

    Type captured = vision.GetNestedType("CapturedView", BindingFlags.NonPublic)!;
    Type matrix = paths.TryGetValue("UnityEngine.CoreModule", out string? corePath)
        ? AssemblyLoadContext.Default.LoadFromAssemblyPath(corePath).GetType("UnityEngine.Matrix4x4", true)!
        : throw new InvalidOperationException("UnityEngine.CoreModule was not resolved");
    Type vector = matrix.Assembly.GetType("UnityEngine.Vector3", true)!;
    object capture = Activator.CreateInstance(captured)!;
    object projection = Activator.CreateInstance(matrix)!;
    foreach (string field in new[] { "m00", "m11", "m22", "m32" }) matrix.GetField(field)!.SetValue(projection, 1f);
    captured.GetField("worldToClip", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(capture, projection);
    MethodInfo projectPoint = captured.GetMethod("TryProjectPoint", BindingFlags.Public | BindingFlags.Instance)!;
    bool Project(float x, float y, float z, float? expectedX = null, float? expectedY = null)
    {
        object point = Activator.CreateInstance(vector, x, y, z)!;
        object?[] values = { point, null };
        bool inView = (bool)projectPoint.Invoke(capture, values)!;
        if (!inView || !expectedX.HasValue || !expectedY.HasValue) return inView;
        object pixel = values[1]!;
        float actualX = (float)pixel.GetType().GetField("x")!.GetValue(pixel)!;
        float actualY = (float)pixel.GetType().GetField("y")!.GetValue(pixel)!;
        return Math.Abs(actualX - expectedX.Value) < .001f && Math.Abs(actualY - expectedY.Value) < .001f;
    }
    Check("Projection front centre -> 500,500", true, () => Project(0f, 0f, 2f, 500f, 500f));
    Check("Projection behind camera rejected", false, () => Project(0f, 0f, -2f));
    Check("Projection zero depth rejected", false, () => Project(0f, 0f, 0f));
    Check("Projection left edge -> 0,500", true, () => Project(-2f, 0f, 2f, 0f, 500f));
    Check("Projection right edge -> 1000,500", true, () => Project(2f, 0f, 2f, 1000f, 500f));
    Check("Projection top edge -> 500,0", true, () => Project(0f, 2f, 2f, 500f, 0f));
    Check("Projection bottom edge -> 500,1000", true, () => Project(0f, -2f, 2f, 500f, 1000f));
    Check("Projection outside left rejected", false, () => Project(-2.1f, 0f, 2f));
    Check("Projection outside right rejected", false, () => Project(2.1f, 0f, 2f));
    Check("Projection outside top rejected", false, () => Project(0f, 2.1f, 2f));
    Check("Projection outside bottom rejected", false, () => Project(0f, -2.1f, 2f));
    Check("Projection NaN rejected", false, () => Project(float.NaN, 0f, 2f));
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
    mode = "reflection against built production Assembly-CSharp.dll; no copied algorithm",
    assemblyPath,
    assemblySha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assemblyPath))).ToLowerInvariant(),
    passed,
    failed,
    tests = results
};
Directory.CreateDirectory(Path.GetDirectoryName(output)!);
File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"RESULT: {passed} passed, {failed} failed. {output}");
return failed == 0 ? 0 : 1;
