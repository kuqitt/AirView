using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// UI-thread state machine. Network, file hashing and the install handshake run
// off the WebView thread, so switching pages never interrupts an update.
internal sealed class UpdateClient : IDisposable
{
    sealed class Request {
        public string action { get; set; }
        public string source { get; set; }
        public bool auto { get; set; }
    }
    sealed class Settings {
        public bool auto = true;
        public string source = "", lastCheck = "";
    }
    readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 16384, RecursionLimit = 5 };
    readonly Version current = Version.Parse(typeof(UpdateClient).Assembly.GetName().Version.ToString(3));
    readonly Action<string> publish;
    readonly Action restart;
    readonly Func<bool> receiving;
    readonly string storage, settingsFile;
    readonly bool preview;
    Settings settings = new Settings();
    string state = "idle", message = "", retry = "check", job;
    UpdateRelease release;
    byte[] manifest;
    long received;
    bool synced, disposed, installing, manualCancel;
    CancellationTokenSource transfer;

    internal UpdateClient(string storage, bool preview, Action<string> publish, Func<bool> receiving, Action restart)
    {
        this.storage = storage; this.preview = preview; this.publish = publish;
        this.receiving = receiving; this.restart = restart;
        settingsFile = Path.Combine(storage, "settings.json");
        if (preview) return;
        try {
            if (File.Exists(settingsFile)) {
                var saved = json.Deserialize<Settings>(File.ReadAllText(settingsFile));
                if (saved != null && UpdateTransport.ValidSource(saved.source)) settings = saved;
            }
        } catch { settings.auto = false; message = "未能读取更新设置，请重新配置。"; }
        string result = Environment.GetEnvironmentVariable("AIRVIEW_UPDATE_RESULT");
        Environment.SetEnvironmentVariable("AIRVIEW_UPDATE_RESULT", null);
        if (!String.IsNullOrEmpty(result)) message = result;
        Task.Run((Action)CleanOldJobs);
    }

    void Publish()
    {
        if (disposed) return;
        publish(json.Serialize(new { type = "update", value = new {
            state, current = current.ToString(), latest = release == null ? "" : release.Version.ToString(),
            notes = release == null ? "" : release.Notes, size = release == null ? 0L : release.Size,
            received, message, settings.source, settings.auto, @checked = settings.lastCheck, retry,
            channel = settings.source == "" ? "GitHub Releases · 官方公开版" : settings.source
        }}));
    }

    void Status(string next, string text = "", string action = "check")
    {
        state = next; message = text; retry = action;
        Publish();
    }

    void Save(Settings value)
    {
        Directory.CreateDirectory(storage);
        string temporary = Path.Combine(storage, Guid.NewGuid().ToString("N") + ".tmp");
        try {
            File.WriteAllText(temporary, json.Serialize(value));
            if (File.Exists(settingsFile)) File.Replace(temporary, settingsFile, null);
            else File.Move(temporary, settingsFile);
            settings = value;
        } finally { try { File.Delete(temporary); } catch { } }
    }

    void Configure(Request request)
    {
        bool changed = request.source != settings.source;
        if (!UpdateTransport.ValidSource(request.source)) {
            message = "请输入有效的 HTTPS 更新清单地址。"; Publish(); return;
        }
        try { Save(new Settings { source = request.source, auto = request.auto, lastCheck = changed ? "" : settings.lastCheck }); }
        catch { message = "未能保存更新设置，请检查用户目录的写入权限。"; Publish(); return; }
        if (changed) {
            ResetRelease(); Status("idle", "已切换更新来源。");
        } else Publish();
    }

    internal void Handle(string payload)
    {
        Request request;
        try { request = json.Deserialize<Request>(payload); } catch { return; }
        if (request == null || disposed) return;
        if (request.action == "sync") {
            bool first = !synced;
            synced = true; Publish();
            if (first && !preview) {
                if (message != "") publish(json.Serialize(new { type = "notice", value = message }));
                else if (settings.auto) Fetch(false);
            }
            return;
        }
        if (preview || installing) return;
        if (transfer != null) {
            if (request.action == "cancel" && state == "downloading") { manualCancel = true; transfer.Cancel(); }
            return;
        }
        switch (request.action) {
            case "configure": Configure(request); break;
            case "check": Fetch(false); break;
            case "download": if (release != null && release.Version > current) Fetch(true); break;
            case "install": if (job != null && (state == "ready" || (state == "error" && retry == "install"))) Install(); break;
        }
    }

    void ResetRelease()
    {
        release = null; manifest = null; received = 0;
        DiscardJob();
    }

    async void Fetch(bool download)
    {
        if (!download) ResetRelease();
        else { DiscardJob(); received = 0; }
        var pending = transfer = new CancellationTokenSource();
        var token = pending.Token;
        pending.CancelAfter(TimeSpan.FromSeconds(download ? 1800 : 25));
        string source = settings.source;
        string stage = null;
        Status(download ? "downloading" : "checking");
        try {
            if (!download) {
                byte[] document = await Task.Run(() => {
                    using (var output = new MemoryStream()) {
                        UpdateTransport.Fetch(source, null, output, null, token);
                        return output.ToArray();
                    }
                });
                token.ThrowIfCancellationRequested();
                release = UpdateRelease.Parse(document); manifest = document;
                settings.lastCheck = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                try { Save(settings); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                if (release.Version > current) Status("available");
                else Status("current", release.Version < current ? "当前版本高于此更新来源中的版本。" : "");
                return;
            }
            stage = Path.Combine(storage, Guid.NewGuid().ToString("N"));
            var progress = new Progress<long>(value => {
                if (transfer == pending && state == "downloading") { received = value; Publish(); }
            });
            var package = Path.Combine(stage, "package.zip");
            await Task.Run(() => {
                Directory.CreateDirectory(stage);
                File.WriteAllBytes(Path.Combine(stage, "manifest.json"), manifest);
                using (var output = new FileStream(package, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    UpdateTransport.Fetch(source, release, output, progress, token);
            });
            token.ThrowIfCancellationRequested();
            received = release.Size;
            Status("verifying");
            await Task.Run(() => { using (var file = File.OpenRead(package)) release.VerifyPackage(file); });
            token.ThrowIfCancellationRequested();
            job = stage; stage = null;
            Status("ready");
        } catch (Exception error) {
            if (pending.IsCancellationRequested && download && manualCancel) {
                received = 0; Status("available", "下载已取消。");
            } else {
                string text = pending.IsCancellationRequested ? "连接超时，请稍后重试。" :
                    error is InvalidDataException ? error.Message :
                    download && (error is IOException || error is UnauthorizedAccessException) ? "下载未完成，请检查网络和磁盘空间。" :
                    "无法连接更新来源，请检查网络和更新地址。";
                Status("error", text, download ? "download" : "check");
            }
        } finally {
            if (stage != null) CleanJob(stage);
            transfer = null; manualCancel = false; pending.Dispose();
        }
    }
    async void Install()
    {
        installing = true;
        Status("installing", "正在准备更新，完成后将自动重启。请保持悦投开启。");
        try {
            bool receive = receiving();
            string error = await Task.Run(() => Prepare(receive));
            if (disposed) return;
            if (error == null) { restart(); return; }
            Status("error", error, "install");
        } catch { Status("error", "未能启动安装程序，请检查目录权限，或重新下载免安装包。", "install"); }
        installing = false;
    }

    string Prepare(bool receive)
    {
        string root = AppDomain.CurrentDomain.BaseDirectory;
        string helper = Path.Combine(job, "AirView.Update.exe"), log = Path.Combine(job, "error.txt");
        File.Delete(log);
        File.Copy(Path.Combine(root, "AirView.Update.exe"), helper, true);
        var start = new ProcessStartInfo(helper, Process.GetCurrentProcess().Id + (receive ? " --receive" : "")) {
            WorkingDirectory = job, UseShellExecute = false
        };
        start.EnvironmentVariables["AIRVIEW_UPDATE_ROOT"] = root;
        using (var prepared = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\AirViewPrepared_" + Path.GetFileName(job)))
        using (var child = Process.Start(start)) {
            for (int i = 0; i < 180; ++i) {
                if (prepared.WaitOne(250)) return null;
                if (child.HasExited) return File.Exists(log) ? File.ReadAllText(log) : "安装准备失败，请重新下载完整安装包。";
            }
            return "准备更新超时，请检查磁盘状态后重试。";
        }
    }

    void DiscardJob()
    {
        if (job != null) CleanJob(job);
        job = null;
    }

    void CleanOldJobs()
    {
        try {
            foreach (var dir in Directory.GetDirectories(storage))
                if (Directory.GetLastWriteTimeUtc(dir) < DateTime.UtcNow.AddDays(-2)) CleanJob(dir);
        } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    void CleanJob(string dir)
    {
        try {
            if (!Regex.IsMatch(Path.GetFileName(dir), "^[0-9a-f]{32}$") || Path.GetDirectoryName(dir) != storage ||
                (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return;
            foreach (var name in new[] { "package.zip", "manifest.json", "error.txt", "AirView.Update.exe" }) File.Delete(Path.Combine(dir, name));
            Directory.Delete(dir, false);
        } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        disposed = true;
        if (transfer != null) transfer.Cancel();
        if (!installing) DiscardJob();
    }
}
