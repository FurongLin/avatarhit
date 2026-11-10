using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

// Study UI Settings' Inspector also shows the vision model the drone uses, so the experimenter switches it with the
// rest of the study's settings. The fields stay on SceneVision (VisionManager): changing them here changes them there,
// and in Play mode the next command uses them. Everything is chosen from lists: the Ollama servers (this PC, the one
// set, SceneVision.OllamaServerChoices, those typed into Custom server, this PC's Tailscale machines, others on the local network after Search LAN) with
// their models that take images, and the Gemini models the API key can use. The lists are read in the background, so the Inspector never
// waits for the network.
[CustomEditor(typeof(StudyUISettings))]
public class StudyUISettingsEditor : Editor
{
    const string LocalServer = "http://localhost:11434";
    const int OllamaPort = 11434;
    const string GeminiModelsUrl = "https://generativelanguage.googleapis.com/v1beta/models?pageSize=1000";
    // Gemini models that answer generateContent but not with text about an image.
    const string NotForImages = "tts|embedding|image|audio|live|robotics|computer-use|aqa|veo|imagen|lyria";
    static readonly string[] ThinkingLevels = { "", "minimal", "low", "medium", "high" };

    sealed class Server
    {
        public string url;
        public string[] models;   // the ones that take images
    }

    // Kept until scripts reload. A search probes some server URLs; those that answer replace what was known of them.
    // A listed server that did not answer is asked again after RetrySeconds, so one that has just started shows up.
    const double RetrySeconds = 10;
    static readonly Dictionary<string, Server> servers = new Dictionary<string, Server>();
    static readonly HashSet<string> probed = new HashSet<string>();
    static double searchedAt;
    // Addresses typed into Custom server, kept for this PC (EditorPrefs) so they stay in the Server list.
    const string CustomServersKey = "StudyUISettings.CustomOllamaServers";
    static string customServer = string.Empty;
    // Tailscale machines' names by server URL, to tell them apart in the list.
    static readonly Dictionary<string, string> tailscaleNames = new Dictionary<string, string>();
    static List<string> searching;
    static Task<List<Server>> search;
    static string[] geminiModels;
    static Task<string[]> geminiSearch;

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();
        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Vision model", EditorStyles.boldLabel);
        SceneVision vision = FindFirstObjectByType<SceneVision>(FindObjectsInactive.Include);
        if (vision == null)
        {
            EditorGUILayout.HelpBox("No SceneVision in the scene.", MessageType.Info);
            return;
        }
        using (new EditorGUI.DisabledScope(true))
            EditorGUILayout.ObjectField("Set on", vision, typeof(SceneVision), true);

        var settings = new SerializedObject(vision);
        settings.Update();
        SerializedProperty backend = settings.FindProperty("visionBackend");
        EditorGUILayout.PropertyField(backend, new GUIContent("Backend"));
        if (backend.enumNames[backend.enumValueIndex] == "Ollama")
            Ollama(settings.FindProperty("ollamaServer"), settings.FindProperty("ollamaModel"));
        else
            Gemini(settings);
        settings.ApplyModifiedProperties();
        // Show the lists as soon as they arrive.
        if (search != null || geminiSearch != null)
            Repaint();
    }

    // ---------- Ollama ----------

    static void Ollama(SerializedProperty serverProperty, SerializedProperty modelProperty)
    {
        CollectServers();
        string current = Normalized(serverProperty.stringValue);
        // The server set, SceneVision.OllamaServerChoices and the custom servers are always listed, reachable or not.
        var listed = new List<string> { current };
        listed.AddRange(SceneVision.OllamaServerChoices.Where(url => !string.IsNullOrWhiteSpace(url)).Select(Normalized));
        listed.AddRange(CustomServers());
        if (search == null && (listed.Any(url => !probed.Contains(url)) ||
                listed.Any(url => !servers.ContainsKey(url)) && EditorApplication.timeSinceStartup - searchedAt > RetrySeconds))
            StartSearch(listed, false);

        var urls = servers.Keys.Union(listed).OrderBy(url => url == LocalServer ? 0 : 1).ThenBy(url => url).ToList();
        string[] labels = urls.Select(url => Label(url) + (servers.ContainsKey(url) ? string.Empty
            : search != null ? "  (checking...)" : "  (not reachable)")).ToArray();
        using (new EditorGUILayout.HorizontalScope())
        {
            int index = urls.IndexOf(current);
            int chosen = EditorGUILayout.Popup("Server", index, labels);
            if (chosen != index)
            {
                serverProperty.stringValue = current = urls[chosen];
                // A server without the model set: take its first one.
                if (servers.TryGetValue(current, out Server picked) && picked.models.Length > 0 &&
                    System.Array.IndexOf(picked.models, modelProperty.stringValue.Trim()) < 0)
                    modelProperty.stringValue = picked.models[0];
            }
            using (new EditorGUI.DisabledScope(search != null))
                if (GUILayout.Button(search != null ? "Searching..." : "Search LAN", GUILayout.Width(90)))
                    StartSearch(listed, true);
        }
        using (new EditorGUILayout.HorizontalScope())
        {
            customServer = EditorGUILayout.TextField(new GUIContent("Custom server", "Another Ollama address, e.g. " +
                "100.95.127.29 or http://100.95.127.29:11434 (port 11434 when none is given). Use chooses it and keeps it " +
                "in the Server list on this PC; Forget takes the chosen custom server off the list."), customServer);
            using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(customServer)))
                if (GUILayout.Button("Use", GUILayout.Width(44)))
                {
                    serverProperty.stringValue = current = Normalized(customServer);
                    SaveCustomServers(CustomServers().Append(current).Distinct());
                    customServer = string.Empty;
                    GUI.FocusControl(null);
                }
            using (new EditorGUI.DisabledScope(!CustomServers().Contains(current)))
                if (GUILayout.Button("Forget", GUILayout.Width(44)))
                    SaveCustomServers(CustomServers().Where(url => url != current));
        }

        servers.TryGetValue(current, out Server server);
        string[] available = server != null ? server.models : new string[0];
        string model = modelProperty.stringValue.Trim();
        var names = new List<string>(available);
        int modelIndex = System.Array.IndexOf(available, model);
        if (modelIndex < 0)
        {
            names.Add(model + (server != null ? "  (not on this server)" : string.Empty));
            modelIndex = names.Count - 1;
        }
        int pick = EditorGUILayout.Popup("Model", modelIndex, names.ToArray());
        if (pick != modelIndex && pick < available.Length)
            modelProperty.stringValue = available[pick];

        if (server == null && search == null)
            EditorGUILayout.HelpBox("Cannot reach " + Label(current) + ". Start Ollama there (on another PC: with " +
                "OLLAMA_HOST=0.0.0.0 and port 11434 open in its firewall), then Search LAN. A PC on another network " +
                "is found through Tailscale when both PCs are logged in to it.", MessageType.Warning);
        else if (server != null && available.Length == 0)
            EditorGUILayout.HelpBox("No model on this server takes images. There, run: ollama pull qwen3.5:4b",
                MessageType.Warning);
        else if (server != null && System.Array.IndexOf(available, model) < 0)
            EditorGUILayout.HelpBox(model + " is not on this server: choose one above, or there run: ollama pull " + model,
                MessageType.Warning);
    }

    // localhost, the listed servers and this PC's Tailscale machines; with lan, also every address of its local networks.
    static void StartSearch(List<string> listed, bool lan)
    {
        var urls = new List<string> { LocalServer };
        urls.AddRange(listed);
        urls.AddRange(TailscaleUrls());
        if (lan)
            urls.AddRange(LanUrls());
        searching = urls.Distinct().ToList();
        probed.UnionWith(searching);
        searchedAt = EditorApplication.timeSinceStartup;
        List<string> toProbe = searching;
        search = Task.Run(() => FindServers(toProbe));
    }

    static void CollectServers()
    {
        if (search == null || !search.IsCompleted)
            return;
        if (search.Status == TaskStatus.RanToCompletion)
        {
            foreach (string url in searching)
                servers.Remove(url);
            foreach (Server found in search.Result)
                servers[found.url] = found;
        }
        search = null;
        searching = null;
    }

    static async Task<List<Server>> FindServers(List<string> urls)
    {
        // Local network: no proxy.
        using (var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = System.TimeSpan.FromSeconds(5) })
        {
            Server[] found = await Task.WhenAll(urls.Select(url => ReadServer(client, url)));
            return found.Where(server => server != null).ToList();
        }
    }

    static async Task<Server> ReadServer(HttpClient client, string url)
    {
        var uri = new System.Uri(url);
        if (!await PortOpen(uri.Host, uri.Port))
            return null;
        try
        {
            var models = new List<string>();
            foreach (JToken entry in JObject.Parse(await client.GetStringAsync(url + "/api/tags"))["models"])
            {
                string name = (string)entry["name"];
                var body = new StringContent(new JObject { ["model"] = name }.ToString(), Encoding.UTF8, "application/json");
                HttpResponseMessage shown = await client.PostAsync(url + "/api/show", body);
                JToken capabilities = JObject.Parse(await shown.Content.ReadAsStringAsync())["capabilities"];
                if (capabilities != null && capabilities.ToObject<List<string>>().Contains("vision"))
                    models.Add(name);
            }
            models.Sort();
            return new Server { url = url, models = models.ToArray() };
        }
        catch (System.Exception)
        {
            return null;
        }
    }

    static async Task<bool> PortOpen(string host, int port)
    {
        using (var tcp = new TcpClient())
        {
            try
            {
                Task connect = tcp.ConnectAsync(host, port);
                // A refused or late connection after the wait is of no interest.
                _ = connect.ContinueWith(attempt => attempt.Exception, TaskContinuationOptions.OnlyOnFaulted);
                return await Task.WhenAny(connect, Task.Delay(600)) == connect && tcp.Connected;
            }
            catch (System.Exception)
            {
                return false;
            }
        }
    }

    // Every other address in the /24 around each of this PC's private IPv4 addresses.
    static IEnumerable<string> LanUrls()
    {
        foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            foreach (UnicastIPAddressInformation address in adapter.GetIPProperties().UnicastAddresses)
            {
                byte[] own = address.Address.GetAddressBytes();
                if (address.Address.AddressFamily != AddressFamily.InterNetwork || !(own[0] == 10 ||
                        (own[0] == 172 && own[1] >= 16 && own[1] < 32) || (own[0] == 192 && own[1] == 168)))
                    continue;
                for (int last = 1; last < 255; last++)
                    if (last != own[3])
                        yield return "http://" + own[0] + "." + own[1] + "." + own[2] + "." + last + ":" + OllamaPort;
            }
        }
    }

    // The other machines on this PC's Tailscale network, at their 100.x addresses (not private, so LanUrls skips them).
    // Asks the local Tailscale client, which answers at once; none if Tailscale is not installed or not running.
    static List<string> TailscaleUrls()
    {
        var urls = new List<string>();
        string program = System.IO.Path.Combine(
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe");
        var start = new System.Diagnostics.ProcessStartInfo(System.IO.File.Exists(program) ? program : "tailscale", "status --json")
            { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        try
        {
            using (System.Diagnostics.Process tailscale = System.Diagnostics.Process.Start(start))
            {
                Task<string> output = tailscale.StandardOutput.ReadToEndAsync();
                if (!tailscale.WaitForExit(2000))
                {
                    tailscale.Kill();
                    return urls;
                }
                if (!(JObject.Parse(output.Result)["Peer"] is JObject peers))
                    return urls;
                foreach (JProperty peer in peers.Properties())
                {
                    string address = peer.Value["TailscaleIPs"]?.Select(ip => (string)ip).FirstOrDefault(ip => ip.Contains('.'));
                    if (address == null)
                        continue;
                    string url = "http://" + address + ":" + OllamaPort;
                    tailscaleNames[url] = (string)peer.Value["HostName"];
                    urls.Add(url);
                }
            }
        }
        catch (System.Exception)
        {
        }
        return urls;
    }

    // As a server is stored: with scheme and port (Ollama's when none is given), without a trailing slash.
    static string Normalized(string server)
    {
        server = string.IsNullOrWhiteSpace(server) ? LocalServer : server.Trim().TrimEnd('/');
        if (!server.Contains("://"))
            server = "http://" + server;
        return System.Uri.TryCreate(server, System.UriKind.Absolute, out System.Uri uri)
            ? uri.Scheme + "://" + uri.Host + ":" + (uri.IsDefaultPort ? OllamaPort : uri.Port) : server;
    }

    static List<string> CustomServers() => EditorPrefs.GetString(CustomServersKey, string.Empty)
        .Split(new[] { '\n' }, System.StringSplitOptions.RemoveEmptyEntries).ToList();

    static void SaveCustomServers(IEnumerable<string> urls) => EditorPrefs.SetString(CustomServersKey, string.Join("\n", urls));

    static string Label(string url) => url == LocalServer ? "This PC (localhost)" : url.Replace("http://", string.Empty) +
        (tailscaleNames.TryGetValue(url, out string name) ? "  (Tailscale: " + name + ")" : string.Empty);

    // ---------- Gemini ----------

    static void Gemini(SerializedObject settings)
    {
        CollectGeminiModels();
        if (geminiModels == null && geminiSearch == null)
            StartGeminiSearch();
        using (new EditorGUILayout.HorizontalScope())
        {
            GeminiModelPopup("Model", settings.FindProperty("geminiModel"));
            using (new EditorGUI.DisabledScope(geminiSearch != null))
                if (GUILayout.Button(geminiSearch != null ? "Reading..." : "Refresh", GUILayout.Width(90)))
                    StartGeminiSearch();
        }

        SerializedProperty fallbacks = settings.FindProperty("geminiFallbackModels");
        for (int i = 0; i < fallbacks.arraySize; i++)
            using (new EditorGUILayout.HorizontalScope())
            {
                GeminiModelPopup("Fallback " + (i + 1), fallbacks.GetArrayElementAtIndex(i));
                if (GUILayout.Button("Remove", GUILayout.Width(90)))
                {
                    fallbacks.DeleteArrayElementAtIndex(i);
                    break;
                }
            }
        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.FlexibleSpace();
            using (new EditorGUI.DisabledScope(geminiModels == null || geminiModels.Length == 0))
                if (GUILayout.Button("Add fallback", GUILayout.Width(90)))
                {
                    fallbacks.InsertArrayElementAtIndex(fallbacks.arraySize);
                    fallbacks.GetArrayElementAtIndex(fallbacks.arraySize - 1).stringValue = geminiModels[0];
                }
        }

        SerializedProperty thinking = settings.FindProperty("geminiThinkingLevel");
        var levels = new List<string>(ThinkingLevels);
        int level = levels.IndexOf(thinking.stringValue.Trim());
        if (level < 0)
        {
            levels.Add(thinking.stringValue.Trim());
            level = levels.Count - 1;
        }
        int chosenLevel = EditorGUILayout.Popup("Thinking Level", level,
            levels.Select(name => name.Length == 0 ? "(model default)" : name).ToArray());
        if (chosenLevel != level)
            thinking.stringValue = levels[chosenLevel];
        EditorGUILayout.PropertyField(settings.FindProperty("geminiTimeoutSeconds"), new GUIContent("Timeout Seconds"));

        if (geminiModels != null && geminiModels.Length == 0)
            EditorGUILayout.HelpBox("Cannot read the Gemini models: check the API key in UserSettings/GeminiApiKey.txt " +
                "and the network, then Refresh.", MessageType.Warning);
    }

    static void GeminiModelPopup(string label, SerializedProperty property)
    {
        string current = property.stringValue.Trim();
        string[] known = geminiModels ?? new string[0];
        var names = new List<string>(known);
        int index = names.IndexOf(current);
        if (index < 0)
        {
            names.Add(current.Length == 0 ? "(none)" : current + (geminiModels == null ? string.Empty : "  (not offered)"));
            index = names.Count - 1;
        }
        int chosen = EditorGUILayout.Popup(label, index, names.ToArray());
        if (chosen != index && chosen < known.Length)
            property.stringValue = known[chosen];
    }

    static void StartGeminiSearch()
    {
        // Read on the main thread: it uses Application.dataPath.
        string key = SceneVision.GeminiApiKey();
        geminiSearch = key == null ? Task.FromResult(new string[0]) : Task.Run(() => ReadGeminiModels(key));
    }

    static void CollectGeminiModels()
    {
        if (geminiSearch == null || !geminiSearch.IsCompleted)
            return;
        geminiModels = geminiSearch.Status == TaskStatus.RanToCompletion ? geminiSearch.Result : new string[0];
        geminiSearch = null;
    }

    static async Task<string[]> ReadGeminiModels(string key)
    {
        try
        {
            using (var client = new HttpClient { Timeout = System.TimeSpan.FromSeconds(10) })
            {
                client.DefaultRequestHeaders.Add("x-goog-api-key", key);
                var names = new List<string>();
                foreach (JToken model in JObject.Parse(await client.GetStringAsync(GeminiModelsUrl))["models"])
                {
                    string name = ((string)model["name"]).Replace("models/", string.Empty);
                    List<string> methods = model["supportedGenerationMethods"]?.ToObject<List<string>>();
                    if (methods != null && methods.Contains("generateContent") && !Regex.IsMatch(name, NotForImages))
                        names.Add(name);
                }
                names.Sort();
                return names.ToArray();
            }
        }
        catch (System.Exception)
        {
            return new string[0];
        }
    }
}
