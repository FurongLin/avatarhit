using Newtonsoft.Json.Linq;
using System.Text.RegularExpressions;

readonly struct Vector2
{
    public readonly float x, y;
    public Vector2(float x, float y) { this.x = x; this.y = y; }
    public static Vector2 zero => new(0, 0);
    public static float Distance(Vector2 a, Vector2 b) => MathF.Sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y));
    public string ToString(string format) => $"({x.ToString(format)}, {y.ToString(format)})";
}

sealed class Transform
{
    public readonly string name, kind;
    public Transform(string name, string kind) { this.name = name; this.kind = kind; }
}

readonly struct Ray
{
    public readonly Vector2 Pixel;
    public Ray(Vector2 pixel) { Pixel = pixel; }
}

sealed class CapturedView
{
    public readonly HashSet<Transform> Outside = new();
    public Ray ViewportPointToRay(float x, float y) => new(new Vector2(x * 1000f, (1f - y) * 1000f));
    public bool IsTargetInsideSelectionRegion(Transform target) => !Outside.Contains(target);
}

sealed class Shape
{
    public Transform root;
}

partial class Harness
{
    const float CoordinateScale = 1000f;
    bool GeminiCoordinates;
    readonly HashSet<Transform> correctionRejectedSources = new(), rejectedTargets = new();
    readonly List<Transform> allToys = new();
    readonly List<(Vector2 pixel, Transform target)> physicalHits = new();
    readonly List<string> events = new();
    Transform taskSource;
    static readonly Transform Robot = new("Robot (9)", "robot"), Bear = new("Teddy (10)", "bear"), OtherBear = new("Teddy (11)", "bear");
    static int passed, failed;

    Harness(bool gemini = false)
    {
        GeminiCoordinates = gemini;
        allToys.AddRange(new[] { Robot, Bear, OtherBear });
        taskSource = Robot;
        physicalHits.Add((new Vector2(100, 120), Robot));
        physicalHits.Add((new Vector2(200, 250), Bear));
        physicalHits.Add((new Vector2(220, 270), Bear));
        physicalHits.Add((new Vector2(240, 290), Bear));
        physicalHits.Add((new Vector2(300, 330), Robot));
        physicalHits.Add((new Vector2(320, 350), Robot));
        physicalHits.Add((new Vector2(400, 420), OtherBear));
    }

    bool TryToyAlong(Ray ray, out Transform target)
    {
        foreach (var hit in physicalHits)
            if (Vector2.Distance(ray.Pixel, hit.pixel) < .2f)
            {
                target = hit.target;
                return true;
            }
        target = null;
        return false;
    }

    IEnumerable<Shape> SceneToys() => allToys.Select(toy => new Shape { root = toy });
    bool NamesToy(string text, Transform toy)
    {
        string names = toy.kind == "bear" ? "bear|teddy" : "robot";
        return Regex.IsMatch(text ?? "", @"\b(?:" + names + @")s?\b", RegexOptions.IgnoreCase);
    }
    void LogInteraction(string name, string detail) => events.Add(name + ": " + detail);
    static string NameOf(Transform target) => target?.name ?? "-";

    JObject Reply(string kind = "bear", string label = "brown bear behind the green robot", bool primaryRobot = true)
    {
        JObject reply = new() { ["found"] = true, ["kind"] = kind, ["label"] = label };
        Vector2 main = primaryRobot ? new(100, 120) : new(200, 250);
        if (GeminiCoordinates) reply["point"] = new JArray(main.y, main.x);
        else { reply["x"] = main.x; reply["y"] = main.y; }
        reply["supportPoints"] = GeminiCoordinates
            ? new JArray(new JArray(250, 200), new JArray(270, 220))
            : new JArray(new JArray(200, 250), new JArray(220, 270));
        return reply;
    }

    static void Check(string name, Action action)
    {
        try { action(); passed++; Console.WriteLine("PASS " + name); }
        catch (Exception e) { failed++; Console.WriteLine("FAIL " + name + ": " + e.Message); }
    }
    static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }

    static int Main()
    {
        foreach (bool gemini in new[] { false, true })
        {
            string backend = gemini ? "Gemini [y,x]" : "Ollama [x,y]";
            Check(backend + " primary Robot plus two bear supports resolves Bear and winning pixel hits Bear", () =>
            {
                var h = new Harness(gemini); var answer = h.Reply();
                Require(h.ResolveChecked(answer, new(), true, out Transform target, out Vector2 pixel), "no consensus");
                Require(target == Bear, "wrong target");
                Require(h.TryToyAlong(new Ray(pixel), out Transform physical) && physical == Bear, "winning pixel misses final target");
            });
            Check(backend + " foreground Robot rejected with kind=bear despite robot in spatial label", () =>
            {
                var h = new Harness(gemini); var answer = h.Reply();
                answer["supportPoints"] = gemini ? new JArray(new JArray(330, 300), new JArray(350, 320)) : new JArray(new JArray(300, 330), new JArray(320, 350));
                Require(!h.ResolveChecked(answer, new(), false, out _, out _), "foreground robot accepted");
            });
            Check(backend + " true robot request remains valid", () =>
            {
                var h = new Harness(gemini); var answer = h.Reply("robot", "green robot beside bear");
                answer["supportPoints"] = gemini ? new JArray(new JArray(330, 300), new JArray(350, 320)) : new JArray(new JArray(300, 330), new JArray(320, 350));
                Require(h.ResolveChecked(answer, new(), false, out Transform target, out _) && target == Robot, "robot request blocked");
            });
            Check(backend + " duplicate pixels cannot manufacture consensus", () =>
            {
                var h = new Harness(gemini); var answer = h.Reply(primaryRobot: false);
                answer["supportPoints"] = gemini ? new JArray(new JArray(250, 200), new JArray(250, 200)) : new JArray(new JArray(200, 250), new JArray(200, 250));
                Require(!h.ResolveChecked(answer, new(), false, out _, out _), "duplicates counted");
            });
            Check(backend + " rejected correction source stays blocked", () =>
            {
                var h = new Harness(gemini); h.correctionRejectedSources.Add(Bear);
                Require(!h.ResolveChecked(h.Reply(), new(), false, out _, out _), "rejected source accepted");
            });
            Check(backend + " rejected clarification candidate stays blocked", () =>
            {
                var h = new Harness(gemini); h.rejectedTargets.Add(Bear);
                Require(!h.ResolveChecked(h.Reply(), new(), false, out _, out _), "rejected candidate accepted");
            });
            Check(backend + " explicit notThisToy excludes current source", () =>
            {
                var h = new Harness(gemini); h.taskSource = Bear;
                Require(!h.ResolveChecked(h.Reply(), new(), true, out _, out _), "current source accepted after negation");
            });
            Check(backend + " outside floor-region target stays blocked", () =>
            {
                var h = new Harness(gemini); var view = new CapturedView(); view.Outside.Add(Bear);
                Require(!h.ResolveChecked(h.Reply(), view, false, out _, out _), "outside source accepted");
            });
            Check(backend + " different bears cannot combine votes", () =>
            {
                var h = new Harness(gemini); var answer = h.Reply();
                answer["supportPoints"] = gemini ? new JArray(new JArray(250, 200), new JArray(420, 400)) : new JArray(new JArray(200, 250), new JArray(400, 420));
                Require(!h.ResolveChecked(answer, new(), false, out _, out _), "different toys combined");
            });
            Check(backend + " missing kind fails", () =>
            {
                var h = new Harness(gemini); var answer = h.Reply(); answer.Remove("kind");
                Require(!h.ResolveChecked(answer, new(), false, out _, out _), "missing kind accepted");
            });
            Check(backend + " missing label fails", () =>
            {
                var h = new Harness(gemini); var answer = h.Reply(); answer.Remove("label");
                Require(!h.ResolveChecked(answer, new(), false, out _, out _), "missing label accepted");
            });
            Check(backend + " found=false fails caller guard", () =>
            {
                var h = new Harness(gemini); var answer = h.Reply(); answer["found"] = false;
                Require(!h.ResolveChecked(answer, new(), false, out _, out _), "found false accepted");
            });
            Check(backend + " malformed found fails caller guard", () =>
            {
                var h = new Harness(gemini); var answer = h.Reply(); answer["found"] = "malformed";
                Require(!h.ResolveChecked(answer, new(), false, out _, out _), "malformed found accepted");
            });
            Check(backend + " out-of-range primary coordinates fail", () =>
            {
                var h = new Harness(gemini); var answer = h.Reply();
                if (gemini) answer["point"] = new JArray(120, 1001); else answer["x"] = 1001;
                Require(!h.ResolveChecked(answer, new(), false, out _, out _), "invalid point accepted");
            });
            Check(backend + " malformed support coordinates fail safely", () =>
            {
                var h = new Harness(gemini); var answer = h.Reply(); answer["supportPoints"] = new JArray(new JArray("bad", 250), new JArray(220, 270));
                Require(!h.ResolveChecked(answer, new(), false, out _, out _), "malformed support accepted");
            });
            Check(backend + " source schema requires kind label supports and correct coordinate shape", () =>
            {
                var h = new Harness(gemini); JObject schema = h.CorrectionToySchema(); var props = (JObject)schema["properties"]; var required = ((JArray)schema["required"]).Values<string>().ToHashSet();
                Require(required.IsSupersetOf(new[] { "found", "kind", "label", "supportPoints" }), "missing required fields");
                Require(required.Contains(gemini ? "point" : "x"), "wrong primary coordinate format");
                Require(props["supportPoints"]["minItems"].Value<int>() == 2 && props["supportPoints"]["items"]["maxItems"].Value<int>() == 2, "support pair shape invalid");
            });
        }
        foreach (string words in new[] { "the bear next to box four", "bear near box 4", "bear beside the box four", "bear behind box 4", "the bear in front of box 4", "the bear to the left of the box", "bear right of box 4", "bear under box 4", "bear above box 4" })
            Check("box source location: " + words, () => Require(BoxNumberIsSourceLocation(words), "location phrase treated as destination"));
        foreach (string words in new[] { "no, box four", "put it into box four", "put it inside the box", "put the bear to box four", "bear near box four into box eight", "the middle bear", "" })
            Check("box destination/plain: " + words, () => Require(!BoxNumberIsSourceLocation(words), "destination/plain phrase treated as source location"));
        foreach (var entry in new[]
        {
            (words: "the bear next to box four into box eight", expected: "into box eight"),
            (words: "the bear beside box four to box eight", expected: "to box eight"),
            (words: "no, into box four", expected: "into box four"),
            (words: "put it into box four, no, into box eight", expected: "into box eight"),
            (words: "put it to box four, no, in the box eight", expected: "in the box eight"),
            (words: "put it into box four next to box eight", expected: "into box four next to box eight"),
            (words: "bear next to box four inside box eight", expected: "inside box eight"),
            (words: "bear beside box 4 into box 8", expected: "into box 8"),
        })
            Check("explicit destination substring: " + entry.words, () =>
            {
                Require(TryExplicitCorrectionDestination(entry.words, out string actual), "explicit destination missing");
                Require(actual == entry.expected, "wrong destination substring: " + actual);
                string firstBox = Regex.Match(actual, @"\bbox\s+(?:number\s+)?(?<number>\w+)", RegexOptions.IgnoreCase).Groups["number"].Value;
                string expectedBox = Regex.Match(entry.expected, @"\bbox\s+(?:number\s+)?(?<number>\w+)", RegexOptions.IgnoreCase).Groups["number"].Value;
                Require(firstBox == expectedBox, "first box lookup would use reference box");
            });
        foreach (string words in new[] { "bear next to box four", "bear close to box four", "bear adjacent to box four", "no, box four", "the middle bear", "" })
            Check("not explicit destination: " + words, () => Require(!TryExplicitCorrectionDestination(words, out _), "source reference or bare correction treated as explicit destination"));
        foreach (string words in new[] { "bear close to box four", "bear adjacent to box four" })
            Check("spatial fallback remains source-only: " + words, () => Require(BoxNumberIsSourceLocation(words), "fallback will change destination to source-reference box"));
        Check("null reply fails caller guard", () => Require(!new Harness().ResolveChecked(null, new(), false, out _, out _), "null accepted"));
        Console.WriteLine($"RESULT {passed} passed; {failed} failed. Physics, floor-region geometry, category naming, and LLM output are mocked; actual extracted resolver/schema/parser/phrase methods are exercised.");
        return failed == 0 ? 0 : 1;
    }
}
