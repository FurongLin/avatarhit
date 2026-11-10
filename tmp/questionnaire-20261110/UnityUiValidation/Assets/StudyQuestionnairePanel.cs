using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;

// Questionnaire presentation only. UserStudy owns experiment transitions and saving the completed response.
[DisallowMultipleComponent]
public class StudyQuestionnairePanel : MonoBehaviour
{
    public event Action SubmitRequested;

    [Tooltip("Placement of the questionnaire relative to the eyes, in metres. It stays in place after appearing.")]
    public Vector3 placement = new Vector3(0f, -.07f, 1.05f);
    [Tooltip("Questionnaire width in pixels (millimetres in the headset).")]
    public float width = 1100f;
    [Tooltip("Delay before the controls on a new questionnaire page accept input.")]
    public float pressDelaySeconds = .6f;

    const int ConditionRowsPerPage = 3, ComparisonRowsPerPage = 2;

    StudyPanel panel;
    Transform eye;
    HandGestureInput hands;
    StudyQuestionnaireResponse response;
    string contextTitle, errorText = string.Empty;
    int page, choiceCount, footerStart;
    bool submitting;

    public StudyQuestionnaireResponse Response => response;
    public bool Visible => panel != null && panel.Visible;
    public int CurrentPage => page;
    public int PageCount => response == null ? 0 : response.Comparative ? 2 :
        (response.QuestionCount + ConditionRowsPerPage - 1) / ConditionRowsPerPage;
    public bool CanSubmit
    {
        get
        {
            if (response == null)
                return false;
            if (!response.Comparative)
                return response.IsComplete;
            for (int question = 0; question < 4; question++)
                if (response.GetOption(question) < 0)
                    return false;
            return true;
        }
    }

    public void Show(Transform viewer, HandGestureInput handInput, StudyQuestionnaireResponse answers, string title)
    {
        if (answers == null)
            throw new ArgumentNullException(nameof(answers));
        EnsurePanel();
        eye = viewer;
        hands = handInput;
        response = answers;
        contextTitle = title ?? string.Empty;
        page = 0;
        submitting = false;
        errorText = string.Empty;
        RenderPage(true);
    }

    public void Hide()
    {
        if (panel != null)
            panel.Hide();
        submitting = false;
    }

    public void ShowSaveError(string message)
    {
        submitting = false;
        errorText = response != null && response.Comparative
            ? "Unable to continue. Select Continue to web question to try again, or ask the researcher for help."
            : "Your answers could not be saved. Select Submit to try again, or ask the researcher for help.";
        RefreshSelection();
    }

    void EnsurePanel()
    {
        if (panel != null)
            return;
        var panelObject = new GameObject("Study Questionnaire");
        panelObject.transform.SetParent(transform, false);
        panel = panelObject.AddComponent<StudyPanel>();
        panel.Pressed += OnPressed;
        panel.screenScale = .95f;
    }

    void RenderPage(bool show)
    {
        panel.width = width;
        panel.placement = placement;
        panel.pressDelaySeconds = pressDelaySeconds;
        var rows = new List<StudyPanel.Row>();
        choiceCount = 0;
        int count = response.Comparative ? ComparisonRowsPerPage : ConditionRowsPerPage;
        int first = page * count;
        int last = Mathf.Min(first + count, response.Comparative ? 4 : response.QuestionCount);
        int options = response.Comparative ? 3 : 7;
        for (int question = first; question < last; question++)
        {
            var choices = new StudyPanel.Button[options];
            for (int option = 0; option < options; option++)
            {
                string label = response.Comparative ? StudyQuestionnaireData.ComparisonOptions[option] : (option + 1).ToString();
                string detail = response.Comparative ? ComparisonDescription(option) : StudyQuestionnaireData.RatingLabels[option];
                bool selected = response.Comparative ? response.GetOption(question) == option : response.GetRating(question) == option + 1;
                choices[option] = new StudyPanel.Button(label, detail, selected: selected);
            }
            StudyQuestionnaireQuestion item = response.Questions[question];
            rows.Add(new StudyPanel.Row(item.Id + ". " + item.Text, choices, 300f, 96f));
            choiceCount += options;
        }
        footerStart = choiceCount;
        var footer = Footer();
        string title = (response.Comparative ? "Compare the interaction methods" : "Your experience: " + contextTitle);
        if (show)
            panel.ShowRows(eye, hands, title, Instructions(), rows.ToArray(), footer);
        else
            panel.SetRowsContent(title, Instructions(), rows.ToArray(), footer);
        RefreshSelection();
    }

    static string ComparisonDescription(int option)
    {
        switch (option)
        {
            case 0: return "Correct afterwards";
            case 1: return "Correct on the way";
            default: return "Stop and correct";
        }
    }

    StudyPanel.Button[] Footer()
    {
        bool last = page == PageCount - 1;
        return new[]
        {
            new StudyPanel.Button("Previous", "Review earlier answers", Key.None, page > 0 && !submitting),
            new StudyPanel.Button("Next", "Continue to the next page", Key.None, !last && !submitting),
            new StudyPanel.Button(response.Comparative ? "Continue to web question" : "Submit",
                response.Comparative ? "Complete the final written response" : "Save and continue", Key.F6, CanSubmit && !submitting)
        };
    }

    string Instructions()
    {
        var text = new StringBuilder();
        if (!response.Comparative)
        {
            text.Append("Think only about the condition you just completed. Select one rating in each row.\n");
            text.Append("1 = Strongly disagree     4 = Neither agree nor disagree     7 = Strongly agree\n");
            text.Append("You can review and change your answers before submitting. ");
        }
        else
            text.Append("Think about all three methods. Select one method for each question.\n")
                .Append("Answer four questions here. The final written response will be completed in a web browser.\n")
                .Append("You can review and change your answers before continuing. ");
        text.Append("Answered ").Append(response.AnsweredCount).Append('/').Append(response.Comparative ? 4 : response.QuestionCount);
        text.Append("   |   Page ").Append(page + 1).Append('/').Append(PageCount);
        if (!CanSubmit)
            text.Append(response.Comparative ? "   |   Answer all four questions to continue." : "   |   Answer every question to submit.");
        if (!string.IsNullOrEmpty(errorText))
            text.Append('\n').Append(errorText);
        return text.ToString();
    }

    void RefreshSelection()
    {
        if (response == null || panel == null)
            return;
        {
            int options = response.Comparative ? 3 : 7;
            int first = page * (response.Comparative ? ComparisonRowsPerPage : ConditionRowsPerPage);
            for (int button = 0; button < choiceCount; button++)
            {
                int question = first + button / options;
                bool selected = response.Comparative ? response.GetOption(question) == button % options
                    : response.GetRating(question) == button % options + 1;
                panel.SetButtonState(button, !submitting, selected);
            }
        }
        panel.SetButtonState(footerStart, page > 0 && !submitting, false);
        panel.SetButtonState(footerStart + 1, page < PageCount - 1 && !submitting, false);
        panel.SetButtonState(footerStart + 2, CanSubmit && !submitting, false);
        panel.SetBody(Instructions());
    }

    void OnPressed(int button)
    {
        if (response == null || submitting)
            return;
        panel.RequireTouchRelease();
        if (button >= footerStart)
        {
            switch (button - footerStart)
            {
                case 0:
                    if (page > 0) { page--; RenderPage(false); }
                    break;
                case 1:
                    if (page < PageCount - 1) { page++; RenderPage(false); }
                    break;
                case 2:
                    if (!CanSubmit)
                        break;
                    submitting = true;
                    errorText = string.Empty;
                    RefreshSelection();
                    SubmitRequested?.Invoke();
                    break;
            }
            return;
        }
        errorText = string.Empty;
        {
            int options = response.Comparative ? 3 : 7;
            int question = page * (response.Comparative ? ComparisonRowsPerPage : ConditionRowsPerPage) + button / options;
            if (response.Comparative)
                response.SetOption(question, button % options);
            else
                response.SetRating(question, button % options + 1);
        }
        RefreshSelection();
    }

    void OnDisable() => Hide();

    void OnDestroy()
    {
        if (panel != null)
        {
            panel.Pressed -= OnPressed;
            Destroy(panel.gameObject);
        }
    }
}
