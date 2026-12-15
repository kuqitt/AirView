using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// USB is opt-in. Syncing the page never downloads tools, starts adb or
// probes a phone. Serial numbers stay inside the local native processes.
internal sealed class UsbMirror : IDisposable
{
    const string Distribution = "scrcpy-win64-v5.1";
    const string Download = "https://github.com/Genymobile/scrcpy/releases/download/v5.1/" + Distribution + ".zip";
    const int PackageSize = 11573911;
    const string PackageHash = "C605B06A5875F54DCCEECC499DCEE0ECA0E3102ECFACF738660C12DBCBDC78D4";
    // SHA256 of the concatenated 32-byte file digests in this order. Exclude
    // the upstream shell shortcuts; no script is needed to launch the player.
    const string FilesHash = "D45049A73A06B634A58BD3A7AAF1D0BBDCBF79150C7E634AD41D0ED09A62CBE6";
    static readonly string[] Files = {
        "adb.exe", "AdbWinApi.dll", "AdbWinUsbApi.dll", "avcodec-63.dll", "avformat-63.dll",
        "avutil-61.dll", "disconnected.png", "libusb-1.0.dll", "LICENSE.txt", "scrcpy.exe",
        "scrcpy.png", "scrcpy-server", "SDL3.dll", "swresample-7.dll"
    };

    sealed class Device {
        internal string serial, transport, status, name;
    }

    readonly string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AirView", "USB", Distribution);
    readonly int adbPort = 5037;
    readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 8192, RecursionLimit = 8 };
    readonly Action<string> publish;
    readonly Form owner;
    readonly System.Windows.Forms.Timer monitor = new System.Windows.Forms.Timer { Interval = 250 };
    readonly Stopwatch startup = new Stopwatch();
    string state, message;
    bool installed, disposed, cancelled;
    List<Device> devices = new List<Device>();
    CancellationTokenSource work;
    Process player;
    internal bool Active { get { return work != null || player != null; } }

    internal UsbMirror(Form owner, Action<string> publish)
    {
        this.publish = publish;
        this.owner = owner;
        installed = Files.All(name => File.Exists(Path.Combine(directory, name)));
        state = installed ? "idle" : "missing";
        message = installed ? "连接手机后刷新设备。" : "首次使用需从 GitHub 下载 USB 组件，约 11 MB。";
        monitor.Tick += MonitorPlayer;
    }

    void Status(string next, string text)
    {
        if (disposed || owner.IsDisposed) return;
        state = next;
        message = text;
        var list = devices.Select(d => new { d.name, d.status }).ToArray();
        publish(json.Serialize(new { type = "usb", value = new { state, installed, devices = list, message } }));
    }

    internal void Handle(string payload)
    {
        if (disposed || String.IsNullOrEmpty(payload) || payload.Length > 512) return;
        Dictionary<string, object> request;
        try { request = json.DeserializeObject(payload) as Dictionary<string, object>; }
        catch (ArgumentException) { return; }
        catch (InvalidOperationException) { return; }
        object action, number;
        if (request == null || !request.TryGetValue("action", out action) || !(action is string)) return;
        var command = (string)action;
        if (command == "sync") { Status(state, message); return; }
        if (command == "stop") {
            if (work != null) { cancelled = true; work.Cancel(); }
            if (player != null) {
                ClosePlayer();
                Status("idle", "USB 镜像已停止。");
            }
            return;
        }
        if (Active) return;
        if (command == "install" && !installed) Begin(true, null);
        if (command == "refresh" && installed) Begin(false, null);
        if (command != "start" || !installed) return;
        if (!request.TryGetValue("index", out number) || !(number is int) || (int)number < 0 ||
            (int)number >= devices.Count || devices[(int)number].status != "device") {
            Status("error", "请刷新设备，选择已允许 USB 调试的手机。");
            return;
        }
        Begin(false, devices[(int)number]);
    }

    async void Begin(bool install, Device selected)
    {
        cancelled = false;
        var task = work = new CancellationTokenSource();
        var token = task.Token;
        task.CancelAfter(TimeSpan.FromSeconds(install ? 180 : 15));
        try {
            if (install) {
                Status("installing", "正在下载并校验 USB 组件…");
                await Task.Run(() => Install(token));
                installed = true;
                Status("idle", "USB 组件已安装。连接手机后刷新设备。");
                return;
            }
            if (selected == null) Status("scanning", "正在查找 USB 设备…");
            else Status("starting", "正在连接手机…");
            if (!await Task.Run(() => ValidFiles(directory))) {
                installed = false;
                devices.Clear();
                Status("error", "USB 组件不完整，请重新下载。");
                return;
            }
            token.ThrowIfCancellationRequested();
            devices = await Task.Run(() => Scan(token));
            token.ThrowIfCancellationRequested();
            if (selected == null) {
                Status("idle", devices.Count == 0 ? "未找到手机。请检查数据线和 USB 调试，再刷新设备。" :
                    devices.Any(d => d.status == "device") ? "请选择要镜像的手机。" : "请解锁手机，允许 USB 调试后刷新设备。");
            } else if (devices.Count(d => d.serial == selected.serial) != 1 || !devices.Any(d =>
                d.serial == selected.serial && d.transport == selected.transport && d.status == "device")) {
                Status("error", "手机已断开或授权已变化，请重新选择设备。");
            } else if (!disposed) OpenPlayer(selected);
        } catch (Exception e) {
            if (player != null) ClosePlayer();
            if (cancelled) {
                Status(installed ? "idle" : "missing", install ? "已取消下载，可重新下载 USB 组件。" : "已取消连接，可刷新设备后重试。");
                return;
            }
            devices.Clear();
            Status("error", token.IsCancellationRequested ? "操作超时，请重试。" :
                install && e is InvalidDataException ? "USB 组件校验失败，请重新下载。" :
                install && e is WebException ? "无法从 GitHub 下载 USB 组件，请检查网络后重试。" :
                install ? "安装失败，请检查磁盘空间、目录权限或组件是否正在使用。" :
                e is InvalidDataException ? "本机 ADB 服务版本不兼容，请先更新安卓开发工具再刷新。" :
                "连接失败，请检查 USB 调试授权、数据线和手机驱动后刷新设备。");
        } finally {
            work = null;
            task.Dispose();
        }
    }

    // Windows adb often omits the "usb:" descriptor. Exclude emulator,
    // host:port/IPv6 and wireless mDNS transports as upstream scrcpy does.
    static List<Device> Parse(string output)
    {
        var devices = new List<Device>();
        bool header = false;
        foreach (string raw in output.Split('\n')) {
            string line = raw.Trim();
            if (line == "List of devices attached") { header = true; continue; }
            if (!header || line.Length == 0 || line.Length > 1024) continue;
            var fields = Regex.Split(line, @"\s+");
            if (fields.Length < 2 || !Regex.IsMatch(fields[0], @"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,127}\z") ||
                fields[0].StartsWith("emulator-", StringComparison.OrdinalIgnoreCase) ||
                fields[0].IndexOf("adb-tls-", StringComparison.OrdinalIgnoreCase) >= 0) continue;
            var device = new Device { serial = fields[0], name = "Android 手机", status = fields[1] };
            switch (device.status) {
                case "device": case "unauthorized": case "offline": break;
                case "authorizing": device.status = "unauthorized"; break;
                case "bootloader": case "recovery": case "rescue": case "sideload":
                case "detached": case "connecting": device.status = "other"; break;
                default: continue;
            }
            foreach (var value in fields.Skip(2)) {
                if (Regex.IsMatch(value, @"^model:[\p{L}\p{N}._-]{1,60}$") &&
                    value.IndexOf(device.serial, StringComparison.OrdinalIgnoreCase) < 0)
                    device.name = value.Substring(6).Replace('_', ' ');
                if (Regex.IsMatch(value, @"^transport_id:[0-9]{1,20}$")) device.transport = value;
            }
            devices.Add(device);
            if (devices.Count > 32) throw new IOException();
        }
        if (!header) throw new IOException();
        foreach (var group in devices.GroupBy(d => d.serial).Where(g => g.Count() > 1))
            foreach (var duplicate in group) duplicate.status = "other";
        return devices;
    }

    ProcessStartInfo Tool(string name, string args)
    {
        var start = new ProcessStartInfo(Path.Combine(directory, name), args) {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true
        };
        start.EnvironmentVariables["ADB"] = Path.Combine(directory, "adb.exe");
        start.EnvironmentVariables["SCRCPY_SERVER_PATH"] = Path.Combine(directory, "scrcpy-server");
        start.EnvironmentVariables["ADB_SERVER_SOCKET"] = "tcp:" + adbPort;
        start.EnvironmentVariables["ADB_MDNS_AUTO_CONNECT"] = "0";
        start.EnvironmentVariables.Remove("ANDROID_SERIAL");
        return start;
    }

    // An adb client can terminate an older server during version negotiation.
    // Check the local server first and leave unrelated developer sessions alone.
    void CheckAdb()
    {
        using (var client = new TcpClient()) {
            try { client.Connect(IPAddress.Loopback, adbPort); }
            catch (SocketException e) {
                if (e.SocketErrorCode == SocketError.ConnectionRefused) return;
                throw;
            }
            client.ReceiveTimeout = client.SendTimeout = 2000;
            using (var stream = client.GetStream()) {
                var query = Encoding.ASCII.GetBytes("000chost:version");
                stream.Write(query, 0, query.Length);
                // The bundled adb speaks server protocol 41 (0x29).
                foreach (char value in "OKAY00040029") if (stream.ReadByte() != value) throw new InvalidDataException();
            }
        }
    }

    List<Device> Scan(CancellationToken token)
    {
        CheckAdb();
        token.ThrowIfCancellationRequested();
        var start = Tool("adb.exe", "devices -l");
        start.RedirectStandardOutput = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        using (var command = Process.Start(start)) {
            var output = command.StandardOutput.ReadToEndAsync();
            try {
                while (!command.WaitForExit(100)) token.ThrowIfCancellationRequested();
                if (command.ExitCode != 0 || !output.Wait(2000, token) || output.Result.Length > 65536) throw new IOException();
                return Parse(output.Result);
            } finally {
                if (!command.HasExited) try { command.Kill(); } catch (InvalidOperationException) { }
            }
        }
    }

    void OpenPlayer(Device device)
    {
        // Pass the selected serial in scrcpy's private environment, not in a
        // command line, window title, log file or WebView payload.
        var start = Tool("scrcpy.exe", "--no-control --no-power-on --no-clipboard-autosync --verbosity=error " +
            "--window-title=\"AirView 悦投 · USB 镜像\"");
        start.EnvironmentVariables["ANDROID_SERIAL"] = device.serial;
        player = Process.Start(start);
        startup.Restart();
        monitor.Start();
    }

    void MonitorPlayer(object sender, EventArgs args)
    {
        if (player == null) return;
        player.Refresh();
        if (player.HasExited) {
            int code = player.ExitCode;
            ClosePlayer();
            if (code != 0) devices.Clear();
            if (code == 0) Status("idle", "USB 镜像窗口已关闭。");
            else if (code == 2) Status("idle", "手机已断开，请重新连接后刷新设备。");
            else Status("error", "无法启动 USB 镜像，请解锁手机，检查 USB 调试授权后重试。");
        } else if (state == "starting") {
            if (player.MainWindowHandle != IntPtr.Zero) Status("running", "镜像窗口已打开。");
            else if (startup.ElapsedMilliseconds > 25000) {
                ClosePlayer();
                Status("error", "等待手机画面超时，请解锁手机并重新连接。");
            }
        }
    }

    void ClosePlayer()
    {
        monitor.Stop();
        using (var child = player) {
            player = null;
            if (child == null || child.HasExited) return;
            try {
                if (!child.CloseMainWindow() || !child.WaitForExit(1500)) child.Kill();
            } catch (InvalidOperationException) { }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (work != null) work.Cancel();
        ClosePlayer();
        monitor.Dispose();
    }

    static string Digest(Stream stream)
    {
        stream.Position = 0;
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    static void CheckFolder(string directory)
    {
        for (var path = directory; path != null; path = Path.GetDirectoryName(path))
            if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException();
    }

    static bool ValidFiles(string directory)
    {
        CheckFolder(directory);
        if (!Directory.Exists(directory) || Directory.EnumerateFileSystemEntries(directory).Take(Files.Length + 1).Count() != Files.Length)
            return false;
        using (var sha = SHA256.Create())
        using (var hashes = new MemoryStream()) {
            foreach (string name in Files) {
                var file = new FileInfo(Path.Combine(directory, name));
                if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > 16000000) return false;
                using (var input = file.OpenRead()) {
                    var hash = sha.ComputeHash(input);
                    hashes.Write(hash, 0, hash.Length);
                }
            }
            return Digest(hashes) == FilesHash;
        }
    }

    static void Fetch(Stream output, CancellationToken token)
    {
        var uri = new Uri(Download);
        for (int i = 0; i < 6; ++i) {
            token.ThrowIfCancellationRequested();
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.AllowAutoRedirect = false;
            request.Timeout = request.ReadWriteTimeout = 20000;
            request.UserAgent = "AirView-USB";
            using (token.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse()) {
                if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400) {
                    uri = UpdateTransport.Redirect(uri, response.Headers["Location"], true);
                    continue;
                }
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > PackageSize) throw new InvalidDataException();
                using (var input = response.GetResponseStream()) {
                    byte[] bytes = new byte[81920];
                    int n;
                    while ((n = input.Read(bytes, 0, bytes.Length)) > 0) {
                        token.ThrowIfCancellationRequested();
                        if (output.Length + n > PackageSize) throw new InvalidDataException();
                        output.Write(bytes, 0, n);
                    }
                }
                return;
            }
        }
        throw new InvalidDataException();
    }

    static void Extract(Stream archive, string stage)
    {
        if (archive.Length != PackageSize || Digest(archive) != PackageHash) throw new InvalidDataException();
        archive.Position = 0;
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Read, true)) {
            foreach (var name in Files) {
                var entry = zip.GetEntry(Distribution + "/" + name);
                if (entry == null || entry.Length > 16000000) throw new InvalidDataException();
                using (var input = entry.Open())
                using (var output = new FileStream(Path.Combine(stage, name), FileMode.CreateNew, FileAccess.Write))
                    input.CopyTo(output);
            }
        }
        if (!ValidFiles(stage)) throw new InvalidDataException();
    }

    void Install(CancellationToken token)
    {
        using (var archive = new MemoryStream(PackageSize)) {
            Fetch(archive, token);
            token.ThrowIfCancellationRequested();
            CheckFolder(directory);
            var stage = directory + "." + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(stage);
            try {
                Extract(archive, stage);
                token.ThrowIfCancellationRequested();
                if (!Directory.Exists(directory)) Directory.Move(stage, directory);
                else {
                    // Repair only known files. Never recursively delete user data.
                    if (Directory.EnumerateFileSystemEntries(directory).Any(p => !Files.Contains(Path.GetFileName(p))))
                        throw new IOException();
                    foreach (string name in Files) {
                        var source = Path.Combine(stage, name);
                        var target = Path.Combine(directory, name);
                        if (!File.Exists(target)) File.Move(source, target);
                        else {
                            if ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0) throw new IOException();
                            using (var previous = File.OpenRead(target))
                            using (var next = File.OpenRead(source))
                                if (previous.Length == next.Length && Digest(previous) == Digest(next)) continue;
                            File.Replace(source, target, null);
                        }
                    }
                    if (!ValidFiles(directory)) throw new InvalidDataException();
                }
            } finally {
                if (Directory.Exists(stage)) {
                    CheckFolder(stage);
                    foreach (var name in Files) File.Delete(Path.Combine(stage, name));
                    Directory.Delete(stage, false);
                }
            }
        }
    }
}
