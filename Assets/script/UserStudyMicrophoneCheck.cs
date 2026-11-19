using UnityEngine;
using UnityEngine.InputSystem;

// One preflight per registered Experiment session. Calibration speech never becomes a robot command.
public partial class UserStudy
{
    bool microphoneVerifiedForSession;
    float nextMicrophonePanelUpdate;
    string microphonePanelText;

    public bool MicrophoneCheckActive => stage == Stage.MicrophoneCheck;

    const string MicrophoneRecoveryInstructions =
        "No sound was detected. Lift the headset off your face for a moment, then put it back on. " +
        "Check the headset and Windows input are not muted. Select Retry microphone, hold a trigger and speak again. " +
        "If it stays silent, reconnect Quest Link or ask the researcher.";

    bool MicrophoneCheckCanContinue => voice != null && voice.MicrophoneCheckPassed &&
        !voice.MicrophoneCheckRecording && !voice.MicrophoneCheckBusy;

    void ShowStudyMicrophoneCheck()
    {
        stage = Stage.MicrophoneCheck;
        microphoneVerifiedForSession = false;
        PauseGestures(true, false);
        hud.Hide();
        voice?.BeginMicrophoneCheck();
        microphonePanelText = MicrophoneCheckBody();
        nextMicrophonePanelUpdate = 0f;
        main.pressDelaySeconds = Settings.buttonDelaySeconds;
        main.Show(Eye, hands, "Microphone check", microphonePanelText,
            new StudyPanel.Button("Continue", "Confirm the words above are yours (F6)", Key.F6, enabled: false),
            new StudyPanel.Button("Retry microphone", "Reopen the microphone and test again (F7)", Key.F7, enabled: voice != null),
            new StudyPanel.Button("Back", "Return to participant registration (F9)", Key.F9));
        Log("microphone_check_opened", "A fresh recording and final transcription are required before the experiment.");
    }

    void EndStudyMicrophoneCheck()
    {
        voice?.EndMicrophoneCheck();
        microphonePanelText = null;
    }

    void OnStudyMicrophoneCheckPressed(int button)
    {
        if (!MicrophoneCheckActive) return;
        main.RequireTouchRelease();
        if (button == 0)
        {
            // Button dispatch is delayed. Recheck the evidence after a retry, device reopen or another recording.
            if (!MicrophoneCheckCanContinue) return;
            microphoneVerifiedForSession = true;
            microphoneNotice = false;
            Log("microphone_check_confirmed", "Participant confirmed the new recording and transcription; input=" + voice.MicrophoneDevice);
            EndStudyMicrophoneCheck();
            Log("experiment_introduction", "order=" + string.Join(" -> ", System.Array.ConvertAll(experimentOrder, entry => Names[(int)entry])));
            ShowExperimentIntroduction();
        }
        else if (button == 1)
        {
            voice?.RetryMicrophoneCheck();
            microphoneVerifiedForSession = false;
            nextMicrophonePanelUpdate = 0f;
            UpdateStudyMicrophoneCheck();
        }
        else if (button == 2)
        {
            Log("microphone_check_cancelled", "Returned to participant registration before any trial.");
            EndStudyMicrophoneCheck();
            ShowParticipantSetup();
        }
    }

    void UpdateStudyMicrophoneCheck()
    {
        if (!MicrophoneCheckActive || main == null || Time.unscaledTime < nextMicrophonePanelUpdate) return;
        nextMicrophonePanelUpdate = Time.unscaledTime + .15f;
        string text = MicrophoneCheckBody();
        // SetContent would restart the panel's button delay at every meter update.
        if (text != microphonePanelText) { microphonePanelText = text; main.SetBody(text); }
        main.SetButtonState(0, MicrophoneCheckCanContinue, false);
        main.SetButtonState(1, voice != null && !voice.MicrophoneCheckRecording, false);
    }

    string MicrophoneCheckBody()
    {
        string device = voice != null ? voice.MicrophoneDevice : string.Empty;
        string status = voice != null ? voice.MicrophoneCheckStatus : "Voice input is unavailable. Please ask the researcher.";
        string heard = voice != null ? voice.MicrophoneCheckTranscript : string.Empty;
        int bars = Mathf.Clamp(Mathf.CeilToInt((voice != null ? voice.MicrophoneCheckLevel : 0f) * 200f), 0, 10);
        return "Hold either trigger (or F8), say \"Microphone check\", then release.\n\n" +
            "Input: " + (string.IsNullOrEmpty(device) ? "Waiting for a microphone" : MicrophonePanelValue(device, 80)) + "\n" +
            "Input level: [" + new string('|', bars) + new string('.', 10 - bars) + "]\n" +
            "Status: " + MicrophonePanelValue(status) + "\n" +
            "Heard: " + (string.IsNullOrWhiteSpace(heard) ? "No confirmed words yet" : MicrophonePanelValue(heard)) + "\n\n" +
            "No sound? Lift the headset off briefly and put it back on. Check headset / Windows mute, then select Retry microphone. " +
            "If still silent, reconnect Quest Link or ask the researcher.";
    }

    static string MicrophonePanelValue(string value, int maximum = 120)
    {
        string text = (value ?? string.Empty).Replace('<', '〈').Replace('>', '〉').Replace('\r', ' ').Replace('\n', ' ');
        return text.Length > maximum ? text.Substring(0, maximum) + "..." : text;
    }
}
