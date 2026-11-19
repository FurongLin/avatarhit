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
    string contextTitle, errorText;
    int page, choiceCount, footerStart;
    bool submitting;

    public StudyQuestionnaireResponse Response => response;
    public bool Visible => panel != null && panel.Visible;
    public int CurrentPage => page;
    int RowsPerPage => response.Comparative ? ComparisonRowsPerPage : ConditionRowsPerPage;
    int OptionsPerQuestion => response.Comparative ? StudyQuestionnaireData.ComparisonOptions.Count : StudyQuestionnaireData.RatingLabels.Count;
    public int PageCount => response == null ? 0 : (response.QuestionCount + RowsPerPage - 1) / RowsPerPage;
    public bool CanSubmit => response != null && response.IsComplete;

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

    public void ShowSaveError()
    {
        submitting = false;
        errorText = response.Comparative
            ? "Your choices could not be saved. Select your preferred method again to retry, or ask the researcher for help."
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
        int first = page * RowsPerPage;
        int last = Mathf.Min(first + RowsPerPage, response.QuestionCount);
        int options = OptionsPerQuestion;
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
            string number = (response.Comparative ? "Q" : string.Empty) + (question + 1);
            rows.Add(new StudyPanel.Row(number + ". " + item.Text, choices, 300f, response.Comparative ? 96f : 128f));
            choiceCount += options;
        }
        footerStart = choiceCount;
        var footer = Footer();
        string title = response.Comparative ? "Compare the interaction methods" : "Your experience: " + contextTitle;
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
        var buttons = new List<StudyPanel.Button>
        {
            new StudyPanel.Button("Previous", "Review earlier answers", Key.None, page > 0 && !submitting),
            new StudyPanel.Button("Next", "Continue to the next page", Key.None, !last && !submitting)
        };
        if (!response.Comparative)
            buttons.Add(new StudyPanel.Button("Submit", "Save and continue", Key.F6, CanSubmit && !submitting));
        return buttons.ToArray();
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
                .Append("Answer the first three, then select your preferred method to finish.\n");
        text.Append("Answered ").Append(response.AnsweredCount).Append('/').Append(response.QuestionCount);
        text.Append("   |   Page ").Append(page + 1).Append('/').Append(PageCount);
        if (!response.Comparative && !CanSubmit)
            text.Append("   |   Answer every question to submit.");
        if (!string.IsNullOrEmpty(errorText))
            text.Append('\n').Append(errorText);
        return text.ToString();
    }

    void RefreshSelection()
    {
        if (response == null || panel == null)
            return;
        int options = OptionsPerQuestion;
        int first = page * RowsPerPage;
        for (int button = 0; button < choiceCount; button++)
        {
            int question = first + button / options;
            bool selected = response.Comparative ? response.GetOption(question) == button % options
                : response.GetRating(question) == button % options + 1;
            bool enabled = !submitting && (!response.Comparative || response.CanChooseComparisonOption(question));
            panel.SetButtonState(button, enabled, selected);
        }
        panel.SetButtonState(footerStart, page > 0 && !submitting, false);
        panel.SetButtonState(footerStart + 1, page < PageCount - 1 && !submitting, false);
        if (!response.Comparative)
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
                    if (response.Comparative || !CanSubmit)
                        break;
                    submitting = true;
                    errorText = string.Empty;
                    RefreshSelection();
                    SubmitRequested?.Invoke();
                    break;
            }
            return;
        }
        int options = OptionsPerQuestion;
        int question = page * RowsPerPage + button / options;
        errorText = string.Empty;
        if (response.Comparative)
        {
            if (!response.SetOption(question, button % options)) return;
            submitting = question == response.QuestionCount - 1 && response.IsComplete;
        }
        else
            response.SetRating(question, button % options + 1);
        RefreshSelection();
        if (submitting)
            SubmitRequested?.Invoke();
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
