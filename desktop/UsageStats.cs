using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// Consent belongs to the Windows user, not the installation. Only the UI
// thread changes a session; the timer and HTTP workers use immutable snapshots.
internal sealed class UsageStats : IDisposable
{
    const string Endpoint = "https://airview.cooskin.cc/api/v1/pulse";
    const int Interval = 120000;
    sealed class Preference {
        public string choice { get; set; }
        public string id { get; set; }
    }

    readonly string file;
    readonly Action<string> publish;
    string choice = "ask", id;
    Timer timer;
    CancellationTokenSource session;
    bool disposed, revoked, synced;

    internal static bool Available(string root, string[] args)
    {
        if (args.Length != 0 && !(args.Length == 1 && args[0] == "--receive")) return false;
        if (!String.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")) ||
            !String.IsNullOrEmpty(Environment.GetEnvironmentVariable("AIRVIEW_DISABLE_USAGE"))) return false;
        var directory = new DirectoryInfo(root);
        for (var item = directory; item != null; item = item.Parent)
            if (item.Name.Equals(".checks", StringComparison.OrdinalIgnoreCase)) return false;
        return !(directory.Name.Equals("dist", StringComparison.OrdinalIgnoreCase) && directory.Parent != null &&
            File.Exists(Path.Combine(directory.Parent.FullName, "package.json")) &&
            Directory.Exists(Path.Combine(directory.Parent.FullName, "desktop")));
    }

    internal UsageStats(string directory, Action<string> publish)
    {
        file = Path.Combine(directory, "usage.json");
        this.publish = publish;
    }

    static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = 256, RecursionLimit = 3 }; }

    Preference Read()
    {
        try {
            var info = new FileInfo(file);
            if (info.Exists && info.Length <= 256) {
                // Permit atomic replacement while a different copy is reading consent.
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var reader = new StreamReader(stream)) {
                    var saved = Json().Deserialize<Preference>(reader.ReadToEnd());
                    if (saved != null && saved.choice == "disabled") return new Preference { choice = "disabled" };
                    if (saved != null && saved.choice == "enabled" && Regex.IsMatch(saved.id ?? "", @"\A[0-9a-f]{32}\z")) return saved;
                }
            }
        } catch { } // Missing, unreadable or malformed consent never enables reporting.
        return new Preference { choice = "ask" };
    }

    void Save(string identifier)
    {
        string directory = Path.GetDirectoryName(file);
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try {
            File.WriteAllText(temporary, identifier == null ? "{\"choice\":\"disabled\"}" :
                Json().Serialize(new { choice = "enabled", id = identifier }));
            if (File.Exists(file)) File.Replace(temporary, file, null);
            else File.Move(temporary, file);
        } finally { try { File.Delete(temporary); } catch { } }
    }

    static string NewId()
    {
        var bytes = new byte[16];
        using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
        return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
    }

    internal void Handle(string command)
    {
        if (disposed || String.IsNullOrEmpty(command) || command.Length > 256) return;
        Dictionary<string, object> request;
        try { request = Json().Deserialize<Dictionary<string, object>>(command); } catch { return; }
        object type, action;
        if (request == null || request.Count != 2 || !request.TryGetValue("type", out type) ||
            (type as string) != "usage" || !request.TryGetValue("action", out action)) return;
        // The desktop UI requests sync only after checking its top-level host
        // and excluding automated browsers. Loading a document is not enough.
        if (!synced && (action as string) != "sync") return;
        try {
            switch (action as string) {
                case "sync": synced = true; Sync(); return;
                case "enable":
                    var saved = Read();
                    if (revoked || saved.id == null) Save(NewId());
                    revoked = false;
                    Sync(); return;
                case "disable":
                    revoked = true;
                    Stop();
                    choice = "disabled";
                    try { Save(null); }
                    catch { File.Delete(file); throw; }
                    Publish(); return;
            }
        } catch {
            Publish();
            publish("{\"type\":\"notice\",\"value\":\"无法保存统计偏好，请检查用户目录的写入权限。\"}");
        }
    }

    void Publish() { publish(Json().Serialize(new { type = "usage", choice })); }

    void Sync()
    {
        if (disposed) return;
        // A failed write must not reactivate a stale opt-in in this process.
        if (revoked) { Publish(); return; }
        var saved = Read();
        choice = saved.choice;
        if (id != saved.id) {
            Stop();
            if (saved.id != null) {
                id = saved.id;
                session = new CancellationTokenSource();
                var token = session.Token;
                timer = new Timer(_ => Post(saved.id, "pulse", token), null, Interval, Interval);
                Task.Run(() => Post(saved.id, "open", token));
            }
        }
        Publish();
    }

    void Post(string identifier, string name, CancellationToken token)
    {
        try {
            // Another running copy may have revoked consent or rotated the ID.
            if (token.IsCancellationRequested || Read().id != identifier) return;
            string version = typeof(UsageStats).Assembly.GetName().Version.ToString(3);
            byte[] body = Encoding.UTF8.GetBytes(Json().Serialize(new { id = identifier, version, @event = name }));
            var request = (HttpWebRequest)WebRequest.Create(Endpoint);
            request.Method = "POST";
            request.ContentType = "application/json";
            request.ContentLength = body.Length;
            request.AllowAutoRedirect = false;
            request.Timeout = request.ReadWriteTimeout = 5000;
            using (token.Register(request.Abort)) {
                token.ThrowIfCancellationRequested();
                using (var output = request.GetRequestStream()) output.Write(body, 0, body.Length);
                using (request.GetResponse()) { }
            }
        } catch (WebException ex) { if (ex.Response != null) ex.Response.Close(); }
        catch { } // No retries, local event queue or interference with playback.
    }

    void Stop()
    {
        if (session == null) return;
        timer.Dispose();
        session.Cancel();
        session.Dispose();
        session = null;
        id = null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (session == null) return;
        timer.Dispose();
        // No wait on shutdown. The server's presence TTL handles a lost close.
        Task.Run(() => {
            session.Cancel();
            session.Dispose();
            Post(id, "close", CancellationToken.None);
        });
    }
}
