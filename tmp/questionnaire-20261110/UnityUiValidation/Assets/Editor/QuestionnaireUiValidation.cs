using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;

public static class QuestionnaireUiValidation
{
    [Serializable] sealed class Check
    {
        public string name, detail;
        public bool passed;
        public Check(string name, bool passed, string detail = "")
        { this.name = name; this.passed = passed; this.detail = detail; }
    }
    [Serializable] sealed class Report
    {
        public string unityVersion, utc, scope, limitation;
        public int passed, failed;
        public List<Check> checks = new List<Check>();
        public List<string> screenshots = new List<string>();
    }
    static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    static Report report;
    static Mouse mouse;
    static string output;

    public static void Run()
    {
        output = Path.GetFullPath(Path.Combine(Application.dataPath, "../Results"));
        Directory.CreateDirectory(output);
        report = new Report
        {
            unityVersion = Application.unityVersion,
            utc = DateTime.UtcNow.ToString("O"),
            scope = "Real Unity Play Mode in an isolated minimal project; actual Canvas, uGUI, Input System, and copied questionnaire source files. Mouse events are synthetic Input System events; button callbacks run through StudyPanel.Update.",
            limitation = "Only HandGestureInput.GetIndexTips and OVRManager.instance/isUserPresent are stubbed. No XR, microphone, drone task, or original-main-scene validation. Web source is compiled; HTTP behaviour is validated separately."
        };
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        EditorSettings.enterPlayModeOptionsEnabled = true;
        EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload | EnterPlayModeOptions.DisableSceneReload;
        EditorApplication.playModeStateChanged += OnPlayMode;
        EditorApplication.EnterPlaymode();
    }

    static void OnPlayMode(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.EnteredPlayMode) return;
        EditorApplication.playModeStateChanged -= OnPlayMode;
        var runner = new GameObject("Validation Runner").AddComponent<QuestionnaireUiValidationRunner>();
        runner.StartCoroutine(Guard(Scenario()));
    }

    static IEnumerator Scenario()
    {
            Application.runInBackground = true;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            yield return new WaitForSecondsRealtime(.5f);
            mouse = InputSystem.AddDevice<Mouse>();
            var root = new GameObject("Questionnaire Validation");
            var ui = root.AddComponent<StudyQuestionnairePanel>();
            ui.pressDelaySeconds = 0f;
            var response = new StudyQuestionnaireResponse(new StudyQuestionnaireMetadata
            {
                participantId = "VALIDATION_ONLY", sessionId = "UI-EDITMODE", interfaceMode = "Validation",
                condition = "Post-hoc", conditionPosition = 1, conditionOrder = "Post-hoc -> During (no feedback) -> During (feedback)"
            }, false);
            int submissions = 0;
            ui.SubmitRequested += () => submissions++;
            ui.Show(null, null, response, "Correct afterwards");
            StudyPanel panel = root.GetComponentInChildren<StudyPanel>();
            ForceLayout(panel);
            Assert("condition_initial_progress", response.AnsweredCount == 0 && ui.CurrentPage == 0 && ui.PageCount == 4);
            Assert("condition_submit_disabled_initially", !panel.Press(23));
            Assert("condition_previous_disabled_initially", !panel.Press(21));
            ValidateLayout(panel, "condition_page_1");
            Screenshot(panel, "condition_page_1.png");

            yield return Click(panel, 0);
            Assert("mouse_rating_selection", response.GetRating(0) == 1 && response.AnsweredCount == 1);
            yield return Click(panel, 6);
            Assert("mouse_rating_change", response.GetRating(0) == 7 && response.AnsweredCount == 1);
            var backgrounds = (List<Image>)Field(panel, "backgrounds");
            Assert("selected_answer_visually_distinct", backgrounds[6].color != backgrounds[0].color);
            yield return Click(panel, 22);
            Assert("next_page", ui.CurrentPage == 1);
            yield return Click(panel, 21);
            Assert("previous_page_preserves_answer", ui.CurrentPage == 0 && response.GetRating(0) == 7);

            for (int page = 0; page < 4; page++)
            {
                if (ui.CurrentPage != page) throw new Exception("Unexpected condition page.");
                ValidateLayout(panel, "condition_page_" + (page + 1));
                for (int row = 0; row < 3; row++)
                    yield return Click(panel, row * 7 + (page + row) % 7);
                if (page < 3) yield return Click(panel, 22);
            }
            Assert("all_twelve_condition_answers", response.IsComplete && response.AnsweredCount == 12 && ui.CanSubmit);
            Assert("last_page_next_disabled", !panel.Press(22));
            Screenshot(panel, "condition_page_4_complete.png");
            yield return Click(panel, 23);
            Assert("submit_emits_once", submissions == 1);
            Assert("duplicate_submit_blocked", !panel.Press(23));
            ui.ShowSaveError("Simulated validation save failure");
            yield return Click(panel, 23);
            Assert("save_failure_retry_keeps_answers", submissions == 2 && response.AnsweredCount == 12);
            ui.Hide();
            Assert("hidden_panel_refuses_input", !panel.Press(0));

            var final = new StudyQuestionnaireResponse(new StudyQuestionnaireMetadata
            {
                participantId = "VALIDATION_ONLY", sessionId = "UI-EDITMODE", interfaceMode = "Validation", condition = "All conditions"
            }, true);
            ui.Show(null, null, final, "All conditions");
            Assert("final_two_pages", ui.PageCount == 2 && !ui.CanSubmit);
            Assert("final_continue_disabled_initially", !panel.Press(8));
            ValidateLayout(panel, "final_page_1");
            Screenshot(panel, "final_page_1.png");
            yield return Click(panel, 1);
            yield return Click(panel, 5);
            Assert("comparison_options_recorded", final.GetOption(0) == 1 && final.GetOption(1) == 2);
            yield return Click(panel, 7);
            Assert("final_next_page", ui.CurrentPage == 1);
            ValidateLayout(panel, "final_page_2");
            yield return Click(panel, 0);
            yield return Click(panel, 4);
            Assert("four_choices_allow_web_handoff", ui.CanSubmit && !final.IsComplete && final.FreeText.Length == 0);
            Screenshot(panel, "final_page_2_complete.png");
            yield return Click(panel, 8);
            Assert("web_handoff_event", submissions == 3);
            Assert("comparison_data_not_changed_by_handoff", final.GetOption(0) == 1 && final.GetOption(3) == 1 && final.FreeText == string.Empty);
        }
    static IEnumerator Guard(IEnumerator scenario)
    {
        var stack = new Stack<IEnumerator>();
        stack.Push(scenario);
        while (stack.Count > 0)
        {
            IEnumerator current = stack.Peek();
            bool moved = false;
            Exception failure = null;
            try { moved = current.MoveNext(); }
            catch (Exception exception) { failure = exception; }
            if (failure != null)
            {
                report.checks.Add(new Check("validation_exception", false, failure.ToString()));
                break;
            }
            if (!moved) { stack.Pop(); continue; }
            if (current.Current is IEnumerator nested) stack.Push(nested);
            else yield return current.Current;
        }
        Finish();
    }

    static void Finish()
    {
        foreach (Check check in report.checks)
            if (check.passed) report.passed++; else report.failed++;
        File.WriteAllText(Path.Combine(output, "ui-validation.json"), JsonUtility.ToJson(report, true));
        Debug.Log("QUESTIONNAIRE_UI_VALIDATION " + report.passed + " passed, " + report.failed + " failed; " + output);
        EditorApplication.Exit(report.failed == 0 ? 0 : 2);
    }

    static object Field(object instance, string name) => instance.GetType().GetField(name, Private).GetValue(instance);
    static void Set(object instance, string name, object value) => instance.GetType().GetField(name, Private).SetValue(instance, value);
    static void Tick(StudyPanel panel) => typeof(StudyPanel).GetMethod("Update", Private).Invoke(panel, null);
    static void Assert(string name, bool passed, string detail = "") => report.checks.Add(new Check(name, passed, detail));

    static void ForceLayout(StudyPanel panel)
    {
        Canvas.ForceUpdateCanvases();
        LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)Field(panel, "panel"));
        Canvas.ForceUpdateCanvases();
    }

    static IEnumerator Click(StudyPanel panel, int button)
    {
        yield return null;
        ForceLayout(panel);
        var buttons = (List<RectTransform>)Field(panel, "buttons");
        Vector2 position = RectTransformUtility.WorldToScreenPoint(null, buttons[button].TransformPoint(buttons[button].rect.center));
        InputSystem.QueueStateEvent(mouse, new MouseState { position = position });
        yield return null;
        InputSystem.QueueStateEvent(mouse, new MouseState { position = position }.WithButton(MouseButton.Left));
        yield return null;
        if ((float)Field(panel, "pressedAt") < 0f)
            throw new Exception("Synthetic mouse did not press button " + button + "; position=" + position + ", current=" + Mouse.current.position.ReadValue() + ", frame=" + Time.frameCount);
        InputSystem.QueueStateEvent(mouse, new MouseState { position = position });
        yield return new WaitForSecondsRealtime(.4f);
        ForceLayout(panel);
    }

    static void ValidateLayout(StudyPanel panel, string name)
    {
        ForceLayout(panel);
        RectTransform panelRect = (RectTransform)Field(panel, "panel");
        int visibleTexts = 0, overflow = 0;
        var failures = new List<string>();
        foreach (Text text in panelRect.GetComponentsInChildren<Text>())
        {
            if (!text.gameObject.activeInHierarchy || string.IsNullOrEmpty(text.text)) continue;
            visibleTexts++;
            float available = text.rectTransform.rect.height;
            float preferred = text.preferredHeight;
            if (preferred > available + 1.1f || text.rectTransform.rect.width < 1f)
            {
                overflow++;
                failures.Add(text.name + ": height=" + available + ", preferred=" + preferred + ", width=" + text.rectTransform.rect.width + ", text=" + text.text);
            }
        }
        Assert(name + "_text_fits", visibleTexts > 0 && overflow == 0, string.Join(" | ", failures));
        var corners = new Vector3[4];
        panelRect.GetWorldCorners(corners);
        bool contained = true;
        foreach (Vector3 corner in corners)
        {
            Vector2 point = RectTransformUtility.WorldToScreenPoint(null, corner);
            if (point.x < -1f || point.y < -1f || point.x > Screen.width + 1f || point.y > Screen.height + 1f) contained = false;
        }
        Assert(name + "_panel_fits_screen", contained, "panel=" + panelRect.rect.size + ", screen=" + Screen.width + "x" + Screen.height);
        var buttons = (List<RectTransform>)Field(panel, "buttons");
        bool sizes = true;
        foreach (RectTransform button in buttons)
            if (button.gameObject.activeInHierarchy && (button.rect.width < 60f || button.rect.height < 70f)) sizes = false;
        Assert(name + "_usable_button_sizes", sizes);
    }

    static void Screenshot(StudyPanel panel, string filename)
    {
        Canvas canvas = (Canvas)Field(panel, "canvas");
        var cameraObject = new GameObject("Screenshot Camera");
        Camera camera = cameraObject.AddComponent<Camera>();
        camera.transform.position = new Vector3(0f, 0f, -10f);
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = new Color(.07f, .09f, .12f);
        var target = new RenderTexture(1280, 720, 24);
        target.Create();
        camera.targetTexture = target;
        canvas.renderMode = RenderMode.ScreenSpaceCamera;
        canvas.worldCamera = camera;
        canvas.planeDistance = 1f;
        ForceLayout(panel);
        camera.Render();
        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = target;
        var texture = new Texture2D(1280, 720, TextureFormat.RGB24, false);
        texture.ReadPixels(new Rect(0f, 0f, 1280f, 720f), 0, 0);
        texture.Apply();
        File.WriteAllBytes(Path.Combine(output, filename), texture.EncodeToPNG());
        report.screenshots.Add(filename);
        RenderTexture.active = previous;
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.worldCamera = null;
        camera.targetTexture = null;
        target.Release();
        UnityEngine.Object.DestroyImmediate(cameraObject);
        UnityEngine.Object.DestroyImmediate(texture);
        UnityEngine.Object.DestroyImmediate(target);
        ForceLayout(panel);
    }
}

public sealed class QuestionnaireUiValidationRunner : MonoBehaviour { }
