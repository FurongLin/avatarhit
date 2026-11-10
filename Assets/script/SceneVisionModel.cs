using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// The vision-language model behind SceneVision: Google Gemini over the internet (default) or a local Ollama model.
// Every request goes through AskModel, which takes chat messages (system / user / assistant, the image on the last
// user message) and a JSON schema, and returns the model's JSON text.
public partial class SceneVision
{
    private enum VisionBackend { Gemini, Ollama }

    [Header("Vision model")]
    [Tooltip("Gemini needs an API key from aistudio.google.com/apikey, saved in UserSettings/GeminiApiKey.txt " +
        "(git-ignored) or the GEMINI_API_KEY environment variable. Ollama runs Ollama Model on Ollama Server, where " +
        "Ollama must be running. Also set in Study UI Settings.")]
    [SerializeField] private VisionBackend visionBackend = VisionBackend.Gemini;
    [Tooltip("This PC (http://localhost:11434) or another on the network, e.g. http://192.168.8.245:11434: there " +
        "Ollama must listen on the network (OLLAMA_HOST=0.0.0.0) with port 11434 open in its firewall. Study UI Settings " +
        "lists the servers it finds.")]
    [SerializeField] private string ollamaServer = DefaultOllamaServer;
    // Servers Study UI Settings always lists to choose from, reachable or not: the Ollama PC on the lab network, and the
    // same PC through Tailscale (from any network, while both PCs are logged in). Kept here, not in the scene, so an
    // address changed here is in the list as soon as Unity has recompiled.
    public static readonly string[] OllamaServerChoices = { "http://192.168.8.245:11434", "http://100.95.127.29:11434" };
    [Tooltip("The model for Vision Backend Ollama; Study UI Settings lists the ones on the server that take images. " +
        "Changed in Play mode, the next command loads it (some seconds).")]
    [SerializeField] private string ollamaModel = DefaultOllamaModel;
    [SerializeField] private string geminiModel = "gemini-3.6-flash";
    [Tooltip("Tried in turn when a model still fails after being asked again (500, 503, timeout) or is out of free " +
        "quota (429); each model has its own free quota. Different models answer differently: for the study itself use one " +
        "model, with billing enabled, and empty this list.")]
    [SerializeField] private string[] geminiFallbackModels = { "gemini-3.5-flash", "gemini-3.5-flash-lite", "gemma-4-26b-a4b-it" };
    [Tooltip("low answers fastest; medium or high think longer first. Gemma models do not take a thinking level.")]
    [SerializeField] private string geminiThinkingLevel = "low";
    [SerializeField, Range(5, 120)] private int geminiTimeoutSeconds = 25;

    private const string DefaultOllamaServer = "http://localhost:11434", DefaultOllamaModel = "qwen3.5:4b";
    private const string GeminiUrl = "https://generativelanguage.googleapis.com/v1beta/models/";
    private const string GeminiKeyFile = "UserSettings/GeminiApiKey.txt";
    private const float MaxQuotaWait = 30f, FailedModelPause = 60f, ServerRetryWait = 1f;
    // Remembered for the session: a schema the API refused, models without a thinking level, models that just failed.
    private static bool geminiSchemaRejected;
    private static readonly HashSet<string> thinkingUnsupported = new HashSet<string>();
    private static readonly Dictionary<string, float> modelPausedUntil = new Dictionary<string, float>();

    private sealed class ModelReply
    {
        public string text;      // the model's answer, when it gave one
        public string model;     // which model answered
        public string failure;   // the request itself failed: network, key, quota...
        public string problem;   // it answered but without usable text: blocked, cut off...
        public bool unreachable; // the failure is no answer at all: refused, no connection, timeout
    }

    private string ModelName => string.IsNullOrWhiteSpace(ollamaModel) ? DefaultOllamaModel : ollamaModel.Trim();
    private string OllamaUrl => (string.IsNullOrWhiteSpace(ollamaServer) ? DefaultOllamaServer : ollamaServer.Trim().TrimEnd('/')) + "/api/chat";
    private string ModelDisplayName => visionBackend == VisionBackend.Gemini ? geminiModel : ModelName;

    // Gemini is trained to locate things as [y, x] points and [ymin, xmin, ymax, xmax] boxes; the short location
    // questions use its own format, the local model keeps named x/y fields.
    private bool GeminiCoordinates => visionBackend == VisionBackend.Gemini;


    IEnumerator PrepareModel()
    {
        if (visionBackend == VisionBackend.Ollama)
        {
            yield return PreloadModel();
            yield break;
        }
        if (GeminiApiKey() == null)
            Debug.LogError("[SceneVision] No Gemini API key. Create one at https://aistudio.google.com/apikey and save it in " +
                GeminiKeyFile + " (or set GEMINI_API_KEY), or switch Vision Backend to Ollama.");
        else
            Debug.Log("[SceneVision] Vision model: Gemini " + string.Join(" > ", GeminiModels()) + ", thinking " + geminiThinkingLevel + ".");
    }

    // The main model first, then the fallbacks; a model that just failed goes to the back for a minute.
    List<string> GeminiModels()
    {
        var models = new List<string>();
        if (!string.IsNullOrWhiteSpace(geminiModel)) models.Add(geminiModel.Trim());
        if (geminiFallbackModels != null)
            foreach (string name in geminiFallbackModels)
                if (!string.IsNullOrWhiteSpace(name) && !models.Contains(name.Trim())) models.Add(name.Trim());
        float now = Time.realtimeSinceStartup;
        System.Predicate<string> paused = model => modelPausedUntil.TryGetValue(model, out float until) && until > now;
        List<string> ordered = models.FindAll(model => !paused(model));
        ordered.AddRange(models.FindAll(paused));
        return ordered;
    }

    public static string GeminiApiKey()
    {
        string path = Path.Combine(Path.GetDirectoryName(Application.dataPath), GeminiKeyFile);
        string key = File.Exists(path) ? File.ReadAllText(path) : System.Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        return string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    }


    IEnumerator AskModel(VisionMessage[] messages, JObject schema, ModelReply reply)
    {
        bool gemini = visionBackend == VisionBackend.Gemini;
        string key = gemini ? GeminiApiKey() : null;
        if (gemini && key == null)
        {
            reply.failure = "no Gemini API key (save it in " + GeminiKeyFile + " or set GEMINI_API_KEY)";
            yield break;
        }
        List<string> models = gemini ? GeminiModels() : new List<string> { ModelName };
        for (int index = 0; index < models.Count; index++)
        {
            string model = models[index];
            bool lastModel = index == models.Count - 1;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                bool askAgain = false, tryNext = false;
                float wait = 0f;
                // The request holds the image as Base64 inside JSON (hundreds of kB): it is written on a worker thread,
                // not in the frame; only sending it, and acting on the answer, happen on the main thread.
                System.Threading.Tasks.Task<byte[]> writing = System.Threading.Tasks.Task.Run(() => Encoding.UTF8.GetBytes(
                    gemini ? GeminiRequest(model, messages, schema) : OllamaRequest(messages, schema)));
                while (!writing.IsCompleted)
                    yield return null;
                if (writing.IsFaulted || writing.IsCanceled)
                {
                    reply.failure = model + ": the request could not be written (" + (writing.Exception != null
                        ? writing.Exception.GetBaseException().Message : "cancelled") + ")";
                    yield break;
                }
                UnityWebRequest request = new UnityWebRequest(gemini ? GeminiUrl + model + ":generateContent" : OllamaUrl, "POST");
                activeRequest = request;
                try
                {
                    request.timeout = gemini ? geminiTimeoutSeconds : RequestTimeoutSeconds;
                    request.uploadHandler = new UploadHandlerRaw(writing.Result);
                    request.downloadHandler = new DownloadHandlerBuffer();
                    request.SetRequestHeader("Content-Type", "application/json");
                    if (gemini)
                        request.SetRequestHeader("x-goog-api-key", key);
                    UnityWebRequestAsyncOperation sending = Send(request, out string refused);
                    if (sending != null)
                        yield return sending;
                    if (refused != null)
                    {
                        reply.failure = model + ": " + refused;
                        reply.unreachable = true;
                    }
                    else if (request.result == UnityWebRequest.Result.Success)
                    {
                        reply.model = model;
                        try
                        {
                            reply.text = gemini ? GeminiText(request.downloadHandler.text) : OllamaText(request.downloadHandler.text);
                        }
                        catch (System.Exception exception)
                        {
                            reply.problem = exception.Message;
                        }
                    }
                    else
                    {
                        long code = request.responseCode;
                        string detail = gemini ? GeminiErrorDetail(request) : OllamaErrorDetail(request);
                        string failure = model + ": HTTP " + code + " " + request.error + detail;
                        if (gemini && code == 400 && !geminiSchemaRejected && Mentions(detail, "schema"))
                        {
                            geminiSchemaRejected = askAgain = true;
                            Debug.LogWarning("[SceneVision] " + failure + ". Asking without the JSON schema.");
                        }
                        else if (gemini && code == 400 && Mentions(detail, "thinking") && thinkingUnsupported.Add(model))
                        {
                            askAgain = true;
                            Debug.LogWarning("[SceneVision] " + failure + ". Asking without a thinking level.");
                        }
                        // The last model to try and a short free-tier wait: wait as long as Gemini says, once.
                        // A wait of more than half a minute means the daily quota is used up.
                        else if (gemini && code == 429 && lastModel && attempt == 0 && (wait = GeminiRetryDelay(request)) <= MaxQuotaWait)
                        {
                            askAgain = true;
                            Debug.LogWarning("[SceneVision] " + failure + ". Retrying in " + wait.ToString("0") + " s.");
                            PublishTaskStatus("Model is busy (free-tier rate limit); retrying in " + wait.ToString("0") + " s...");
                        }
                        // Failing or overloaded (5xx) usually comes back within a second or two and the same request
                        // goes through when sent again: twice more. A timeout or no connection (code 0) already took
                        // long: once more, so the wait stays bounded.
                        else if (gemini && (code >= 500 || code == 0) && attempt < (code == 0 ? 1 : 2))
                        {
                            askAgain = true;
                            wait = ServerRetryWait;
                            Debug.LogWarning("[SceneVision] " + failure + ". Asking " + model + " again.");
                            PublishTaskStatus("Model " + model + " did not answer; asking again...");
                        }
                        // Overloaded, failing, out of quota or too slow (code 0): another model may answer now.
                        else if (gemini && !lastModel && (code == 0 || code == 429 || code >= 500))
                        {
                            tryNext = true;
                            modelPausedUntil[model] = Time.realtimeSinceStartup + FailedModelPause;
                            Debug.LogWarning("[SceneVision] " + failure + ". Trying " + models[index + 1] + ".");
                            PublishTaskStatus("Model " + model + " is busy; trying " + models[index + 1] + "...");
                        }
                        else
                        {
                            reply.failure = failure;
                            reply.unreachable = code == 0;
                        }
                    }
                }
                finally
                {
                    ReleaseRequest(request);
                }
                if (tryNext)
                    break;
                if (!askAgain)
                    yield break;
                if (wait > 0f)
                    yield return new WaitForSecondsRealtime(wait);
            }
        }
        if (reply.text == null && reply.failure == null && reply.problem == null)
            reply.failure = "no model answered";
    }

    static bool Mentions(string text, string word) => text.IndexOf(word, System.StringComparison.OrdinalIgnoreCase) >= 0;

    // Unity refuses some requests before sending them, e.g. plain http:// to another PC while Player Settings do not
    // allow HTTP. That throws, which would end the command's coroutine and leave it "Thinking..." for good: return it
    // as a refusal instead, with what to do about it.
    static UnityWebRequestAsyncOperation Send(UnityWebRequest request, out string refused)
    {
        refused = null;
        try
        {
            return request.SendWebRequest();
        }
        catch (System.InvalidOperationException exception)
        {
            refused = exception.Message + (Mentions(exception.Message, "insecure")
                ? " (allow it in Project Settings > Player > Other Settings > Allow downloads over HTTP)" : string.Empty);
            return null;
        }
    }

    // On the drone's bubble until it says something else (the next command), so the participant and the experimenter
    // see why nothing happens. Unreachable: no answer at all (refused, no connection, timeout); otherwise the server
    // answered with an error.
    void ShowModelProblem(string why, bool unreachable)
    {
        DroneDialogUI display = Dialog();
        if (display == null)
            return;
        string server = visionBackend == VisionBackend.Ollama ? new System.Uri(OllamaUrl).Authority : "Gemini";
        display.Notice(unreachable ? "I can't reach my vision model" : "My vision model is not ready", ShortText(why, 150),
            unreachable && visionBackend == VisionBackend.Ollama ? "Is Ollama running on " + server + "? Then try again."
            : unreachable ? "Check the network, then try again." : "Check the model on " + server + ", then try again.");
    }

    // Gemini's 429 carries google.rpc.RetryInfo, e.g. "retryDelay": "17s".
    static float GeminiRetryDelay(UnityWebRequest request)
    {
        try
        {
            JToken details = JObject.Parse(request.downloadHandler.text)["error"]?["details"];
            if (details is JArray list)
                foreach (JToken detail in list)
                {
                    string delay = detail.Value<string>("retryDelay");
                    if (delay != null && float.TryParse(delay.TrimEnd('s'), System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out float seconds))
                        return Mathf.Max(1f, seconds);
                }
        }
        catch (JsonException) { }
        return 10f;
    }

    string OllamaRequest(VisionMessage[] messages, JObject schema)
    {
        return JsonConvert.SerializeObject(new VisionRequest
        {
            model = ModelName,
            messages = messages,
            stream = false,
            think = false,
            format = schema,
            options = new JObject { ["temperature"] = 0 }
        });
    }

    static string OllamaText(string json)
    {
        OllamaResponse response = JsonConvert.DeserializeObject<OllamaResponse>(json);
        if (response == null || response.message == null || string.IsNullOrWhiteSpace(response.message.content))
            throw new System.FormatException("Ollama returned no VLM JSON.");
        return response.message.content;
    }

    // Chat roles map to Gemini's user/model turns (merged when one role speaks twice in a row) and the system
    // prompt to systemInstruction. Temperature stays at Gemini's default, as Google advises for Gemini 3.
    string GeminiRequest(string model, VisionMessage[] messages, JObject schema)
    {
        var contents = new JArray();
        JObject system = null, turn = null;
        foreach (VisionMessage message in messages)
        {
            if (message.role == "system")
            {
                system = new JObject { ["parts"] = new JArray(new JObject { ["text"] = message.content }) };
                continue;
            }
            string role = message.role == "assistant" ? "model" : "user";
            if (turn == null || (string)turn["role"] != role)
            {
                turn = new JObject { ["role"] = role, ["parts"] = new JArray() };
                contents.Add(turn);
            }
            var parts = (JArray)turn["parts"];
            parts.Add(new JObject { ["text"] = message.content });
            if (message.images != null)
                foreach (string image in message.images)
                    parts.Add(new JObject { ["inlineData"] = new JObject { ["mimeType"] = "image/jpeg", ["data"] = image } });
        }
        var config = new JObject { ["responseMimeType"] = "application/json" };
        if (!geminiSchemaRejected)
            config["responseJsonSchema"] = schema;
        if (!model.StartsWith("gemma") && !thinkingUnsupported.Contains(model) && !string.IsNullOrWhiteSpace(geminiThinkingLevel))
            config["thinkingConfig"] = new JObject { ["thinkingLevel"] = geminiThinkingLevel.Trim() };
        var body = new JObject { ["contents"] = contents, ["generationConfig"] = config };
        if (system != null)
            body["systemInstruction"] = system;
        return body.ToString(Formatting.None);
    }

    static string GeminiText(string json)
    {
        JObject response = JObject.Parse(json);
        if (!(response["candidates"] is JArray candidates) || candidates.Count == 0)
            throw new System.FormatException("Gemini gave no answer" +
                (response["promptFeedback"]?["blockReason"] != null ? " (blocked: " + response["promptFeedback"]["blockReason"] + ")." : "."));
        JToken candidate = candidates[0];
        var text = new StringBuilder();
        if (candidate["content"]?["parts"] is JArray parts)
            foreach (JToken part in parts)
                if (part.Value<bool?>("thought") != true && part["text"] != null)
                    text.Append(part.Value<string>("text"));
        if (text.Length == 0)
            throw new System.FormatException("Gemini stopped without an answer (finishReason " + candidate["finishReason"] + ").");
        return text.ToString();
    }

    // Gemini puts the reason in {"error":{"code":..,"message":..,"status":..}}; add what to do about the common ones.
    static string GeminiErrorDetail(UnityWebRequest request)
    {
        string body = request.downloadHandler != null ? request.downloadHandler.text : null;
        if (string.IsNullOrWhiteSpace(body))
            return string.Empty;
        string message = body, status = string.Empty;
        try
        {
            JToken error = JObject.Parse(body)["error"];
            if (error != null)
            {
                message = error.Value<string>("message") ?? message;
                status = error.Value<string>("status") ?? string.Empty;
            }
        }
        catch (JsonException) { }
        message = message.Length > 240 ? message.Substring(0, 240) + "..." : message;
        string advice =
            status == "RESOURCE_EXHAUSTED" ? " (rate limit or quota reached: wait a minute, or enable billing in AI Studio for higher limits)" :
            message.IndexOf("API key", System.StringComparison.OrdinalIgnoreCase) >= 0 ? " (check the key in " + GeminiKeyFile + ")" :
            message.IndexOf("location", System.StringComparison.OrdinalIgnoreCase) >= 0 ? " (the Gemini API is not available from this network's region)" :
            status == "NOT_FOUND" ? " (check the Gemini Model name in SceneVision)" : string.Empty;
        return " - Gemini: " + message + advice;
    }


    // One short question about the image, answered as JSON in the given schema; null on any failure.
    IEnumerator AskAboutImage(string question, string base64Image, JObject schema, System.Action<JObject> answer)
    {
        var reply = new ModelReply();
        yield return AskModel(new[] { new VisionMessage { role = "user", content = question, images = new[] { base64Image } } },
            schema, reply);
        JObject parsed = null;
        if (reply.failure != null)
            Debug.LogWarning("[SceneVision] Short VLM question failed: " + reply.failure);
        else if (reply.text == null)
            Debug.LogWarning("[SceneVision] Short VLM question got no answer: " + reply.problem);
        else
        {
            try
            {
                parsed = JObject.Parse(NormalizeModelJson(reply.text));
            }
            catch (System.Exception exception)
            {
                Debug.LogWarning("[SceneVision] Short VLM question returned invalid JSON: " + exception.Message);
            }
        }
        answer(parsed);
    }


    // ---------- Coordinates in each model's own format ----------

    string PointWording => GeminiCoordinates
        ? "point [y, x], normalised to 0-1000"
        : "x and y, normalised to 0-1000 where (0,0) is the top-left corner and (1000,1000) the bottom-right corner of the image";

    string BoxWording => GeminiCoordinates
        ? "Give every bounding box as box_2d [ymin, xmin, ymax, xmax], normalised to 0-1000."
        : "Bounding boxes are x1, y1, x2, y2, normalised to 0-1000 where (0,0) is the top-left corner and " +
          "(1000,1000) the bottom-right corner of the image.";

    JObject PointSchema()
    {
        var properties = new JObject { ["found"] = new JObject { ["type"] = "boolean" } };
        if (GeminiCoordinates)
            properties["point"] = NumberArray(2);
        else
        {
            properties["x"] = new JObject { ["type"] = "number" };
            properties["y"] = new JObject { ["type"] = "number" };
        }
        var required = new JArray("found");
        foreach (JProperty property in properties.Properties())
            if (property.Name != "found")
                required.Add(property.Name);
        return new JObject { ["type"] = "object", ["properties"] = properties, ["required"] = required };
    }

    JObject BoxItemSchema()
    {
        var properties = new JObject { ["label"] = new JObject { ["type"] = "string" } };
        if (GeminiCoordinates)
            properties["box_2d"] = NumberArray(4);
        else
            foreach (string corner in new[] { "x1", "y1", "x2", "y2" })
                properties[corner] = new JObject { ["type"] = "number" };
        var required = new JArray();
        foreach (JProperty property in properties.Properties())
            required.Add(property.Name);
        return new JObject { ["type"] = "object", ["properties"] = properties, ["required"] = required };
    }

    static JObject NumberArray(int count)
    {
        return new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "number" }, ["minItems"] = count, ["maxItems"] = count };
    }

    bool TryReadPoint(JObject answer, out float x, out float y)
    {
        x = y = -1f;
        if (GeminiCoordinates)
        {
            if (!(answer["point"] is JArray point) || point.Count < 2)
                return false;
            y = point[0].Value<float>(); x = point[1].Value<float>();
        }
        else
        {
            float? readX = answer.Value<float?>("x"), readY = answer.Value<float?>("y");
            if (!readX.HasValue || !readY.HasValue)
                return false;
            x = readX.Value; y = readY.Value;
        }
        return x >= 0f && x <= CoordinateScale && y >= 0f && y <= CoordinateScale;
    }

    bool TryReadBox(JObject entry, out Rect box)
    {
        box = default;
        float x1, y1, x2, y2;
        if (GeminiCoordinates)
        {
            if (!(entry["box_2d"] is JArray corners) || corners.Count < 4)
                return false;
            y1 = corners[0].Value<float>(); x1 = corners[1].Value<float>(); y2 = corners[2].Value<float>(); x2 = corners[3].Value<float>();
        }
        else
        {
            float? a = entry.Value<float?>("x1"), b = entry.Value<float?>("y1"), c = entry.Value<float?>("x2"), d = entry.Value<float?>("y2");
            if (!a.HasValue || !b.HasValue || !c.HasValue || !d.HasValue)
                return false;
            x1 = a.Value; y1 = b.Value; x2 = c.Value; y2 = d.Value;
        }
        box = Rect.MinMaxRect(Mathf.Min(x1, x2), Mathf.Min(y1, y2), Mathf.Max(x1, x2), Mathf.Max(y1, y2));
        return true;
    }
}
