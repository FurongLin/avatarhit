using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace UnityEngine
{
    public sealed class DisallowMultipleComponent : Attribute { }
    public class MonoBehaviour { }
    public sealed class TextAsset { public string text; }
    public static class Resources
    {
        public static T Load<T>(string name) where T : class => new TextAsset
        {
            text = File.ReadAllText("Assets/Resources/" + name + ".txt", Encoding.UTF8)
        } as T;
    }
    public static class Application
    {
        public static bool runInBackground;
        public static string LastOpened;
        public static void OpenURL(string url) { LastOpened = url; }
    }
    public static class Debug { public static void LogException(Exception exception) { throw exception; } }
}

static class Program
{
    static readonly List<string> checks = new List<string>();
    static readonly MethodInfo update = typeof(StudyQuestionnaireWeb).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic);
    static void Check(bool passed, string name)
    {
        if (!passed) throw new InvalidOperationException(name);
        checks.Add(name);
    }
    static string Endpoint(string url, string route)
    {
        var uri = new Uri(url);
        return uri.GetLeftPart(UriPartial.Authority) + route + uri.Query;
    }
    static HttpResponseMessage Request(Task<HttpResponseMessage> task, StudyQuestionnaireWeb web = null)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(8);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            if (web != null) update.Invoke(web, null);
            Thread.Sleep(10);
        }
        return task.GetAwaiter().GetResult();
    }
    static void Main()
    {
        var metadata = new StudyQuestionnaireMetadata { participantId = "TEST_ONLY", sessionId = "TEST_ONLY_WEB", interfaceMode = "Experiment" };
        var response = new StudyQuestionnaireResponse(metadata, true);
        var web = new StudyQuestionnaireWeb();
        using (var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) })
        {
            try
            {
                Check(!web.TryOpen(response, out _) && string.IsNullOrEmpty(web.Url), "Browser waits for all four comparative choices");
                for (int i = 0; i < 4; i++) response.SetOption(i, i % 3);
                Check(web.TryOpen(response, out string error), "HttpListener starts on Windows loopback without elevation: " + error);
                string url = web.Url;
                Check(url.StartsWith("http://127.0.0.1:") && new Uri(url).Query.Length > 40, "Only loopback is bound and the URL has an unguessable token");
                Check(UnityEngine.Application.runInBackground, "Unity continues updating after the browser gains focus");
                Check(web.TryOpen(response, out _) && web.Url == url, "Reopening the same questionnaire retains the server and token");
                var page = Request(client.GetAsync(url));
                string html = page.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                Check(page.StatusCode == HttpStatusCode.OK && html.Contains(response.Questions[4].Text) &&
                    !html.Contains("__QUESTION_TEXT__") && !html.Contains(metadata.sessionId), "Page contains only the requested Q5 and no participant metadata");
                Check(page.Headers.Contains("Content-Security-Policy") && page.Headers.Contains("Referrer-Policy"), "Browser responses disable external resources and referral disclosure");
                var unauthorized = Request(client.GetAsync(new Uri(url).GetLeftPart(UriPartial.Authority) + "/"));
                Check(unauthorized.StatusCode == HttpStatusCode.Forbidden, "Requests without a valid token are rejected");
                var blank = Request(client.PostAsync(Endpoint(url, "/submit"), new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("text", "  ") })));
                Check(blank.StatusCode == HttpStatusCode.BadRequest && !response.IsComplete, "Blank comments are rejected without invoking save");
                var excessive = Request(client.PostAsync(Endpoint(url, "/submit"), new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("text", new string('x', 4001)) })));
                Check(excessive.StatusCode == HttpStatusCode.BadRequest, "Comments longer than 4,000 characters are rejected");
                var crossOrigin = new HttpRequestMessage(HttpMethod.Post, Endpoint(url, "/submit"))
                {
                    Content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("text", "comment") })
                };
                crossOrigin.Headers.Add("Origin", "https://unrelated.example");
                Check(Request(client.SendAsync(crossOrigin)).StatusCode == HttpStatusCode.Forbidden, "Cross-origin submissions are rejected");
                int received = 0, callbackThread = -1;
                string receivedText = null;
                Action<string> collect = text => { received++; callbackThread = Thread.CurrentThread.ManagedThreadId; receivedText = text; };
                web.ResponseReceived += collect;
                var first = client.PostAsync(Endpoint(url, "/submit"), new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("text", "Helpful, \"clear\" feedback.\r\n中文 comment.") }));
                DateTime queuedDeadline = DateTime.UtcNow.AddSeconds(3);
                while (received == 0 && DateTime.UtcNow < queuedDeadline) { update.Invoke(web, null); Thread.Sleep(10); }
                Check(received == 1 && !first.IsCompleted && callbackThread == Thread.CurrentThread.ManagedThreadId,
                    "POST waits for save confirmation and invokes callback only in main-thread Update");
                var duplicate = Request(client.PostAsync(Endpoint(url, "/submit"), new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("text", "duplicate") })));
                Check(duplicate.StatusCode == HttpStatusCode.Conflict && received == 1, "Concurrent submissions cannot create duplicate save callbacks");
                Check(receivedText == "Helpful, \"clear\" feedback.\r\n中文 comment.", "Browser form decoding preserves Unicode, quotes, commas and line breaks");
                web.Complete(false, "Test write failure; please retry.");
                var failed = Request(first);
                Check(failed.StatusCode == HttpStatusCode.ServiceUnavailable && !JsonDocument.Parse(failed.Content.ReadAsStringAsync().GetAwaiter().GetResult()).RootElement.GetProperty("saved").GetBoolean(),
                    "A failed CSV write is shown as failure rather than success");
                web.ResponseReceived -= collect;
                string savedPath = null;
                string testDirectory = "tmp/questionnaire-20261110/web-output-" + Guid.NewGuid().ToString("N");
                web.ResponseReceived += text =>
                {
                    received++;
                    response.FreeText = text;
                    bool saved = StudyQuestionnaireCsvStore.TrySave(testDirectory, response, out savedPath, out string saveError);
                    web.Complete(saved, saved ? "Saved successfully. You may close this page." : saveError);
                };
                string maxUnicode = new string('测', 4000);
                var retried = Request(client.PostAsync(Endpoint(url, "/submit"), new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("text", maxUnicode) })), web);
                Check(retried.StatusCode == HttpStatusCode.OK && response.IsSaved && File.Exists(savedPath) && response.FreeText == maxUnicode,
                    "A failed submission can retry and 4,000 Unicode characters save through the actual CSV layer");
                var status = Request(client.GetAsync(Endpoint(url, "/status")));
                Check(JsonDocument.Parse(status.Content.ReadAsStringAsync().GetAwaiter().GetResult()).RootElement.GetProperty("saved").GetBoolean(), "Reloaded page can retrieve confirmed save status");
                var afterSave = Request(client.PostAsync(Endpoint(url, "/submit"), new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("text", "again") })));
                Check(afterSave.StatusCode == HttpStatusCode.OK && received == 2 && Directory.GetFiles(testDirectory, "*.csv").Length == 1,
                    "Repeated browser submit after save returns receipt without duplicate data");
                web.Close();
                Check(string.IsNullOrEmpty(web.Url) && !UnityEngine.Application.runInBackground, "Closing clears URL and restores the previous background setting");
                bool refused = false;
                try { Request(client.GetAsync(url)); } catch (HttpRequestException) { refused = true; }
                Check(refused, "Closing releases the listening socket");
            }
            finally { web.Close(); }
        }
        string result = JsonSerializer.Serialize(new { passed = true, check_count = checks.Count, checks }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText("tmp/questionnaire-20261110/web-regression-results.json", result, Encoding.UTF8);
        Console.WriteLine(result);
    }
}
