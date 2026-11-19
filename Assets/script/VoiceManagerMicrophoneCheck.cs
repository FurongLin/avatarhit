using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.InputSystem;

// A recording check uses the existing microphone and recognizer, but never enters the task command pipeline.
public partial class VoiceManager
{
    bool microphoneCheckActive, microphoneCheckPassed, microphoneCheckRecording, microphoneCheckAwaitingFinal;
    bool microphoneCheckNeedsRelease, microphoneRecoveryNeedsRelease, microphoneRecoverySuppressCallbacks;
    bool microphoneCheckCaptured;
    int microphoneCheckGeneration;
    float microphoneCheckPeak, microphoneCheckFinalDeadline;
    string microphoneCheckStatus = "Microphone check has not started.", microphoneCheckTranscript = string.Empty;
    readonly Dictionary<int, int> microphoneCheckUtterances = new Dictionary<int, int>();
    readonly HashSet<int> microphoneCheckPending = new HashSet<int>();

    public bool MicrophoneCheckPassed => microphoneCheckActive && microphoneCheckPassed && MicrophoneCheckReady;
    public bool MicrophoneCheckRecording => microphoneCheckActive && microphoneCheckRecording;
    public bool MicrophoneCheckBusy => microphoneCheckActive && (microphoneCheckRecording || microphoneCheckAwaitingFinal);
    public bool MicrophoneCheckReady => microphoneCheckActive && speechEngine == SpeechEngine.Whisper &&
        whisper != null && whisper.isActiveAndEnabled && whisper.IsListening;
    public string MicrophoneCheckStatus => microphoneCheckActive && !MicrophoneCheckReady
        ? whisper != null ? "Microphone / speech service is not ready: " + whisper.Status : "Microphone input is not initialized."
        : microphoneCheckStatus;
    public string MicrophoneCheckTranscript => microphoneCheckTranscript;
    public string MicrophoneDevice => whisper != null ? whisper.MicrophoneInUse : string.Empty;
    public float MicrophoneCheckLevel => whisper != null ? whisper.InputLevel : 0f;
    public float MicrophoneCheckPeak => microphoneCheckRecording && whisper != null
        ? Mathf.Max(microphoneCheckPeak, whisper.TalkPeak) : microphoneCheckPeak;

    public void BeginMicrophoneCheck()
    {
        microphoneCheckActive = true;
        CancelPendingSpeech("discarded-before-microphone-check");
        ResetMicrophoneCheckAttempt("Release the triggers / F8, then hold one and say a short sentence.");
        questionnaireInputPaused = typingBeforeQuestionnaire = false;
        CloseTyping();
        KeyboardCaptured = true;
        if (speechEngine != SpeechEngine.Whisper)
        {
            microphoneCheckStatus = "This check requires the configured Whisper speech input.";
            LogMicrophoneCheck("mic_check_unavailable", microphoneCheckStatus);
            return;
        }
        RestartMicrophoneCapture();
        LogMicrophoneCheck("mic_check_begin", "Hold either trigger or F8; test speech is not a task command.");
    }

    public void EndMicrophoneCheck()
    {
        if (!microphoneCheckActive) return;
        LogMicrophoneCheck("mic_check_end", microphoneCheckPassed ? "Check accepted by participant." : "Check closed without a pass.");
        ResetMicrophoneCheckAttempt("Microphone check ended.");
        // Stop every pending check request before task input can resume. The callback IDs also remain quarantined.
        RestartMicrophoneCapture();
        microphoneCheckActive = false;
        microphoneRecoveryNeedsRelease = true;
        KeyboardCaptured = false;
    }

    // Teardown must not open a new recording or start coroutines on objects being destroyed.
    public void CancelMicrophoneCheck()
    {
        if (!microphoneCheckActive) return;
        CancelPendingSpeech("discarded-during-microphone-check-shutdown");
        reopenMicrophoneAt = -1f;
        reopenReason = string.Empty;
        DisableMicrophoneCheck();
        KeyboardCaptured = false;
    }

    public void RetryMicrophoneCheck()
    {
        if (!microphoneCheckActive) return;
        ResetMicrophoneCheckAttempt("Reopening the microphone. Release the triggers / F8 before trying again.");
        RestartMicrophoneCapture();
        LogMicrophoneCheck("mic_check_retry", "Same configured microphone; previous check results invalidated.");
    }

    // Mid-trial recovery deliberately does not call SceneVision, release a toy, resume or cancel a robot task.
    public void RetryMicrophone()
    {
        if (microphoneCheckActive) { RetryMicrophoneCheck(); return; }
        if (speechEngine != SpeechEngine.Whisper)
        {
            Log("microphone_retry_unavailable", "The configured speech engine is not Whisper.");
            return;
        }
        RestartMicrophoneCapture();
        microphoneRecoveryNeedsRelease = true;
        Log("microphone_retry", "Reconnecting the configured microphone and Whisper; robot task unchanged.");
    }

    void RestartMicrophoneCapture()
    {
        microphoneRecoverySuppressCallbacks = true;
        try
        {
            CancelPendingSpeech("discarded-before-microphone-retry");
            reopenMicrophoneAt = -1f;
            stoppedWhileSpeaking = false;
            triggerUntil = -1f;
            talkHeld = talkRefused = false;
            talkControllers = OVRInput.Controller.None;
            StopBuzz();
            if (speechEngine != SpeechEngine.Whisper) return;
            SetupWhisper();
            whisper.Talking = false;
            whisper.PushToTalk = true;
            whisper.MuteUnlessTalking = true;
            whisper.Restart();
        }
        finally
        {
            whisperSegmentsInFlight = whisperSegmentsToDiscard = 0;
            ClearSpeechBuffer();
            microphoneRecoverySuppressCallbacks = false;
        }
    }

    void ResetMicrophoneCheckAttempt(string status)
    {
        microphoneCheckGeneration++;
        microphoneCheckPassed = microphoneCheckRecording = microphoneCheckAwaitingFinal = microphoneCheckCaptured = false;
        microphoneCheckNeedsRelease = true;
        microphoneCheckPeak = 0f;
        microphoneCheckFinalDeadline = -1f;
        microphoneCheckTranscript = string.Empty;
        microphoneCheckStatus = status;
        microphoneCheckPending.Clear();
        if (whisper != null) whisper.Talking = false;
    }

    void InvalidateMicrophoneCheck(string reason)
    {
        if (!microphoneCheckActive) return;
        ResetMicrophoneCheckAttempt(reason);
        LogMicrophoneCheck("mic_check_invalidated", reason);
    }

    void OnMicrophoneCaptureRestarting()
    {
        if (microphoneCheckActive && !microphoneRecoverySuppressCallbacks)
            InvalidateMicrophoneCheck("The microphone was reopened. Release the triggers / F8 and test it again.");
    }

    void OnMicrophoneCheckHeadsetRemoved()
    {
        InvalidateMicrophoneCheck("The headset was removed. Put it back on and test the microphone again.");
    }

    bool MicrophoneCheckButtonHeld(bool panelButtonsCount)
    {
        bool held = Keyboard.current != null && Keyboard.current.f8Key.isPressed;
        foreach (OVRInput.Controller controller in TalkControllers)
            held |= OVRInput.Get(OVRInput.Button.PrimaryIndexTrigger, controller) &&
                (panelButtonsCount || pointers == null || !pointers.PressesButton(controller));
        return held;
    }

    bool UpdateMicrophoneCheck()
    {
        if (!microphoneCheckActive) return false;
        KeyboardCaptured = true;
        if (whisper != null)
        {
            whisper.PushToTalk = true;
            whisper.MuteUnlessTalking = true;
        }
        UpdateMicrophoneReopen();
        if (microphoneCheckAwaitingFinal && microphoneCheckFinalDeadline >= 0f &&
            Time.realtimeSinceStartup > microphoneCheckFinalDeadline)
        {
            InvalidateMicrophoneCheck("The speech service did not return the final words. Retry the microphone / speech connection.");
            return true;
        }
        bool held = MicrophoneCheckButtonHeld(false);
        if (microphoneCheckNeedsRelease)
        {
            if (!MicrophoneCheckButtonHeld(true)) microphoneCheckNeedsRelease = false;
            return true;
        }
        if (!MicrophoneCheckReady)
        {
            if (microphoneCheckRecording)
                InvalidateMicrophoneCheck("Audio input stopped. Wait until the microphone / speech service is ready.");
            if (held) microphoneCheckNeedsRelease = true;
            return true;
        }
        if (held && !microphoneCheckRecording)
        {
            if (microphoneCheckAwaitingFinal)
            {
                microphoneCheckNeedsRelease = true;
                return true;
            }
            // Each fresh press is a new check attempt; an older reply cannot pass this press.
            ResetMicrophoneCheckAttempt("Listening... speak while holding, then release.");
            microphoneCheckNeedsRelease = false;
            microphoneCheckRecording = true;
            whisper.Talking = true;
            LogMicrophoneCheck("mic_check_recording", "A fresh check press started.");
        }
        else if (!held && microphoneCheckRecording)
        {
            microphoneCheckPeak = Mathf.Max(microphoneCheckPeak, whisper.TalkPeak);
            microphoneCheckRecording = false;
            whisper.Talking = false;
            microphoneCheckAwaitingFinal = microphoneCheckPending.Count > 0;
            microphoneCheckFinalDeadline = Time.realtimeSinceStartup + Mathf.Max(15f, requestTimeoutSeconds + 5f);
            microphoneCheckStatus = microphoneCheckAwaitingFinal ? "Transcribing the microphone check..."
                : microphoneCheckPassed ? "Microphone check passed. Confirm the words, then continue."
                : "No microphone samples were captured. Hold a trigger while speaking, or retry the microphone.";
            LogMicrophoneCheck("mic_check_released", "Check press released.");
        }
        return true;
    }

    bool WaitForMicrophoneRecoveryRelease()
    {
        if (!microphoneRecoveryNeedsRelease) return false;
        if (!MicrophoneCheckButtonHeld(true)) microphoneRecoveryNeedsRelease = false;
        if (whisper != null) whisper.Talking = false;
        return true;
    }

    bool HandleMicrophoneCheckSpeechStarted()
    {
        if (microphoneRecoverySuppressCallbacks) return true;
        if (!microphoneCheckActive) return false;
        int id = whisper != null ? whisper.CallbackUtteranceId : 0;
        bool valid = id > 0 && microphoneCheckRecording && !microphoneCheckNeedsRelease;
        if (id > 0) microphoneCheckUtterances[id] = valid ? microphoneCheckGeneration : -1;
        if (valid)
        {
            microphoneCheckCaptured = true;
            microphoneCheckPending.Add(id);
        }
        LogMicrophoneCheck(valid ? "mic_check_capture_started" : "mic_check_discarded", valid ? "Current press captured microphone frames." : "Capture did not begin in the current check press.");
        return true;
    }

    bool HandleMicrophoneCheckPartial(string text)
    {
        if (microphoneRecoverySuppressCallbacks) return true;
        int id = whisper != null ? whisper.CallbackUtteranceId : 0;
        if (!microphoneCheckActive && !microphoneCheckUtterances.ContainsKey(id)) return false;
        bool valid = microphoneCheckActive && microphoneCheckUtterances.TryGetValue(id, out int generation) && generation == microphoneCheckGeneration;
        LogMicrophoneCheck(valid ? "mic_check_partial" : "mic_check_discarded", "Partial text never passes the check or controls the robot.", text);
        return true;
    }

    bool HandleMicrophoneCheckFinal(string text)
    {
        if (microphoneRecoverySuppressCallbacks) return true;
        int id = whisper != null ? whisper.CallbackUtteranceId : 0;
        if (!microphoneCheckActive && !microphoneCheckUtterances.ContainsKey(id)) return false;
        bool current = microphoneCheckActive && microphoneCheckUtterances.TryGetValue(id, out int generation) &&
            generation == microphoneCheckGeneration && microphoneCheckCaptured;
        microphoneCheckPending.Remove(id);
        if (!current)
        {
            LogMicrophoneCheck("mic_check_discarded", "A result from an earlier check / press was isolated.", text);
            return true;
        }
        microphoneCheckAwaitingFinal = !microphoneCheckRecording && microphoneCheckPending.Count > 0;
        float peak = whisper.CallbackPeak;
        microphoneCheckPeak = Mathf.Max(microphoneCheckPeak, peak);
        bool signal = peak >= Mathf.Max(SilentMicrophoneLevel, whisper.minLevel);
        bool hasWords = !string.IsNullOrWhiteSpace(text);
        bool failedRequest = !string.IsNullOrEmpty(whisper.CallbackError);
        if (signal && hasWords && !failedRequest)
        {
            microphoneCheckPassed = true;
            microphoneCheckTranscript += (microphoneCheckTranscript.Length > 0 ? "\n" : string.Empty) + text.Trim();
            microphoneCheckStatus = "Microphone check passed. Confirm the words, then continue.";
            LogMicrophoneCheck("mic_check_passed", "Current captured speech has sufficient level and a non-empty final transcription.", text);
        }
        else
        {
            // A long press may contain several Whisper segments. One later empty segment does not erase the
            // valid final words and level already captured during that same press.
            if (!microphoneCheckPassed)
                microphoneCheckStatus = failedRequest ? "Speech transcription failed: " + whisper.CallbackError
                    : !MicrophoneCheckReady ? "The microphone / speech service is not ready: " + whisper.Status
                    : !signal ? "The microphone received little or no sound. Check its input / mute setting, then retry."
                    : "Sound was captured but no words were recognized. Hold a trigger, say a short sentence, and release.";
            LogMicrophoneCheck("mic_check_failed", failedRequest ? "transcription-request-failed: " + whisper.CallbackError
                : !signal ? "insufficient-recorded-level" : "empty-final-transcription", text);
        }
        return true;
    }

    void LogMicrophoneCheck(string kind, string detail, string text = null)
    {
        Log(kind, JsonConvert.SerializeObject(new
        {
            generation = microphoneCheckGeneration,
            utterance_id = whisper != null ? whisper.CallbackUtteranceId : 0,
            device = MicrophoneDevice, detail, text = text ?? string.Empty,
            peak = MicrophoneCheckPeak, level = MicrophoneCheckLevel,
            ready = MicrophoneCheckReady, passed = microphoneCheckPassed
        }));
    }

    void DisableMicrophoneCheck()
    {
        if (!microphoneCheckActive) return;
        ResetMicrophoneCheckAttempt("Microphone check interrupted.");
        microphoneCheckActive = false;
        microphoneRecoveryNeedsRelease = true;
    }
}
