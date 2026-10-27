using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

// Local speech recognition with Whisper (WhisperServer/whisper_server.py: faster-whisper, int8 on the CPU).
// Captures the microphone, cuts an utterance at a pause with an energy detector and sends each utterance to
// the local server, which it starts when it is not running. Every SpeechStarted is followed by exactly one
// Transcribed, with an empty string when the utterance held no words.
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
        "below), elsewhere (XR Simulator, flat window) the system default. Windows' default is often the laptop's " +
        "microphone, too far from someone wearing the headset to hear the commands.")]
    public string microphoneName = "";
    [Tooltip("With no microphone name, the headset uses the first microphone whose name contains this; with Quest Link " +
        "it is \"Headset Microphone (Oculus Virtual Audio Device)\".")]
    public string headsetMicrophone = "Oculus";

    [Header("Utterance detection")]
    [Tooltip("Silence that ends an utterance, in seconds.")]
    public float endSilence = 1.0f;
    [Tooltip("Shorter sounds (clicks, coughs) are ignored, in seconds.")]
    public float minSpeech = 0.3f;
    public float maxUtterance = 15f;
    [Tooltip("Speech must be this many times louder than the background noise.")]
    public float sensitivity = 3f;
    [Tooltip("Lowest level (RMS, 0-1) that can count as speech.")]
    public float minLevel = 0.01f;

    public event Action SpeechStarted;
    public event Action<string> Transcribed;

    public bool IsListening => recording && serverReady;
    public bool IsSpeaking => speaking;
    public bool IsTranscribing => pendingRequests > 0;
    public string Status { get; private set; } = "Starting Whisper...";
    // The microphone in use and how loud it hears, against the level that counts as speech, for a live meter.
    public string MicrophoneInUse => recording ? device ?? "system default" : string.Empty;
    public float InputLevel { get; private set; }
    public float SpeechLevel => Mathf.Max(minLevel, noiseFloor * sensitivity);

    const int TargetRate = 16000, ClipSeconds = 20;
    const float PreRollSeconds = 0.3f, KeptTrailingSilence = 0.3f;
    static readonly string[] Hallucinations = { "thank you", "thanks for watching", "thank you for watching", "you", "bye" };

    AudioClip clip;
    string device;
    int sampleRate = TargetRate, readPosition, loudFrames, pendingRequests;
    float[] frame = new float[TargetRate / 50];
    readonly List<float> utterance = new List<float>();
    readonly Queue<float[]> preRoll = new Queue<float[]>();
    bool recording, serverReady, speaking;
    float silence, speechTime, noiseFloor = 0.005f;

    void OnEnable() => StartCoroutine(Run());

    void OnDisable()
    {
        StopAllCoroutines();
        StopMicrophone();
        // Close an open utterance and any request still in flight, so listeners are not left waiting.
        if (speaking) { speaking = false; Transcribed?.Invoke(string.Empty); }
        for (; pendingRequests > 0; pendingRequests--) Transcribed?.Invoke(string.Empty);
    }

    public void Restart()
    {
        if (!isActiveAndEnabled) return;
        OnDisable();
        StartCoroutine(Run());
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
        float sum = 0f;
        foreach (float sample in frame) sum += sample * sample;
        float level = Mathf.Sqrt(sum / frame.Length);
        bool loud = level > SpeechLevel;
        // Peaks hold briefly, so a meter can show them.
        InputLevel = Mathf.Max(level, InputLevel * 0.9f);
        float frameTime = frame.Length / (float)sampleRate;
        if (!speaking)
        {
            // Follow the room noise while nobody speaks.
            noiseFloor = Mathf.Lerp(noiseFloor, level, loud ? 0.002f : 0.05f);
            preRoll.Enqueue((float[])frame.Clone());
            while (preRoll.Count * frameTime > PreRollSeconds) preRoll.Dequeue();
            loudFrames = loud ? loudFrames + 1 : 0;
            if (loudFrames < 3) return;   // 60 ms of sound starts an utterance
            speaking = true;
            silence = 0f;
            speechTime = loudFrames * frameTime;
            utterance.Clear();
            foreach (float[] earlier in preRoll) utterance.AddRange(earlier);
            preRoll.Clear();
            SpeechStarted?.Invoke();
            return;
        }
        utterance.AddRange(frame);
        if (loud) { silence = 0f; speechTime += frameTime; }
        else silence += frameTime;
        if (silence >= endSilence || utterance.Count >= maxUtterance * sampleRate) FinishUtterance();
    }

    void FinishUtterance()
    {
        speaking = false;
        loudFrames = 0;
        if (speechTime < minSpeech) { Transcribed?.Invoke(string.Empty); return; }
        int keep = utterance.Count - Mathf.FloorToInt(Mathf.Max(0f, silence - KeptTrailingSilence) * sampleRate);
        StartCoroutine(Transcribe(EncodeWav(utterance, Mathf.Max(0, keep), sampleRate), keep / (float)sampleRate));
    }

    IEnumerator Transcribe(byte[] wav, float seconds)
    {
        pendingRequests++;
        string query = "/transcribe?language=en&prompt=" + UnityWebRequest.EscapeURL(vocabularyPrompt ?? "");
        string text = string.Empty;
        float started = Time.realtimeSinceStartup;
        yield return Post(query, wav, request =>
        {
            if (request.result != UnityWebRequest.Result.Success)
            {
                Debug.LogWarning("[Whisper] Transcription failed: " + request.error + " " + request.downloadHandler?.text);
                serverReady = request.result != UnityWebRequest.Result.ConnectionError;
                if (!serverReady) Status = "Whisper server stopped: use Resume Voice to restart it";
                return;
            }
            try
            {
                JObject result = JObject.Parse(request.downloadHandler.text);
                text = result.Value<string>("text") ?? string.Empty;
                // Whisper invents stock phrases for noise; drop those and near-certain silence.
                string plain = text.Trim().TrimEnd('.', '!', '?').ToLowerInvariant();
                if (result.Value<float>("no_speech_prob") > 0.6f || Array.IndexOf(Hallucinations, plain) >= 0)
                    text = string.Empty;
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[Whisper] Bad server reply: " + exception.Message);
                text = string.Empty;
            }
        });
        pendingRequests = Mathf.Max(0, pendingRequests - 1);
        Debug.Log("[Whisper] " + seconds.ToString("F1") + " s of speech -> " + (Time.realtimeSinceStartup - started).ToString("F2") +
            " s: \"" + text + "\"");
        Transcribed?.Invoke(text);
    }

    static byte[] EncodeWav(List<float> samples, int count, int rate)
    {
        count = Mathf.Min(count, samples.Count);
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
