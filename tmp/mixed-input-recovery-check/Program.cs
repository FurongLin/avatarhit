using System.Globalization;

sealed class OVRManager
{
    public static OVRManager instance;
    public bool launchSimultaneousHandsControllersOnStartup;
    public ulong xrSession;
}

static class XRSettings
{
    public static bool enabled, isDeviceActive;
}

static class OVRInput
{
    public static int enableCalls, disableCalls;
    public static bool response;
    public static bool EnableSimultaneousHandsAndControllers() { enableCalls++; return response; }
    public static bool DisableSimultaneousHandsAndControllers() { disableCalls++; return true; }
}

partial class Harness
{
    bool handsWithControllers = true, multimodalOn;
    int multimodalTries;
    float nextMultimodalTry, nextMultimodalWarning, nextHandSearch = 99f;
    ulong multimodalSession;
    float now;
    readonly List<(float at, string detail, bool warning)> reports = new();
    static readonly List<string> results = new();
    static int failed;

    void ReportTrackingStatus(string detail, bool warning) => reports.Add((now, detail, warning));
    void Tick(float value) { now = value; UpdateMultimodal(value); }
    static Harness Fresh(bool response = true, ulong session = 1)
    {
        OVRInput.enableCalls = OVRInput.disableCalls = 0;
        OVRInput.response = response;
        XRSettings.enabled = XRSettings.isDeviceActive = true;
        OVRManager.instance = new OVRManager { xrSession = session };
        return new Harness();
    }
    static void Check(bool pass, string name)
    {
        results.Add((pass ? "PASS " : "FAIL ") + name);
        if (!pass) failed++;
    }
    static void Case(string name, Action test)
    {
        try { test(); }
        catch (Exception e) { failed++; results.Add("FAIL " + name + ": " + e); }
    }
    static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Case("startup configuration", () =>
        {
            var h = Fresh();
            h.ConfigureMixedInputStartup();
            Check(OVRManager.instance.launchSimultaneousHandsControllersOnStartup, "requested-on sets manager startup launch flag");
            Check(OVRInput.enableCalls == 0, "configuration alone does not make native enable request");
            OVRManager.instance.launchSimultaneousHandsControllersOnStartup = false;
            h.handsWithControllers = false;
            h.ConfigureMixedInputStartup();
            Check(!OVRManager.instance.launchSimultaneousHandsControllersOnStartup, "requested-off does not force startup on");
            OVRManager.instance = null;
            h.ConfigureMixedInputStartup();
            Check(true, "configuration tolerates manager not ready");
        });
        Case("healthy startup and cache", () =>
        {
            var h = Fresh();
            h.Tick(0);
            Check(OVRInput.enableCalls == 1 && h.multimodalOn, "healthy XR accepts one enable request");
            Check(h.multimodalSession == 1 && h.multimodalTries == 1, "accepted request belongs to current session and first attempt");
            Check(OVRManager.instance.launchSimultaneousHandsControllersOnStartup, "update also repairs startup configuration");
            Check(h.reports.Count == 1 && !h.reports[0].warning, "accepted request emits one informational report");
            Check(h.reports[0].detail.Contains("accepted"), "report describes request acceptance rather than tracking proof");
            h.Tick(1); h.Tick(2); h.Tick(1000);
            Check(OVRInput.enableCalls == 1, "healthy cached request does not call native enable repeatedly");
        });
        Case("failure retry and backoff", () =>
        {
            var h = Fresh(false);
            for (int i = 0; i < 10; i++) h.Tick(i * 2);
            Check(OVRInput.enableCalls == 10 && !h.multimodalOn, "ten rejected requests do not claim tracking accepted");
            Check(h.multimodalTries == 10 && h.nextMultimodalTry == 28, "tenth failure switches to ten-second backoff");
            Check(h.reports.Count(r => r.warning) == 1, "first backoff failure reports one warning");
            h.Tick(19); h.Tick(20); h.Tick(27.9f);
            Check(OVRInput.enableCalls == 10, "backoff skips requests before next deadline");
            h.Tick(28); h.Tick(38);
            Check(OVRInput.enableCalls == 12, "retry continues after previous ten-attempt permanent cutoff");
            Check(h.reports.Count(r => r.warning) == 1, "warnings suppressed for thirty seconds");
            h.Tick(48);
            Check(h.reports.Count(r => r.warning) == 2, "warning resumes at thirty-second limit");
            h.Tick(58); h.Tick(68); h.Tick(78);
            Check(OVRInput.enableCalls == 16 && h.reports.Count(r => r.warning) == 3, "later retries and warnings remain bounded and alive");
            OVRInput.response = true;
            h.Tick(88);
            Check(h.multimodalOn && OVRInput.enableCalls == 17, "late runtime readiness can recover after many failures");
            h.Tick(1000);
            Check(OVRInput.enableCalls == 17, "late success stops further native retries");
        });
        Case("session change", () =>
        {
            var h = Fresh(); h.Tick(0);
            OVRManager.instance.xrSession = 9;
            h.Tick(1);
            Check(OVRInput.enableCalls == 2, "new XR session invalidates previously accepted request");
            Check(h.multimodalSession == 9 && h.multimodalTries == 1, "new session starts its own first attempt");
            h.Tick(10);
            Check(OVRInput.enableCalls == 2, "new session healthy cache prevents extra requests");
        });
        Case("device loss and recovery", () =>
        {
            var h = Fresh(); h.Tick(0);
            XRSettings.isDeviceActive = false; h.Tick(1);
            Check(!h.multimodalOn && h.multimodalSession == 0 && h.multimodalTries == 0, "inactive XR invalidates accepted request and retry history");
            Check(OVRInput.enableCalls == 1 && OVRInput.disableCalls == 0, "inactive XR makes no native enable/disable calls");
            XRSettings.isDeviceActive = true; h.Tick(2);
            Check(h.multimodalOn && OVRInput.enableCalls == 2, "same-handle session can re-enable after device activity returns");
            XRSettings.enabled = false; h.Tick(3);
            Check(!h.multimodalOn && OVRInput.enableCalls == 2, "disabled XR waits without attempting enable");
        });
        Case("manager readiness", () =>
        {
            var h = Fresh(); var manager = OVRManager.instance;
            OVRManager.instance = null; h.Tick(0); h.Tick(100);
            Check(OVRInput.enableCalls == 0 && h.multimodalTries == 0, "no manager waits without exhausting retry attempts");
            OVRManager.instance = manager; h.Tick(101);
            Check(h.multimodalOn && OVRInput.enableCalls == 1, "late manager is configured and enabled when ready");
            OVRManager.instance = null; h.Tick(102);
            Check(!h.multimodalOn && h.multimodalSession == 0, "manager disappearance invalidates healthy cache");
        });
        Case("explicit recovery reset", () =>
        {
            var h = Fresh(false); h.Tick(0); h.Tick(2);
            h.RecoverMixedInput();
            Check(!h.multimodalOn && h.multimodalTries == 0 && h.multimodalSession == 0, "mount/focus recovery resets cached request and attempts");
            Check(h.nextMultimodalTry == 0 && h.nextMultimodalWarning == 0 && h.nextHandSearch == 0, "recovery removes stale retry and hand-discovery deadlines");
            OVRInput.response = true; h.Tick(2.1f);
            Check(h.multimodalOn && OVRInput.enableCalls == 3, "recovery can request immediately instead of waiting on old deadline");
        });
        Case("focus and pause callbacks", () =>
        {
            var h = Fresh(); h.Tick(0);
            h.OnApplicationFocus(false);
            Check(h.multimodalOn, "losing application focus does not force a native toggle");
            h.OnApplicationFocus(true);
            Check(!h.multimodalOn, "focus acquisition invalidates request for reapply");
            h.Tick(1); h.OnApplicationPause(true);
            Check(h.multimodalOn, "pausing does not force a native toggle");
            h.OnApplicationPause(false);
            Check(!h.multimodalOn && h.nextHandSearch == 0, "resume invalidates request and refreshes hand discovery");
            Check(OVRInput.disableCalls == 0, "lifecycle recovery does not disable mixed input or restart XR");
        });
        Case("requested off and back on", () =>
        {
            var h = Fresh(); h.Tick(0);
            h.handsWithControllers = false; h.Tick(1);
            Check(OVRInput.disableCalls == 1 && !h.multimodalOn, "explicit off disables an accepted mixed-input request once");
            Check(!OVRManager.instance.launchSimultaneousHandsControllersOnStartup, "explicit off clears manager startup launch flag");
            h.Tick(2);
            Check(OVRInput.disableCalls == 1 && OVRInput.enableCalls == 1, "remaining off does not repeatedly call native toggle");
            h.handsWithControllers = true; h.Tick(3);
            Check(h.multimodalOn && OVRInput.enableCalls == 2, "explicit on restores mixed input immediately");
        });
        Case("off after request cache invalidation", () =>
        {
            var h = Fresh(); h.Tick(0);
            h.RecoverMixedInput();
            Check(!h.multimodalOn && OVRManager.instance.launchSimultaneousHandsControllersOnStartup, "recovery can clear request cache while manager configuration remains enabled");
            h.handsWithControllers = false; h.Tick(1);
            Check(OVRInput.disableCalls == 1 && !OVRManager.instance.launchSimultaneousHandsControllersOnStartup, "explicit off still applies after recovery cleared cached acceptance");
            h.Tick(2);
            Check(OVRInput.disableCalls == 1, "off after recovery remains a single native request");
        });
        Case("session change while retry backing off", () =>
        {
            var h = Fresh(false);
            for (int i = 0; i < 10; i++) h.Tick(i * 2);
            OVRManager.instance.xrSession = 100;
            OVRInput.response = true; h.Tick(19);
            Check(h.multimodalOn && h.multimodalSession == 100 && h.multimodalTries == 1, "new session bypasses previous session backoff and attempt counter");
            Check(OVRInput.enableCalls == 11, "new-session reapply is a single native request");
        });
        string summary = $"RESULT {results.Count - failed} passed; {failed} failed. Actual production recovery methods exercised with XR/OVR state and API calls mocked. No Unity, headset, Link, hand tracking or microphone runtime proof.";
        results.Add(summary);
        string folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
        File.WriteAllLines(Path.Combine(folder, "results.txt"), results);
        Console.WriteLine(summary);
        if (failed > 0) { foreach (string line in results.Where(r => r.StartsWith("FAIL"))) Console.WriteLine(line); Environment.ExitCode = 1; }
    }
}
