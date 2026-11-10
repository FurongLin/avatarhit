using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityEngine;

// The final comment is typed in a browser on the same computer. Network workers only queue text;
// UserStudy receives it on Unity's main thread and confirms the actual CSV save before HTTP success.
[DisallowMultipleComponent]
public sealed class StudyQuestionnaireWeb : MonoBehaviour
{
    public event Action<string> ResponseReceived;
    public string Url { get; private set; } = string.Empty;

    const int MaxBodyBytes = 65536, MaxTextCharacters = 4000;
    const string ResourceName = "StudyQuestionnaireWebTemplate";
    ServerState server;
    StudyQuestionnaireResponse currentResponse;
    bool restoredBackground = true, previousRunInBackground;

    sealed class Submission
    {
        public readonly string Text;
        public readonly ManualResetEventSlim Completed = new ManualResetEventSlim(false);
        public bool Dispatched, Saved, Finished;
        public string Message = string.Empty;

        public Submission(string text) { Text = text; }
    }

    sealed class ServerState
    {
        public readonly object Gate = new object();
        public HttpListener Listener;
        public Thread Acceptor;
        public string Token, Origin, Page;
        public volatile bool Closed;
        public Submission Pending;
        public bool Saved;
        public string Receipt = string.Empty;
        public DateTime CloseAfterUtc;
    }

    // Call on the main thread after Q1-Q4 have been answered. Reopening the same form retains its URL.
    public bool TryOpen(StudyQuestionnaireResponse response, out string error)
    {
        error = string.Empty;
        if (response == null || !response.IsComparative || response.IsSaved)
        {
            error = "The final questionnaire is not available for a comment.";
            return false;
        }
        for (int i = 0; i < 4; i++)
        {
            if (response.GetOption(i) >= 0) continue;
            error = "Please answer the four comparison questions first.";
            return false;
        }
        if (server != null && !server.Closed && ReferenceEquals(currentResponse, response))
        {
            Application.OpenURL(Url);
            return true;
        }

        Close();
        ServerState started = null;
        try
        {
            TextAsset asset = Resources.Load<TextAsset>(ResourceName);
            if (asset == null) throw new InvalidOperationException("The comment page is missing from Resources.");
            string token;
            using (RandomNumberGenerator random = RandomNumberGenerator.Create())
            {
                byte[] bytes = new byte[32];
                random.GetBytes(bytes);
                token = Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            }
            Exception lastError = null;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                int port;
                var probe = new TcpListener(IPAddress.Loopback, 0);
                try
                {
                    probe.Start();
                    port = ((IPEndPoint)probe.LocalEndpoint).Port;
                }
                finally { probe.Stop(); }
                string origin = "http://127.0.0.1:" + port;
                var listener = new HttpListener();
                listener.Prefixes.Add(origin + "/");
                try
                {
                    listener.Start();
                    started = new ServerState
                    {
                        Listener = listener, Token = token, Origin = origin,
                        Page = asset.text.Replace("__QUESTION_TEXT__", WebUtility.HtmlEncode(response.Questions[4].Text))
                    };
                    break;
                }
                catch (Exception exception)
                {
                    listener.Close();
                    lastError = exception;
                }
            }
            if (started == null) throw new IOException("The local comment page could not start.", lastError);
            ServerState state = started;
            state.Acceptor = new Thread(() => AcceptRequests(state)) { IsBackground = true, Name = "Study questionnaire browser" };
            server = state;
            currentResponse = response;
            Url = state.Origin + "/?token=" + Uri.EscapeDataString(state.Token);
            previousRunInBackground = Application.runInBackground;
            restoredBackground = false;
            Application.runInBackground = true;
            state.Acceptor.Start();
            Application.OpenURL(Url);
            return true;
        }
        catch (Exception exception)
        {
            if (server == null && started != null) Stop(started);
            Close();
            error = "Could not open the local comment page: " + exception.Message;
            return false;
        }
    }

    void Update()
    {
        ServerState state = server;
        if (state == null || state.Closed) return;
        Submission pending;
        bool close;
        lock (state.Gate)
        {
            close = state.Saved && DateTime.UtcNow >= state.CloseAfterUtc;
            pending = state.Pending;
            if (pending != null && !pending.Dispatched && !pending.Finished)
                pending.Dispatched = true;
            else pending = null;
        }
        if (close) { Close(); return; }
        if (pending == null) return;
        try
        {
            Action<string> handler = ResponseReceived;
            if (handler != null) handler(pending.Text);
            else Complete(false, "The experiment is not ready to save. Please return to it and try again.");
        }
        catch (Exception exception)
        {
            Complete(false, "Your answer could not be saved. Please submit again.");
            Debug.LogException(exception);
        }
    }

    // Call from ResponseReceived after the CSV write; a received POST alone never means saved.
    public void Complete(bool saved, string message)
    {
        ServerState state = server;
        if (state == null || state.Closed) return;
        lock (state.Gate)
        {
            if (saved)
            {
                state.Saved = true;
                state.Receipt = string.IsNullOrWhiteSpace(message) ? "Your response has been saved. Thank you." : message;
                state.CloseAfterUtc = DateTime.UtcNow.AddSeconds(60);
            }
            Submission pending = state.Pending;
            if (pending == null || pending.Finished) return;
            pending.Saved = saved;
            pending.Message = string.IsNullOrWhiteSpace(message)
                ? saved ? "Your response has been saved. Thank you." : "Your answer could not be saved. Please submit again."
                : message;
            pending.Finished = true;
            pending.Completed.Set();
        }
    }

    public void Close()
    {
        ServerState state = server;
        server = null;
        currentResponse = null;
        Url = string.Empty;
        if (state != null) Stop(state);
        if (!restoredBackground)
        {
            Application.runInBackground = previousRunInBackground;
            restoredBackground = true;
        }
    }

    void OnDisable() { Close(); }
    void OnDestroy() { Close(); }

    static void Stop(ServerState state)
    {
        lock (state.Gate)
        {
            state.Closed = true;
            if (state.Pending != null && !state.Pending.Finished)
            {
                state.Pending.Message = "The experiment has closed this questionnaire.";
                state.Pending.Finished = true;
                state.Pending.Completed.Set();
            }
        }
        try { state.Listener.Stop(); } catch (Exception) { }
        try { state.Listener.Close(); } catch (Exception) { }
        if (state.Acceptor != null && state.Acceptor != Thread.CurrentThread && state.Acceptor.IsAlive)
            state.Acceptor.Join(100);
    }

    static void AcceptRequests(ServerState state)
    {
        while (!state.Closed)
        {
            try
            {
                HttpListenerContext context = state.Listener.GetContext();
                ThreadPool.QueueUserWorkItem(_ => HandleRequest(state, context));
            }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception) { break; }
        }
    }

    static void HandleRequest(ServerState state, HttpListenerContext context)
    {
        try
        {
            AddHeaders(context.Response);
            if (state.Closed) { ReplyJson(context, 503, false, "This questionnaire has closed."); return; }
            if (!TokenMatches(state.Token, context.Request.QueryString["token"]))
            {
                ReplyJson(context, 403, false, "This questionnaire link is not valid.");
                return;
            }
            string requestOrigin = context.Request.Headers["Origin"];
            if (!string.IsNullOrEmpty(requestOrigin) && !string.Equals(requestOrigin, state.Origin, StringComparison.Ordinal))
            {
                ReplyJson(context, 403, false, "This request did not come from the questionnaire page.");
                return;
            }
            string route = context.Request.Url.AbsolutePath;
            if (context.Request.HttpMethod == "GET" && route == "/")
            {
                Reply(context, 200, "text/html; charset=utf-8", state.Page);
                return;
            }
            if (context.Request.HttpMethod == "GET" && route == "/status")
            {
                bool saved;
                string receipt;
                lock (state.Gate) { saved = state.Saved; receipt = state.Receipt; }
                ReplyJson(context, 200, saved, receipt);
                return;
            }
            if (context.Request.HttpMethod != "POST" || route != "/submit")
            {
                ReplyJson(context, 404, false, "This page was not found.");
                return;
            }
            if (context.Request.ContentType == null ||
                !context.Request.ContentType.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
            {
                ReplyJson(context, 415, false, "Please submit using the questionnaire page.");
                return;
            }
            if (context.Request.ContentLength64 > MaxBodyBytes)
            {
                ReplyJson(context, 413, false, "Please keep your comment within 4,000 characters.");
                return;
            }
            string text;
            using (var body = new MemoryStream())
            {
                byte[] buffer = new byte[2048];
                int read;
                while ((read = context.Request.InputStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (body.Length + read > MaxBodyBytes)
                    {
                        ReplyJson(context, 413, false, "Please keep your comment within 4,000 characters.");
                        return;
                    }
                    body.Write(buffer, 0, read);
                }
                text = ReadText(Encoding.UTF8.GetString(body.ToArray()));
            }
            if (string.IsNullOrWhiteSpace(text) || text.Length > MaxTextCharacters)
            {
                ReplyJson(context, 400, false, string.IsNullOrWhiteSpace(text)
                    ? "Please enter a comment before submitting." : "Please keep your comment within 4,000 characters.");
                return;
            }
            var submission = new Submission(text);
            bool alreadySaved, alreadyPending;
            string savedReceipt;
            lock (state.Gate)
            {
                alreadySaved = state.Saved;
                alreadyPending = state.Pending != null;
                savedReceipt = state.Receipt;
                if (!alreadySaved && !alreadyPending) state.Pending = submission;
            }
            if (alreadySaved || alreadyPending)
            {
                submission.Completed.Dispose();
                ReplyJson(context, alreadySaved ? 200 : 409, alreadySaved,
                    alreadySaved ? savedReceipt : "Your previous submission is still being saved. Please wait.");
                return;
            }
            bool completed = submission.Completed.Wait(TimeSpan.FromSeconds(90));
            lock (state.Gate)
            {
                if (ReferenceEquals(state.Pending, submission)) state.Pending = null;
            }
            submission.Completed.Dispose();
            ReplyJson(context, completed ? submission.Saved ? 200 : 503 : 504,
                completed && submission.Saved, completed ? submission.Message
                : "The experiment is not responding. Return to it and then submit again.");
        }
        catch (Exception)
        {
            try { ReplyJson(context, 400, false, "This submission could not be processed. Please try again."); }
            catch (Exception) { }
        }
        finally
        {
            try { context.Response.Close(); }
            catch (Exception) { }
        }
    }

    static string ReadText(string body)
    {
        string text = null;
        foreach (string field in body.Split('&'))
        {
            int equals = field.IndexOf('=');
            if (equals < 0) continue;
            string key = Uri.UnescapeDataString(field.Substring(0, equals).Replace('+', ' '));
            if (key != "text") continue;
            if (text != null) throw new InvalidDataException("Duplicate comment field.");
            text = Uri.UnescapeDataString(field.Substring(equals + 1).Replace('+', ' '));
        }
        return text;
    }

    static bool TokenMatches(string expected, string actual)
    {
        if (actual == null || actual.Length != expected.Length) return false;
        int difference = 0;
        for (int i = 0; i < expected.Length; i++) difference |= expected[i] ^ actual[i];
        return difference == 0;
    }

    static void AddHeaders(HttpListenerResponse response)
    {
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; " +
            "script-src 'unsafe-inline'; connect-src 'self'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'";
    }

    static void ReplyJson(HttpListenerContext context, int code, bool saved, string message)
    {
        Reply(context, code, "application/json; charset=utf-8", "{\"saved\":" + (saved ? "true" : "false") +
            ",\"message\":" + JsonString(message ?? string.Empty) + "}");
    }

    static void Reply(HttpListenerContext context, int code, string type, string contents)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(contents);
        context.Response.StatusCode = code;
        context.Response.ContentType = type;
        context.Response.ContentLength64 = bytes.Length;
        context.Response.OutputStream.Write(bytes, 0, bytes.Length);
    }

    static string JsonString(string text)
    {
        var result = new StringBuilder("\"");
        foreach (char character in text)
        {
            switch (character)
            {
                case '"': result.Append("\\\""); break;
                case '\\': result.Append("\\\\"); break;
                case '\r': result.Append("\\r"); break;
                case '\n': result.Append("\\n"); break;
                case '\t': result.Append("\\t"); break;
                default:
                    if (character < 32) result.Append("\\u").Append(((int)character).ToString("x4"));
                    else result.Append(character);
                    break;
            }
        }
        return result.Append('"').ToString();
    }
}
