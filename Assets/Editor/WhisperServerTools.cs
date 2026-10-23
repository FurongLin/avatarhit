using System.Net.Http;
using UnityEditor;
using UnityEngine;

// Editor helpers for the local Whisper server that WhisperSpeechInput starts. The server outlives Play mode so
// the next session starts at once; it is shut down when the Editor quits.
[InitializeOnLoad]
public static class WhisperServerTools
{
    const string ServerUrl = "http://127.0.0.1:8970";

    static WhisperServerTools()
    {
        EditorApplication.quitting += () => Send("POST", "/shutdown");
    }

    [MenuItem("Tools/Voice/Stop Whisper Server")]
    static void Stop() => Debug.Log("[Whisper] " + (Send("POST", "/shutdown") != null ? "Server stopped." : "No server was running."));

    [MenuItem("Tools/Voice/Whisper Server Status")]
    static void Status() => Debug.Log("[Whisper] " + (Send("GET", "/health") ?? "Not running (it starts with Play mode)."));

    static string Send(string method, string path)
    {
        try
        {
            // Local server: bypass any system proxy.
            using (var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = System.TimeSpan.FromSeconds(2) })
            using (var request = new HttpRequestMessage(new HttpMethod(method), ServerUrl + path))
                return client.SendAsync(request).Result.Content.ReadAsStringAsync().Result;
        }
        catch (System.Exception)
        {
            return null;
        }
    }
}
