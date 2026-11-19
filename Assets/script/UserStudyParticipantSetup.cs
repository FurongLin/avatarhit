using System;
using System.Globalization;
using UnityEngine.InputSystem;

// Reuses the study panel's keyboard, pointer and touch buttons; no EventSystem or headset keyboard is required.
public partial class UserStudy
{
    string participantNumberText = string.Empty;
    int participantNumber, sessionParticipantNumber, sessionLatinSquareRow;
    string sessionConditionOrder = string.Empty;
    bool participantSetupConfirmed;
    Keyboard participantKeyboard;

    public bool ParticipantSetupActive => stage == Stage.ParticipantSetup;
    public int ParticipantNumber => participantNumber;

    static Condition[] LatinSquareConditions(int number) => Array.ConvertAll(StudyLatinSquare.OrderFor(number),
        index => CorrectionConditions[index]);

    static string LatinSquareLetters(int number) => string.Join(" -> ",
        Array.ConvertAll(StudyLatinSquare.OrderFor(number), index => ((char)('A' + index)).ToString()));

    void ShowParticipantSetup()
    {
        EndStudyMicrophoneCheck();
        microphoneVerifiedForSession = false;
        CloseLogs();
        ClearPredefinedTrial();
        participantSetupConfirmed = false;
        participantNumberText = string.Empty;
        stage = Stage.ParticipantSetup;
        PauseGestures(true, false);
        hud.Hide();
        questionnaire.Hide();
        questionnaireWeb.Close();
        HookParticipantKeyboard();
        var rows = new[]
        {
            new StudyPanel.Row(string.Empty, new[] { new StudyPanel.Button("1"), new StudyPanel.Button("2"), new StudyPanel.Button("3") }, 0f, 48f),
            new StudyPanel.Row(string.Empty, new[] { new StudyPanel.Button("4"), new StudyPanel.Button("5"), new StudyPanel.Button("6") }, 0f, 48f),
            new StudyPanel.Row(string.Empty, new[] { new StudyPanel.Button("7"), new StudyPanel.Button("8"), new StudyPanel.Button("9") }, 0f, 48f),
            new StudyPanel.Row(string.Empty, new[] { new StudyPanel.Button("Clear"), new StudyPanel.Button("0"), new StudyPanel.Button("Delete") }, 0f, 48f)
        };
        main.ShowRows(Eye, hands, "Participant registration", ParticipantSetupBody(), rows,
            new StudyPanel.Button("Continue", "Confirm participant number (Enter / F6)", Key.F6, enabled: false),
            new StudyPanel.Button("Back", "Return to mode selection (F7)", Key.F7));
    }

    string ParticipantSetupBody()
    {
        string entered = participantNumberText.Length > 0 ? participantNumberText : "________";
        string preview = StudyLatinSquare.TryParseParticipantNumber(participantNumberText, out int number)
            ? "Latin Square row " + (StudyLatinSquare.RowFor(number) + 1).ToString(CultureInfo.InvariantCulture) +
              ": " + LatinSquareLetters(number)
            : "Enter a positive whole number to assign the condition order.";
        return "Participant number: " + entered + "\n" + preview +
            "\nA: Correct afterwards\nB: Correct on the way (no feedback)\nC: Stop and correct (feedback)";
    }

    void RefreshParticipantSetup()
    {
        main.SetBody(ParticipantSetupBody());
        main.SetButtonState(12, StudyLatinSquare.TryParseParticipantNumber(participantNumberText, out _), false);
    }

    void OnParticipantSetupPressed(int button)
    {
        if (!ParticipantSetupActive) return;
        main.RequireTouchRelease();
        if (button >= 0 && button < 9) AppendParticipantDigit((char)('1' + button));
        else if (button == 9) { participantNumberText = string.Empty; RefreshParticipantSetup(); }
        else if (button == 10) AppendParticipantDigit('0');
        else if (button == 11) DeleteParticipantDigit();
        else if (button == 12) ConfirmParticipantSetup();
        else if (button == 13) ShowModeSelector();
    }

    void AppendParticipantDigit(char digit)
    {
        if (digit < '0' || digit > '9' || participantNumberText.Length >= 10) return;
        participantNumberText += digit;
        RefreshParticipantSetup();
    }

    void DeleteParticipantDigit()
    {
        if (participantNumberText.Length > 0)
            participantNumberText = participantNumberText.Substring(0, participantNumberText.Length - 1);
        RefreshParticipantSetup();
    }

    void ConfirmParticipantSetup()
    {
        if (!ParticipantSetupActive || !StudyLatinSquare.TryParseParticipantNumber(participantNumberText, out int number)) return;
        participantNumber = number;
        participantId = "P" + number.ToString("D2", CultureInfo.InvariantCulture);
        experimentOrder = LatinSquareConditions(number);
        participantSetupConfirmed = true;
        EndParticipantSetup();
        StartExperimentIntroduction();
    }

    void HookParticipantKeyboard()
    {
        if (participantKeyboard == Keyboard.current) return;
        EndParticipantSetup();
        participantKeyboard = Keyboard.current;
        if (participantKeyboard != null) participantKeyboard.onTextInput += OnParticipantTextInput;
    }

    void EndParticipantSetup()
    {
        if (participantKeyboard != null) participantKeyboard.onTextInput -= OnParticipantTextInput;
        participantKeyboard = null;
    }

    void OnParticipantTextInput(char character)
    {
        if (ParticipantSetupActive && character >= '0' && character <= '9') AppendParticipantDigit(character);
    }

    void UpdateParticipantSetup()
    {
        if (!ParticipantSetupActive) return;
        HookParticipantKeyboard();
        if (participantKeyboard == null) return;
        if (participantKeyboard.backspaceKey.wasPressedThisFrame) DeleteParticipantDigit();
        if (participantKeyboard.enterKey.wasPressedThisFrame || participantKeyboard.numpadEnterKey.wasPressedThisFrame)
            main.Press(12);
        if (participantKeyboard.escapeKey.wasPressedThisFrame) main.Press(13);
    }

    void CaptureParticipantLogMetadata()
    {
        sessionParticipantNumber = IsDebugMode ? 0 : participantNumber;
        sessionLatinSquareRow = sessionParticipantNumber > 0 ? StudyLatinSquare.RowFor(sessionParticipantNumber) + 1 : 0;
        sessionConditionOrder = string.Join(" -> ", Array.ConvertAll(ActiveConditions(), entry => Names[(int)entry]));
    }

    string LoggedParticipantNumber => sessionParticipantNumber > 0 ? sessionParticipantNumber.ToString(CultureInfo.InvariantCulture) : string.Empty;
    string LoggedLatinSquareRow => sessionLatinSquareRow > 0 ? sessionLatinSquareRow.ToString(CultureInfo.InvariantCulture) : string.Empty;
}
