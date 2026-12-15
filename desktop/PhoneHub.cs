using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// One explicitly enabled, same-subnet phone session. The mobile client never
// receives a PC path or a general-purpose bridge to the desktop process.
internal sealed class PhoneHub : IDisposable
{
    const int Port = 7190, MaxJobs = 100;
    const string Media = "*.mp4;*.m4v;*.mov;*.webm;*.mkv;*.avi;*.wmv;*.ogv;*.mp3;*.m4a;*.wav;*.aac;*.ogg;*.opus;*.flac;*.weba";
    static readonly string[] Extensions = Media.Replace("*", "").Split(';');
    static readonly string Inbox = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "AirView");
    static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    sealed class DesktopMessage
    {
        public string action { get; set; }
        public string name { get; set; }
        public string id { get; set; }
        public Playback deck { get; set; }
    }
    sealed class Playback
    {
        public string title { get; set; }
        public string[] queue { get; set; }
        public string revision { get; set; }
        public int index { get; set; }
        public double position { get; set; }
        public double duration { get; set; }
        public bool paused { get; set; }
        public double speed { get; set; }
        public int volume { get; set; }
        public long deadline { get; set; }

        // A large library may have thousands of titles. Keep each phone poll
        // small even while playing a movie from the end of the queue.
        public object Page(string requested)
        {
            const int pageSize = 50;
            int count = queue.Length, pages = Math.Max(1, (count + pageSize - 1) / pageSize);
            int page;
            if (!int.TryParse(requested, out page) || page < 0 || page >= pages) page = Math.Max(0, index) / pageSize;
            int offset = page * pageSize;
            return new { title, index, paused, duration, position, speed, volume, deadline, revision,
                count, pages, page, offset, queue = queue.Skip(offset).Take(pageSize).ToArray() };
        }
    }
    internal sealed class MobileMessage
    {
        public string code { get; set; }
        public string action { get; set; }
        public double value { get; set; }
        public string url { get; set; }
        public string revision { get; set; }
    }
    sealed class Session
    {
        public string Id = Token(), Cookie = Token(), Check = Digits(4), Peer;
        public DateTime Last = DateTime.UtcNow;
        public bool Confirmed;
    }
    sealed class Job
    {
        public string Id = Token(), Name, Path, State;
        public bool Outgoing;
        public long Bytes, Size;
        public TcpClient Client;
        public object Summary()
        {
            return new { id = Id, name = Name, outgoing = Outgoing, state = State, bytes = Bytes, size = Size };
        }
    }

    readonly Form owner;
    readonly Action<string> publish;
    readonly object gate = new object();
    readonly List<Job> jobs = new List<Job>();
    readonly HashSet<TcpClient> connections = new HashSet<TcpClient>();
    readonly System.Threading.Timer timer;
    TcpListener server;
    Session session;
    Playback playback;
    DateTime expires, attemptWindow;
    string invite, code, host, name, message;
    byte[] local, mask;
    int attempts;
    bool disposed;

    internal PhoneHub(Form owner, Action<string> publish)
    {
        this.owner = owner;
        this.publish = publish;
        timer = new System.Threading.Timer(Tick, null, Timeout.Infinite, Timeout.Infinite);
    }

    static string Token()
    {
        byte[] token = new byte[18];
        using (var random = RandomNumberGenerator.Create()) random.GetBytes(token);
        return Convert.ToBase64String(token).Replace('+', '-').Replace('/', '_');
    }

    static string Digits(int length)
    {
        var digits = new StringBuilder();
        byte[] bytes = new byte[16];
        using (var random = RandomNumberGenerator.Create()) {
            while (digits.Length < length) {
                random.GetBytes(bytes);
                foreach (byte b in bytes) {
                    if (b < 250) digits.Append((char)('0' + b % 10));
                    if (digits.Length == length) break;
                }
            }
        }
        return digits.ToString();
    }

    static string Json(object data) { return new JavaScriptSerializer().Serialize(data); }
    void Emit(object value)
    {
        if (!disposed) publish(Json(new { type = "phone", value }));
    }
    void Update()
    {
        bool pairing = server != null && session == null;
        Emit(new {
            kind = "state", active = server != null, url = server == null ? "" : "http://" + host + "/",
            name, message, code = pairing ? code : "", invite = pairing ? invite : "",
            expires = pairing ? expires.ToString("o") : "", peer = session == null ? "" : session.Peer,
            paired = session != null && session.Confirmed,
            pending = session == null || session.Confirmed ? null : new { id = session.Id, check = session.Check },
            jobs = jobs.Select(j => j.Summary()).ToArray()
        });
    }
    void Rotate()
    {
        invite = Token(); code = Digits(6);
        expires = DateTime.UtcNow.AddMinutes(5);
    }
    void Tick(object unused)
    {
        lock (gate) {
            if (server == null) return;
            DateTime now = DateTime.UtcNow;
            if (session == null) {
                if (now < expires) return;
                Rotate();
            } else {
                if (now < session.Last.AddMinutes(session.Confirmed ? 30 : 1)) return;
                Disconnect();
            }
            Update();
        }
    }
    void Start(string displayName)
    {
        if (server != null) return;
        try {
            string address = AirPlayReceiver.HomeAddress();
            IPAddress networkMask;
            if (!IPAddress.TryParse(LanFirewall.SubnetMask(address), out networkMask)) {
                message = "未找到家庭网络。请连接家中路由器后再试。"; return;
            }
            IPAddress ip = IPAddress.Parse(address);
            local = ip.GetAddressBytes(); mask = networkMask.GetAddressBytes();
            host = address + ":" + Port;
            name = String.IsNullOrWhiteSpace(displayName) ? "AirView 悦投" : displayName;
            var listener = new TcpListener(ip, Port) { ExclusiveAddressUse = true };
            listener.Start(16);
            server = listener;
            Rotate(); message = "";
            timer.Change(1000, 1000);
            Accept(listener);
        } catch (Exception error) {
            Stop();
            message = error is SocketException ? "无法监听 7190 端口，请先关闭其他悦投窗口后重试。" : "无法开启手机连接，请检查家庭网络。";
        }
    }
    void Disconnect()
    {
        session = null; playback = null;
        foreach (Job job in jobs) if (job.Client != null) Cancel(job);
        jobs.RemoveAll(j => j.Outgoing);
        Rotate();
    }
    void Stop()
    {
        if (server != null) {
            TcpListener listener = server;
            server = null;
            timer.Change(Timeout.Infinite, Timeout.Infinite);
            listener.Stop();
            Disconnect();
            foreach (TcpClient client in connections) client.Close();
        }
        message = "";
    }
    public void Dispose()
    {
        lock (gate) {
            if (disposed) return;
            disposed = true;
            Stop(); timer.Dispose();
        }
    }

    public void Handle(string payload)
    {
        DesktopMessage request;
        try { request = new JavaScriptSerializer { RecursionLimit = 5 }.Deserialize<DesktopMessage>(payload); }
        catch (ArgumentException) { return; }
        catch (InvalidOperationException) { return; }
        if (request == null) return;
        if (request.action == "pick") { PickFiles(); return; }
        lock (gate) {
            if (disposed) return;
            switch (request.action) {
                case "start": Start(request.name); break;
                case "stop": Stop(); break;
                case "refresh": if (server != null && session == null) Rotate(); break;
                case "approve":
                    if (session == null || session.Id != request.id || session.Confirmed) return;
                    session.Confirmed = true; session.Last = DateTime.UtcNow; break;
                case "reject":
                    if (session == null || session.Id != request.id || session.Confirmed) return;
                    Disconnect(); break;
                case "disconnect": Disconnect(); break;
                case "deck":
                    if (session == null || !session.Confirmed || request.deck == null) return;
                    if (request.deck.queue == null) {
                        if (playback == null || playback.revision != request.deck.revision) return;
                        request.deck.queue = playback.queue;
                    }
                    playback = request.deck;
                    return;
                case "cancel":
                    Job job = jobs.Find(item => item.Id == request.id);
                    if (job == null) return;
                    if (job.Client != null) Cancel(job);
                    else jobs.Remove(job);
                    break;
                case "clear": jobs.RemoveAll(j => j.Client == null && j.State != "ready"); break;
                case "folder":
                    try {
                        Directory.CreateDirectory(Inbox);
                        Process.Start(new ProcessStartInfo(Inbox) { UseShellExecute = true });
                    } catch { Emit(new { kind = "notice", text = "无法打开收片文件夹。" }); }
                    return;
                case "sync": break;
                default: return;
            }
            Update();
        }
    }

    void PickFiles()
    {
        Session target;
        lock (gate) {
            target = session;
            if (target == null || !target.Confirmed) return;
        }
        using (var dialog = new OpenFileDialog {
            Title = "选择发送给已配对手机的影音文件", Multiselect = true, RestoreDirectory = true,
            Filter = "影音文件|" + Media, CheckFileExists = true
        }) {
            if (dialog.ShowDialog(owner) != DialogResult.OK) return;
            var picked = new List<Job>();
            foreach (string file in dialog.FileNames.Take(MaxJobs)) {
                try {
                    FileInfo info = new FileInfo(file);
                    if (info.Exists && IsMedia(info.Name) && info.Length > 0)
                        picked.Add(new Job { Name = info.Name, Path = info.FullName, Size = info.Length, State = "ready", Outgoing = true });
                } catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            lock (gate) {
                if (session != target) return;
                int count = Math.Min(picked.Count, MaxJobs - jobs.Count);
                jobs.InsertRange(0, picked.Take(count));
                Update();
                if (count < dialog.FileNames.Length) Emit(new { kind = "notice", text = "部分文件未添加，请检查影音格式或清理传输列表。" });
            }
        }
    }
    static bool IsMedia(string name)
    {
        return Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
    }
    static void Cancel(Job job)
    {
        job.State = "cancelled";
        job.Client.Close();
    }

    async void Accept(TcpListener listener)
    {
        try {
            while (true) {
                TcpClient client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                lock (gate) {
                    if (listener != server) { client.Close(); return; }
                    var remote = ((IPEndPoint)client.Client.RemoteEndPoint).Address;
                    byte[] bytes = remote.GetAddressBytes();
                    if (connections.Count >= 16 || bytes.Where((b, i) => ((b ^ local[i]) & mask[i]) != 0).Any()) {
                        client.Close(); continue;
                    }
                    connections.Add(client);
                    ThreadPool.QueueUserWorkItem(_ => Serve(client, remote.ToString(), listener));
                }
            }
        } catch (Exception) {
            lock (gate) {
                if (listener != server) return;
                Stop(); message = "家庭网络已中断，请重新开启手机连接。"; Update();
            }
        }
    }

    // One HTTP/1.1 request per connection. BufferedStream preserves body bytes
    // that arrive in the same packet as the bounded request headers.
    internal sealed class Request
    {
        public TcpClient Client;
        public Stream Input, Output;
        public string Route, Peer;
        public long Length;
        public bool Sent;
        object response;
        string status, extra;
        readonly Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Header(string name)
        {
            string value;
            return headers.TryGetValue(name, out value) ? value : "";
        }
        public bool Parse()
        {
            Client.SendTimeout = Client.ReceiveTimeout = 15000;
            Output = Client.GetStream();
            Input = new BufferedStream(Output, 16384);
            var lines = new StringBuilder();
            int remaining = 16384;
            while (--remaining >= 0) {
                int b = Input.ReadByte();
                if (b < 0 || b > 127) return false;
                if (b == '\r') continue;
                if (b != '\n') { lines.Append((char)b); continue; }
                if (lines.Length == 0) break;
                string line = lines.ToString(); lines.Clear();
                if (Route == null) {
                    string[] parts = line.Split(' ');
                    if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) return false;
                    Route = parts[0] + " " + parts[1];
                } else {
                    int split = line.IndexOf(':');
                    if (split <= 0) return false;
                    string key = line.Substring(0, split).Trim();
                    if (headers.ContainsKey(key)) return false;
                    headers[key] = line.Substring(split + 1).Trim();
                }
            }
            return remaining >= 0 && Route != null && !headers.ContainsKey("Transfer-Encoding") &&
                (!headers.ContainsKey("Content-Length") || long.TryParse(Header("Content-Length"), NumberStyles.None, CultureInfo.InvariantCulture, out Length));
        }
        public MobileMessage Body()
        {
            if (Length < 1 || Length > 16384) throw new InvalidDataException();
            ContinueIfExpected();
            byte[] data = new byte[Length];
            for (int p = 0; p < data.Length;) {
                int size = Input.Read(data, p, data.Length - p);
                if (size == 0) throw new EndOfStreamException();
                p += size;
            }
            return new JavaScriptSerializer { MaxJsonLength = 16384, RecursionLimit = 3 }.Deserialize<MobileMessage>(Utf8.GetString(data));
        }
        public void ContinueIfExpected()
        {
            if (!Header("Expect").Equals("100-continue", StringComparison.OrdinalIgnoreCase)) return;
            byte[] reply = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
            Output.Write(reply, 0, reply.Length);
        }
        public void Begin(string status, string mime, long length, string extra)
        {
            Sent = true;
            byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: " + mime + "\r\nContent-Length: " + length +
                "\r\nConnection: close\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\n" +
                "Content-Security-Policy: default-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'\r\n" + extra + "\r\n");
            Output.Write(head, 0, head.Length);
        }
        public void Reply(object value, string extra = "", string status = "200 OK")
        {
            response = value;
            this.extra = extra;
            this.status = status;
        }
        // Call only after leaving the session lock: slow mobile connections
        // must never hold up desktop approval, cancellation or shutdown.
        public void FlushReply()
        {
            if (response == null || Sent) return;
            byte[] body = Utf8.GetBytes(Json(response));
            Begin(status, "application/json; charset=utf-8", body.Length, extra);
            Output.Write(body, 0, body.Length);
        }
        public void Error(string text) { Reply(new { error = text }, "", "400 Bad Request"); }
    }

    static readonly HashSet<string> Assets = new HashSet<string>(StringComparer.Ordinal) {
        "phone/index.html", "phone/phone.js", "phone/phone.css", "art/airview.png",
        "lucide/monitor-smartphone.png", "lucide/shield-check.png", "lucide/monitor-play.png",
        "lucide/volume_up.png", "lucide/volume_off.png", "lucide/speed.png", "lucide/timer.png",
        "lucide/file_upload.png", "lucide/send.png", "lucide/settings_remote.png", "lucide/film.png", "lucide/link.png",
        "icons/skip_previous.png", "icons/replay_10.png", "icons/play_arrow.png", "icons/pause.png", "icons/forward_10.png", "icons/skip_next.png"
    };
    static bool StaticAsset(Request r)
    {
        if (!r.Route.StartsWith("GET /", StringComparison.Ordinal)) return false;
        string key = r.Route.Substring(5);
        if (key == "" || key == "phone/") key = "phone/index.html";
        if (!Assets.Contains(key)) return false;
        string mime = key.EndsWith(".css") ? "text/css" : key.EndsWith(".js") ? "application/javascript" : key.EndsWith(".png") ? "image/png" : "text/html; charset=utf-8";
        byte[] body = File.ReadAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, key));
        r.Begin("200 OK", mime, body.Length, "");
        r.Output.Write(body, 0, body.Length);
        return true;
    }
    void Serve(TcpClient client, string peer, TcpListener listener)
    {
        var r = new Request { Client = client, Peer = peer };
        try {
            if (!r.Parse() || r.Header("Host") != host) return;
            if (StaticAsset(r)) return;
            bool download = r.Route.StartsWith("GET /airview/download/", StringComparison.Ordinal);
            if ((!download && r.Header("X-AirView") != "1") ||
                (r.Header("Origin") != "" && r.Header("Origin") != "http://" + host)) return;
            // The phone sends {} on leave. Read it before replying even when
            // headers and body arrive in separate packets, or Windows can RST
            // the connection on close before the browser receives Set-Cookie.
            bool jsonRequest = r.Route == "POST /airview/pair" || r.Route == "POST /airview/control" ||
                (r.Route == "POST /airview/leave" && r.Length > 0);
            MobileMessage command = jsonRequest ? r.Body() : null;
            Job job = null;
            lock (gate) {
                if (server != listener) return;
                if (r.Route == "POST /airview/pair") { Pair(r, command); return; }
                if (session == null || session.Peer != peer || !r.Header("Cookie").Split(';').Any(s => s.Trim() == "avphone=" + session.Cookie)) {
                    r.Reply(new { state = "guest" }, "", r.Route == "GET /airview/state" ? "200 OK" : "401 Unauthorized"); return;
                }
                if (r.Route == "POST /airview/leave") {
                    Disconnect(); Update();
                    r.Reply(new { state = "guest" }, "Set-Cookie: avphone=; Path=/airview/; Max-Age=0; HttpOnly; SameSite=Strict\r\n"); return;
                }
                if (!session.Confirmed) { r.Reply(new { state = "waiting", check = session.Check }); return; }
                session.Last = DateTime.UtcNow;
                if (r.Route == "GET /airview/state") {
                    r.Reply(new { state = "connected", name, deck = playback == null ? null : playback.Page(r.Header("X-AirView-Page")),
                        files = jobs.Where(j => j.Outgoing && j.State != "cancelled").Select(j => j.Summary()).ToArray() }); return;
                }
                if (r.Route == "POST /airview/control") { Control(r, command); return; }
                if (download) job = Download(r);
                else if (r.Route == "POST /airview/upload") job = Upload(r);
                else { r.Error("未找到操作。"); return; }
                if (job == null) return;
                job.Client = client; job.Bytes = 0; job.State = "running"; Update();
            }
            Transfer(r, job);
        } catch (Exception) {
            if (!r.Sent && r.Output != null) r.Error("请求未完成，请重试。");
        } finally {
            try { r.FlushReply(); } catch (IOException) { } catch (ObjectDisposedException) { }
            client.Close();
            lock (gate) connections.Remove(client);
        }
    }

    void Pair(Request r, MobileMessage request)
    {
        if (session != null) { r.Error("电脑正在连接其他手机，请先在电脑上断开。"); return; }
        DateTime now = DateTime.UtcNow;
        if (now >= attemptWindow) { attempts = 0; attemptWindow = now.AddMinutes(1); }
        if (request == null || now >= expires || (request.code != invite && (++attempts > 8 || request.code != code))) {
            r.Error(attempts > 8 ? "请扫码连接，或稍后再试。" : "临时码已失效，请查看电脑上的新码。"); return;
        }
        session = new Session { Peer = r.Peer };
        Update();
        r.Reply(new { state = "waiting", check = session.Check },
            "Set-Cookie: avphone=" + session.Cookie + "; Path=/airview/; HttpOnly; SameSite=Strict\r\n");
    }

    void Control(Request r, MobileMessage request)
    {
        if (request == null) { r.Error("操作无效"); return; }
        double v = request.value;
        bool valid;
        switch (request.action) {
            case "toggle": case "previous": case "next": case "back": case "forward": valid = true; break;
            case "seek": valid = playback != null && v >= 0 && v <= playback.duration; break;
            case "volume": valid = v >= 0 && v <= 100 && v == Math.Floor(v); break;
            case "timer": valid = v >= 0 && v <= 480 && v == Math.Floor(v); break;
            case "speed": valid = new[] { .5, .75, 1, 1.25, 1.5, 1.75, 2, 3 }.Contains(v); break;
            case "play": valid = playback != null && playback.revision == request.revision &&
                v >= 0 && v < playback.queue.Length && v == Math.Floor(v); break;
            case "link":
                Uri uri;
                if (request.url == null || request.url.Length > 4096 || !Uri.TryCreate(request.url, UriKind.Absolute, out uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || !String.IsNullOrEmpty(uri.UserInfo)) {
                    r.Error("请输入有效的 HTTP 或 HTTPS 链接。"); return;
                }
                Emit(new { kind = "link", url = uri.AbsoluteUri });
                r.Reply(new { ok = true }); return;
            default: valid = false; break;
        }
        if (!valid) { r.Error("请刷新播放状态后重试。"); return; }
        Emit(new { kind = "control", action = request.action, value = v, revision = request.revision });
        r.Reply(new { ok = true });
    }

    Job Download(Request r)
    {
        Job job = jobs.Find(j => j.Outgoing && r.Route == "GET /airview/download/" + j.Id);
        if (job == null || job.Client != null || job.State == "cancelled") {
            r.Error("该文件暂时无法下载。"); return null;
        }
        return job;
    }
    Job Upload(Request r)
    {
        if (jobs.Count >= MaxJobs) { r.Error("传输列表已满，请先在电脑上清理。"); return null; }
        if (r.Length < 1 || r.Length > 64L * 1024 * 1024 * 1024) { r.Error("请选择大小在 64 GB 以内的非空影音文件。"); return null; }
        string file = Uri.UnescapeDataString(r.Header("X-File-Name")).Trim();
        if (file.Length > 160 || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || file.StartsWith(".") ||
            Regex.IsMatch(file, @"^(con|prn|aux|nul|com[1-9]|lpt[1-9])\s*\.", RegexOptions.IgnoreCase) || !IsMedia(file)) {
            r.Error("请检查文件名并选择支持的影音格式。"); return null;
        }
        Job job = new Job { Name = file, Size = r.Length };
        jobs.Insert(0, job);
        return job;
    }
    void Copy(Stream input, Stream output, Job job)
    {
        byte[] buffer = new byte[128 * 1024];
        Stopwatch watch = Stopwatch.StartNew();
        long written = 0;
        while (written < job.Size) {
            int read = input.Read(buffer, 0, (int)Math.Min(job.Size - written, buffer.Length));
            if (read == 0) throw new EndOfStreamException();
            output.Write(buffer, 0, read);
            written += read;
            if (watch.ElapsedMilliseconds >= 250) {
                lock (gate) {
                    if (job.State != "running") throw new OperationCanceledException();
                    session.Last = DateTime.UtcNow;
                    job.Bytes = written; Update();
                }
                watch.Restart();
            }
        }
    }
    static string Commit(string part, string file)
    {
        string stem = Path.GetFileNameWithoutExtension(file), ext = Path.GetExtension(file);
        for (int n = 0; n < 10000; n++) {
            string path = Path.Combine(Inbox, n == 0 ? file : stem + " (" + n + ")" + ext);
            try { File.Move(part, path); return path; }
            catch (IOException) { if (!File.Exists(path)) throw; }
        }
        throw new IOException();
    }
    void Transfer(Request r, Job job)
    {
        string part = null;
        try {
            if (job.Outgoing) {
                using (var file = new FileStream(job.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan)) {
                    if (file.Length != job.Size) throw new IOException();
                    r.Begin("200 OK", "application/octet-stream", job.Size,
                        "Content-Disposition: attachment; filename=\"AirView" + Path.GetExtension(job.Name) + "\"; filename*=UTF-8''" + Uri.EscapeDataString(job.Name) + "\r\n");
                    Copy(file, r.Output, job);
                }
            } else {
                Directory.CreateDirectory(Inbox);
                part = Path.Combine(Inbox, job.Id + ".part");
                using (var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.SequentialScan)) {
                    r.ContinueIfExpected();
                    Copy(r.Input, file, job);
                }
            }
            lock (gate) {
                if (job.State != "running") return;
                if (!job.Outgoing) {
                    string path = Commit(part, job.Name); part = null;
                    job.Name = Path.GetFileName(path);
                    Emit(new { kind = "received", path });
                }
                job.State = "done"; job.Bytes = job.Size;
            }
            if (!job.Outgoing) r.Reply(new { ok = true, name = job.Name });
        } finally {
            if (part != null) { try { File.Delete(part); } catch { } }
            lock (gate) {
                job.Client = null;
                if (job.State == "running") job.State = "failed";
                Update();
            }
        }
    }
}
