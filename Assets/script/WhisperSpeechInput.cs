using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

// Local speech recognition with Whisper (WhisperServer/whisper_server.py: faster-whisper, int8 on the CPU).
// Captures the microphone, cuts an utterance at a pause with an energy detector and sends each utterance to
// the local server, which it starts when it is not running. With PushToTalk, an utterance is instead what is said
// while Talking is set (VoiceManager: while a trigger is held), and nothing else is heard; with MuteUnlessTalking the
// microphone's sound is moreover zero (volume 0) whenever Talking is not set. Every SpeechStarted is followed by exactly
// one Transcribed, with an empty string when the utterance held no words; while the utterance goes on,
// PartialTranscribed gives quick guesses at the words so far. The WAV for the server is made on a worker thread.
[DisallowMultipleComponent]
public class WhisperSpeechInput : MonoBehaviour
{
    [Header("Whisper server")]
    public string serverUrl = "http://127.0.0.1:8970";
    [Tooltip("Start WhisperServer/whisper_server.py when the server is not running. It keeps running after Play " +
        "mode so the next session starts at once; Tools/Voice/Stop Whisper Server ends it.")]
    public bool startServerIfNeeded = true;
    [Tooltip("Python launcher used to start the server.")]
    public string pythonCommand = "py";
    [Tooltip("On this PC (CPU, int8): small.en about 1.5 s per sentence and 0.4 GB of memory; medium.en 3.9 s and " +
        "0.9 GB; large-v3-turbo 4.7 s and 0.9 GB. Each model is downloaded once.")]
    public string model = "small.en";
    [Tooltip("Words the speech is likely to contain. Whisper spells them correctly far more often " +
        "(Leon instead of Lee-on, car instead of card).")]
    [TextArea(2, 6)]
    public string vocabularyPrompt = "Leon, put the pink teddy bear into box number two. Leon, move the brown bear next to " +
        "box seven into box twelve. Robot, toy car, train, duck, apple, ball, block, brick, cup, bottle, plate, crayons, " +
        "flashlight, airplane, dominoes, spinning top.";

    [Header("Microphone")]
    [Tooltip("Part of the microphone name to use. Empty: in the Quest over Link its own microphone (Headset Microphone " +
        "below), elsewhere (XR Simulator, flat window) the system default. The headset microphone hears only its wearer " +
        "(Meta's noise suppression treats other voices as noise); to hear everyone in the room, enter a room microphone, " +
        "e.g. Realtek for this laptop's microphone array.")]
    public string microphoneName = "";
    [Tooltip("With no microphone name, the headset uses the first microphone whose name contains this; with Quest Link " +
        "it is \"Headset Microphone (Oculus Virtual Audio Device)\".")]
    public string headsetMicrophone = "Oculus";

    [Header("Utterance detection")]
    [Tooltip("Silence that ends an utterance, in seconds; with push to talk, letting go of the trigger does instead.")]
    public float endSilence = 1.0f;
    [Tooltip("Shorter sounds (clicks, coughs) are ignored, in seconds.")]
    public float minSpeech = 0.3f;
    public float maxUtterance = 15f;
    [Tooltip("Speech must be this many times louder than the background noise.")]
    public float sensitivity = 3f;
    [Tooltip("Lowest level (RMS, 0-1) that can count as speech.")]
    public float minLevel = 0.01f;
    [Tooltip("While someone speaks, transcribe what was said so far about this often, in seconds (quickly, without " +
        "beam search): the words show as they are spoken, and a \"stop\" acts before the sentence ends. 0: whole " +
        "utterances only.")]
    public float partialInterval = 0.5f;

    public event Action SpeechStarted;
    public event Action<string> Transcribed;
    // The words so far of the utterance being spoken; its Transcribed follows with the whole, more careful text.
    public event Action<string> PartialTranscribed;
    // Identity and captured level for the synchronous callback currently being delivered. These stay attached to
    // their original utterance when another press starts before a transcription returns.
    public int CallbackUtteranceId { get; private set; }
    public float CallbackPeak { get; private set; }
    public string CallbackError { get; private set; } = string.Empty;
    public event Action CaptureRestarting;

    // Set by VoiceManager: with PushToTalk, an utterance starts when Talking is set (with the moment of sound just
    // before) and ends a moment after it is cleared, pauses included; no other sound is sent.
    public bool PushToTalk { get; set; }
    // Set by VoiceManager (the study's "microphone always open"): the microphone stays open, but its sound counts as
    // silence except while Talking and the moment after it, which holds the end of the last word.
    public bool MuteUnlessTalking { get; set; }
    public bool Talking
    {
        get => talking;
        set { if (value && !talking) TalkPeak = 0f; talking = value; }
    }
    // The loudest the microphone heard since Talking was last set. Near zero after the user spoke means the microphone
    // gives no sound at all (over Link, the headset microphone at times, until Link reconnects).
    public float TalkPeak { get; private set; }
    public bool IsListening => recording && serverReady;
    public bool IsSpeaking => speaking;
    public bool IsTranscribing => pendingRequests > 0;
    public string Status { get; private set; } = "Starting Whisper...";
    // The microphone in use and how loud it hears, against the level that counts as speech, for a live meter.
    public string MicrophoneInUse => recording ? device ?? "system default" : string.Empty;
    public float InputLevel { get; private set; }
    // How loud the microphone itself is while nobody talks (before MuteUnlessTalking), slowly averaged: for telling a
    // silent headset microphone (near 0.00002 over Link after the headset slept) from a quiet room in the logs.
    public float IdleLevel { get; private set; }
    public float SpeechLevel => Mathf.Max(minLevel, noiseFloor * sensitivity);

    const int TargetRate = 16000, ClipSeconds = 20;
    // Pre-roll: the start of a word said just before the trigger is pressed (or before it was loud enough) still counts.
    const float PreRollSeconds = 0.5f, KeptTrailingSilence = 0.3f;
    // With push to talk the trigger already says this is speech: a short word ("stop", "no") is enough, not minSpeech.
    const float MinPushSpeech = 0.1f, MinPartialSpeech = 0.15f;
    // With push to talk, recording goes on this long after the trigger is let go: the last word often ends just after.
    const float ReleaseTailSeconds = 0.25f;
    static readonly string[] Hallucinations = { "thank you", "thanks for watching", "thank you for watching", "you", "bye" };

    AudioClip clip;
    string device;
    int sampleRate = TargetRate, readPosition, loudFrames, pendingRequests;
    float[] frame = new float[TargetRate / 50];
    readonly List<float> utterance = new List<float>();
    readonly Queue<float[]> preRoll = new Queue<float[]>();
    bool recording, serverReady, speaking, talking, partialInFlight;
    float silence, speechTime, releasedFor, noiseFloor = 0.005f, sincePartial;
    // Utterances are numbered as they start; a partial transcript is dropped once its utterance has its final one.
    int utteranceNumber, finishedThrough;
    float utterancePressPeak;
    readonly Dictionary<int, float> pendingUtterancePeaks = new Dictionary<int, float>();

    void OnEnable() => StartCoroutine(Run());

    void OnDisable()
    {
        CaptureRestarting?.Invoke();
        StopAllCoroutines();
        StopMicrophone();
        partialInFlight = false;
        finishedThrough = utteranceNumber;
        // Close an open utterance and any request still in flight, so listeners are not left waiting.
        if (speaking) { speaking = false; PublishTranscription(string.Empty, utteranceNumber, utterancePressPeak); }
        foreach (var pending in new List<KeyValuePair<int, float>>(pendingUtterancePeaks))
            PublishTranscription(string.Empty, pending.Key, pending.Value);
        pendingUtterancePeaks.Clear();
        pendingRequests = 0;
    }

    public void Restart()
    {
        if (!isActiveAndEnabled) return;
        OnDisable();
        StartCoroutine(Run());
    }

    // The microphone closed and opened again, keeping the server (VoiceManager: when the headset is put on, or a press
    // brought no sound). An utterance being heard ends without words.
    public void ReopenMicrophone()
    {
        if (!isActiveAndEnabled || !recording) return;
        CaptureRestarting?.Invoke();
        if (speaking)
        {
            speaking = false;
            finishedThrough = utteranceNumber;
            PublishTranscription(string.Empty, utteranceNumber, utterancePressPeak);
        }
        StopMicrophone();
        StartMicrophone();
    }

    IEnumerator Run()
    {
        yield return EnsureServer();
        if (serverReady) StartMicrophone();
    }

    // ---------- Server ----------

    IEnumerator EnsureServer()
    {
        Status = "Connecting to Whisper...";
        string runningModel = null;
        yield return CheckHealth(name => runningModel = name);
        if (serverReady && runningModel != model)
        {
            // Another model is loaded: replace it with the one chosen here.
            Debug.Log("[Whisper] Server runs " + runningModel + "; restarting it with " + model + ".");
            yield return Post("/shutdown", new byte[0], null);
            serverReady = false;
            yield return new WaitForSecondsRealtime(1.5f);
        }
        if (serverReady) { Debug.Log("[Whisper] Using the running server (" + model + ")."); yield break; }
        if (!startServerIfNeeded)
        {
            Status = "Whisper server is not running: start WhisperServer/start_whisper_server.bat";
            yield break;
        }
        if (!StartServerProcess()) yield break;
        // The first start of a model downloads it once; later starts take a few seconds.
        float deadline = Time.realtimeSinceStartup + 600f;
        while (!serverReady && Time.realtimeSinceStartup < deadline)
        {
            Status = "Loading Whisper " + model + "...";
            yield return new WaitForSecondsRealtime(1f);
            yield return CheckHealth(null);
        }
        if (serverReady) Debug.Log("[Whisper] Server ready (" + model + ").");
        else Status = "Whisper server did not start: see WhisperServer/server.log";
    }

    IEnumerator CheckHealth(Action<string> reportModel)
    {
        using (UnityWebRequest request = UnityWebRequest.Get(serverUrl.TrimEnd('/') + "/health"))
        {
            request.timeout = 2;
            yield return request.SendWebRequest();
            serverReady = request.result == UnityWebRequest.Result.Success;
            if (serverReady && reportModel != null)
            {
                try { reportModel(JObject.Parse(request.downloadHandler.text).Value<string>("model")); }
                catch (Exception) { reportModel(null); }
            }
        }
    }

    bool StartServerProcess()
    {
        string folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "WhisperServer"));
        string script = Path.Combine(folder, "whisper_server.py");
        if (!File.Exists(script))
        {
            Status = "Missing " + script;
            return false;
        }
        int port = new Uri(serverUrl).Port;
        // cmd keeps the server's output in server.log; the server outlives Play mode on purpose.
        string arguments = "/c " + pythonCommand + " \"" + script + "\" --model " + model + " --port " + port +
            " > \"" + Path.Combine(folder, "server.log") + "\" 2>&1";
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = folder
            });
            Debug.Log("[Whisper] Starting the server: " + pythonCommand + " whisper_server.py --model " + model);
            return true;
        }
        catch (Exception exception)
        {
            Status = "Could not start the Whisper server: " + exception.Message;
            Debug.LogWarning("[Whisper] " + Status);
            return false;
        }
    }

    IEnumerator Post(string path, byte[] body, Action<UnityWebRequest> done)
    {
        using (var request = new UnityWebRequest(serverUrl.TrimEnd('/') + path, "POST"))
        {
            request.uploadHandler = new UploadHandlerRaw(body);
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "audio/wav");
            request.timeout = 60;
            yield return request.SendWebRequest();
            done?.Invoke(request);
        }
    }

    // ---------- Microphone ----------

    void StartMicrophone()
    {
        if (Microphone.devices.Length == 0)
        {
            Status = "No microphone found";
            Debug.LogWarning("[Whisper] No microphone found.");
            return;
        }
        device = FindMicrophone(microphoneName);
        if (device == null && !string.IsNullOrWhiteSpace(microphoneName))
            Debug.LogWarning("[Whisper] No microphone contains \"" + microphoneName + "\"; using the system default.");
        // In the headset the user speaks into its microphone, while Windows' default is often the laptop's, metres away.
        if (device == null && string.IsNullOrWhiteSpace(microphoneName) && InQuestOverLink())
            device = FindMicrophone(headsetMicrophone);
        Microphone.GetDeviceCaps(device, out int minRate, out int maxRate);
        sampleRate = minRate == 0 && maxRate == 0 ? TargetRate : Mathf.Clamp(TargetRate, minRate, maxRate);
        clip = Microphone.Start(device, true, ClipSeconds, sampleRate);
        if (clip == null)
        {
            Status = "Could not open the microphone";
            return;
        }
        frame = new float[sampleRate / 50];   // 20 ms
        readPosition = 0;
        recording = true;
        Status = "Listening";
        Debug.Log("[Whisper] Microphone: " + (device ?? "system default") + " at " + sampleRate + " Hz. Available: " +
            string.Join(", ", Microphone.devices));
    }

    static string FindMicrophone(string part)
    {
        if (string.IsNullOrWhiteSpace(part)) return null;
        foreach (string name in Microphone.devices)
            if (name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) return name;
        return null;
    }

    // Running on Meta's PC runtime, i.e. a Quest over Link: not the XR Simulator, whose runtime has another name, nor a flat
    // window, where no runtime is loaded. The microphone opens before the headset is acquired, so this does not wait for it.
    static bool InQuestOverLink()
    {
        string runtime = UnityEngine.XR.OpenXR.OpenXRRuntime.name;
        return !string.IsNullOrEmpty(runtime) && runtime.IndexOf("Oculus", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    void StopMicrophone()
    {
        if (recording) Microphone.End(device);
        recording = false;
        clip = null;
        preRoll.Clear();
        loudFrames = 0;
        InputLevel = 0f;
    }

    void Update()
    {
        if (!recording || clip == null) return;
        int position = Microphone.GetPosition(device);
        if (position < 0) return;
        int available = position - readPosition;
        if (available < 0) available += clip.samples;
        while (available >= frame.Length)
        {
            ReadFrame();
            available -= frame.Length;
            ProcessFrame();
        }
    }

    void ReadFrame()
    {
        int first = Mathf.Min(frame.Length, clip.samples - readPosition);
        if (first == frame.Length) clip.GetData(frame, readPosition);
        else
        {
            // The looping clip wrapped around: read its end, then its start.
            var tail = new float[first];
            var head = new float[frame.Length - first];
            clip.GetData(tail, readPosition);
            clip.GetData(head, 0);
            tail.CopyTo(frame, 0);
            head.CopyTo(frame, first);
        }
        readPosition = (readPosition + frame.Length) % clip.samples;
    }

    void ProcessFrame()
    {
        if (!talking)
        {
            float rawSum = 0f;
            foreach (float sample in frame) rawSum += sample * sample;
            IdleLevel = Mathf.Lerp(IdleLevel, Mathf.Sqrt(rawSum / frame.Length), 0.02f);
        }
        // Muted: as if the volume were 0, so neither noise nor other people's voices reach the detector or the server.
        if (MuteUnlessTalking && !talking && !(speaking && releasedFor < ReleaseTailSeconds))
            Array.Clear(frame, 0, frame.Length);
        float sum = 0f;
        foreach (float sample in frame) sum += sample * sample;
        float level = Mathf.Sqrt(sum / frame.Length);
        bool loud = level > SpeechLevel;
        // Peaks hold briefly, so a meter can show them.
        InputLevel = Mathf.Max(level, InputLevel * 0.9f);
        if (talking)
            TalkPeak = Mathf.Max(TalkPeak, level);
        float frameTime = frame.Length / (float)sampleRate;
        if (!speaking)
        {
            // Follow the room noise while nobody speaks.
            noiseFloor = Mathf.Lerp(noiseFloor, level, loud ? 0.002f : 0.05f);
            preRoll.Enqueue((float[])frame.Clone());
            while (preRoll.Count * frameTime > PreRollSeconds) preRoll.Dequeue();
            loudFrames = loud ? loudFrames + 1 : 0;
            // 60 ms of sound starts an utterance; with push to talk, the trigger does.
            if (PushToTalk ? !Talking : loudFrames < 3) return;
            speaking = true;
            silence = releasedFor = sincePartial = 0f;
            utterancePressPeak = talking ? level : 0f;
            speechTime = loudFrames * frameTime;
            utterance.Clear();
            foreach (float[] earlier in preRoll) utterance.AddRange(earlier);
            preRoll.Clear();
            utteranceNumber++;
            CallbackUtteranceId = utteranceNumber;
            CallbackPeak = utterancePressPeak;
            CallbackError = string.Empty;
            SpeechStarted?.Invoke();
            return;
        }
        utterance.AddRange(frame);
        if (talking) utterancePressPeak = Mathf.Max(utterancePressPeak, level);
        if (loud) { silence = 0f; speechTime += frameTime; }
        else silence += frameTime;
        releasedFor = PushToTalk && !Talking ? releasedFor + frameTime : 0f;
        bool ended = PushToTalk ? releasedFor >= ReleaseTailSeconds : silence >= endSilence;
        if (ended || utterance.Count >= maxUtterance * sampleRate) { FinishUtterance(); return; }
        // The words so far, one request at a time; the server takes them in turn with the final one.
        sincePartial += frameTime;
        if (partialInterval > 0f && !partialInFlight && sincePartial >= partialInterval && speechTime >= MinPartialSpeech)
        {
            sincePartial = 0f;
            StartCoroutine(TranscribePartial(utterance.ToArray(), utteranceNumber));
        }
    }

    void FinishUtterance()
    {
        speaking = false;
        loudFrames = 0;
        if (speechTime < (PushToTalk ? Mathf.Min(minSpeech, MinPushSpeech) : minSpeech))
        {
            finishedThrough = utteranceNumber;
            PublishTranscription(string.Empty, utteranceNumber, utterancePressPeak);
            return;
        }
        int keep = Mathf.Clamp(utterance.Count - Mathf.FloorToInt(Mathf.Max(0f, silence - KeptTrailingSilence) * sampleRate), 0, utterance.Count);
        StartCoroutine(Transcribe(utterance.GetRange(0, keep).ToArray(), keep / (float)sampleRate, utteranceNumber, utterancePressPeak));
    }

    IEnumerator Transcribe(float[] samples, float seconds, int number, float pressPeak)
    {
        pendingRequests++;
        pendingUtterancePeaks[number] = pressPeak;
        float started = Time.realtimeSinceStartup;
        byte[] wav = null;
        yield return Encode(samples, result => wav = result);
        string text = null;
        string failure = string.Empty;
        yield return Recognize(wav, false, result => text = result, error => failure = error);
        pendingRequests = Mathf.Max(0, pendingRequests - 1);
        pendingUtterancePeaks.Remove(number);
        finishedThrough = Mathf.Max(finishedThrough, number);
        Debug.Log("[Whisper] " + seconds.ToString("F1") + " s of speech -> " + (Time.realtimeSinceStartup - started).ToString("F2") +
            " s: \"" + text + "\"");
        PublishTranscription(text ?? string.Empty, number, pressPeak, failure);
    }

    IEnumerator TranscribePartial(float[] samples, int number)
    {
        partialInFlight = true;
        byte[] wav = null;
        yield return Encode(samples, result => wav = result);
        string text = null;
        yield return Recognize(wav, true, result => text = result);
        partialInFlight = false;
        if (number > finishedThrough && !string.IsNullOrEmpty(text))
        {
            CallbackUtteranceId = number;
            CallbackPeak = number == utteranceNumber ? utterancePressPeak : 0f;
            CallbackError = string.Empty;
            PartialTranscribed?.Invoke(text);
        }
    }

    void PublishTranscription(string text, int number, float peak, string error = null)
    {
        CallbackUtteranceId = number;
        CallbackPeak = peak;
        CallbackError = error ?? string.Empty;
        Transcribed?.Invoke(text);
    }

    // The text of a WAV, empty for silence or noise; quick decodes greedily (for partial transcripts).
    IEnumerator Recognize(byte[] wav, bool quick, Action<string> done, Action<string> failed = null)
    {
        string query = "/transcribe?language=en" + (quick ? "&beam=1" : string.Empty) +
            "&prompt=" + UnityWebRequest.EscapeURL(vocabularyPrompt ?? "");
        yield return Post(query, wav, request =>
        {
            if (request.result != UnityWebRequest.Result.Success)
            {
                failed?.Invoke(request.error ?? "The transcription request failed.");
                Debug.LogWarning("[Whisper] Transcription failed: " + request.error + " " + request.downloadHandler?.text);
                serverReady = request.result != UnityWebRequest.Result.ConnectionError;
                if (!serverReady) Status = "Whisper server stopped: use Resume Voice to restart it";
                done(string.Empty);
                return;
            }
            try
            {
                JObject result = JObject.Parse(request.downloadHandler.text);
                string text = result.Value<string>("text") ?? string.Empty;
                // Whisper invents stock phrases for noise; drop those and near-certain silence.
                string plain = text.Trim().TrimEnd('.', '!', '?').ToLowerInvariant();
                done(result.Value<float>("no_speech_prob") > 0.6f || Array.IndexOf(Hallucinations, plain) >= 0 ? string.Empty : text);
            }
            catch (Exception exception)
            {
                failed?.Invoke("The speech service returned an unreadable response: " + exception.Message);
                Debug.LogWarning("[Whisper] Bad server reply: " + exception.Message);
                done(string.Empty);
            }
        });
    }

    // The samples as a WAV, made on a worker thread so a long utterance does not hold up the frame.
    IEnumerator Encode(float[] samples, Action<byte[]> done)
    {
        int rate = sampleRate;
        System.Threading.Tasks.Task<byte[]> encoding = System.Threading.Tasks.Task.Run(() => EncodeWav(samples, rate));
        while (!encoding.IsCompleted)
            yield return null;
        done(encoding.IsFaulted ? EncodeWav(new float[0], rate) : encoding.Result);
    }

    static byte[] EncodeWav(float[] samples, int rate)
    {
        int count = samples.Length;
        using (var stream = new MemoryStream(44 + count * 2))
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + count * 2);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16);
            writer.Write((short)1);       // PCM
            writer.Write((short)1);       // mono
            writer.Write(rate);
            writer.Write(rate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            writer.Write(count * 2);
            for (int i = 0; i < count; i++)
                writer.Write((short)Mathf.Clamp(Mathf.RoundToInt(samples[i] * 32767f), short.MinValue, short.MaxValue));
            return stream.ToArray();
        }
    }
}
