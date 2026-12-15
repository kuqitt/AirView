using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// Receive protocol events only from the child process owned by this window.
// UI state, timeouts, stop/restart and process exit are serialized on the UI thread.
internal sealed class AirPlayReceiver : IDisposable
{
    internal sealed class Request
    {
        public string action { get; set; }
        public string id { get; set; }
        public string name { get; set; }
        public string policy { get; set; }
        public bool software { get; set; }
        public bool preventSleep { get; set; }
        public string viewPolicy { get; set; }
        public string mirrorRatio { get; set; }
        public bool? mirrorMinimize { get; set; }
        public bool? holdEpisodes { get; set; }
        public int? opacity { get; set; }
        public string display { get; set; }
    }

    const int ControlPort = 7101;
    readonly string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "receiver");
    readonly string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AirView", "Receiver");
    readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 4096, RecursionLimit = 5 };
    readonly Form owner;
    readonly Action<string> publish;
    Process process;
    Request restart;
    bool disposed, video, audio, preventSleep, sleepInhibited, firstPairing;
    string pairingError = "";
    PairingPrompt prompt;
    readonly Timer pinTimer = new Timer { Interval = 120000 };
    int firewallCheck;
    string state = "idle", name = "", message = "", address = "", pin = "", device = "";
    string firewall = "unknown", firewallMessage = "", failure = "";
    int width, height;
    Request current = new Request();
    MirrorFrames frames;
    MirrorWindow mirror;

    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);

    public AirPlayReceiver(Form owner, Action<string> publish)
    {
        this.owner = owner;
        this.publish = publish;
        pinTimer.Tick += (s,e) => SetState("ready", "验证码已超时，请在手机上重新选择本机。");
    }

    internal bool Starting { get { return state == "starting" || firewall == "checking"; } }
    internal bool Stopped { get { return process == null && restart == null; } }
    internal bool Connected { get { return state == "connecting" || state == "streaming"; } }

    static bool PrivateIPv4(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
    }

    internal static string HomeAddress()
    {
        // Tunnels often own the default route, even when the phone is on Ethernet/Wi-Fi.
        try {
            var candidates = from nic in NetworkInterface.GetAllNetworkInterfaces()
                where nic.OperationalStatus == OperationalStatus.Up && nic.SupportsMulticast &&
                    (nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet || nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                let config = nic.GetIPProperties()
                where config.GatewayAddresses.Any(g => PrivateIPv4(g.Address))
                from ip in config.UnicastAddresses where PrivateIPv4(ip.Address)
                orderby Regex.IsMatch(nic.Description, "virtual|vpn|tunnel|tap-windows", RegexOptions.IgnoreCase),
                    nic.NetworkInterfaceType != NetworkInterfaceType.Ethernet, nic.Speed descending
                select ip.Address.ToString();
            return candidates.FirstOrDefault() ?? "";
        } catch (NetworkInformationException) { return ""; }
    }

    public void Handle(string payload)
    {
        if (disposed) return;
        if (payload == "sync") { Publish(); return; }
        Request request;
        try { request = json.Deserialize<Request>(payload); }
        catch (ArgumentException) { return; }
        catch (InvalidOperationException) { return; }
        if (request == null) return;
        switch (request.action) {
            case "stop": Stop(null, ""); break;
            case "restart": Stop(request, ""); break;
            case "start": Start(request); break;
            case "code":
                if (process == null) break;
                if (pin.Length != 0) ShowPin();
                else if (firstPairing && state == "ready" && !WriteCommand(process, "pin"))
                    SetState("ready", "无法获取验证码，请重新开启接收。");
                break;
            case "show": if (mirror != null) mirror.RevealVideo(); break;
            case "hide": if (mirror != null) mirror.Conceal(); break;
            case "layout":
                current.display = request.display; current.viewPolicy = request.viewPolicy;
                current.mirrorRatio = request.mirrorRatio; current.mirrorMinimize = request.mirrorMinimize;
                current.holdEpisodes = request.holdEpisodes; current.opacity = request.opacity;
                preventSleep = current.preventSleep = request.preventSleep;
                if (mirror != null) mirror.Configure(current);
                UpdateSleep();
                break;
            case "firewall": if (address.Length > 0 && firewall != "checking") CheckFirewall(true); break;
        }
    }

    bool desktopPlaying, androidPlaying;
    internal void DesktopPlaying(bool value) { desktopPlaying=value; UpdateSleep(); }
    internal void AndroidPlaying(bool value) { androidPlaying=value; UpdateSleep(); }

    void UpdateSleep()
    {
        bool inhibit = desktopPlaying || androidPlaying || (preventSleep && state == "streaming");
        if (inhibit != sleepInhibited) {
            SetThreadExecutionState(inhibit ? 0x80000003u : 0x80000000u);
            sleepInhibited = inhibit;
        }
    }

    void Publish()
    {
        if (disposed) return;
        UpdateSleep();
        publish(json.Serialize(new { type = "airplay", value = new {
            state, name, message, address, pin, device, video, audio, firewall, firewallMessage, width, height,
            privacy = mirror != null && mirror.Private, fullscreen = mirror != null && mirror.Fullscreen,
            mini = mirror != null && mirror.Mini, mirrorMode = mirror == null ? "" : mirror.Mode,
            viewWidth = mirror == null ? 0 : mirror.ViewSize.Width, viewHeight = mirror == null ? 0 : mirror.ViewSize.Height
        } }));
    }

    void ShowPin()
    {
        try {
            if (prompt == null || prompt.IsDisposed)
                prompt = new PairingPrompt(owner, name, DesktopOptions.Monitor(owner, current.display));
            prompt.Display(pin);
        } catch (System.ComponentModel.Win32Exception) {
            // Keep the inline code available if Windows cannot create a popup.
            message = "请在无线投屏页面查看验证码。";
            Publish();
        }
    }

    void ClearPin()
    {
        pinTimer.Stop();
        pin = "";
        if (prompt != null && !prompt.IsDisposed) prompt.Dispose();
        prompt = null;
    }

    void SetState(string next, string text)
    {
        state = next;
        message = text;
        if (state != "connecting") ClearPin();
        if (state != "streaming" && state != "connecting") {
            device = ""; video = audio = false;
            width = height = 0;
            CloseMirror();
        }
        Publish();
    }

    string Identity()
    {
        string path = Path.Combine(profile, "device.id");
        string id = File.Exists(path) ? File.ReadAllText(path).Trim() : "";
        if (!Regex.IsMatch(id, "^02(:[0-9A-F]{2}){5}$")) {
            id = "02:" + BitConverter.ToString(Guid.NewGuid().ToByteArray(), 0, 5).Replace('-', ':');
            File.WriteAllText(path, id, Encoding.ASCII);
        }
        return id;
    }

    ProcessStartInfo LaunchInfo(Request request)
    {
        string pairing = request.policy == "always" ? "-pw" : "-pin -reg clients.txt";
        string args = pairing + " -key identity.pem -m " + Identity() +
            " -p 7100 -s 1920x1080 -fps 60 -nofreeze -vs d3d11videosink -as wasapisink" + (request.software ? " -avdec" : "");
        var start = new ProcessStartInfo(Path.Combine(root, AirView.ReceiverFile), args) {
            WorkingDirectory = profile, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        var env = start.EnvironmentVariables;
        env["AIRVIEW_IPV4"] = address;
        env["AIRVIEW_NAME"] = name;
        env["AIRVIEW_FRAMES"] = frames.Name;
        env["AIRVIEW_PAIRED_ONLY"] = request.policy == "paired" ? "1" : "0";
        env["PATH"] = root + ";" + Environment.SystemDirectory + ";" + Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        env["GST_PLUGIN_SYSTEM_PATH_1_0"] = Path.Combine(root, "plugins");
        env["GST_PLUGIN_PATH_1_0"] = Path.Combine(root, "plugins");
        env["GST_REGISTRY_1_0"] = Path.Combine(profile, "registry.bin");
        env["GST_REGISTRY_FORK"] = "no";
        env["GST_PLUGIN_SCANNER_1_0"] = Path.Combine(root, "gst-plugin-scanner.exe");
        return start;
    }

    async void Start(Request request)
    {
        if (process != null || disposed) return;
        name = (request.name ?? "").Trim();
        address = HomeAddress();
        ++firewallCheck;
        firewall = "unknown"; firewallMessage = "";
        failure = "";
        pairingError = "";
        firstPairing = request.policy != "paired" && request.policy != "always";
        preventSleep = request.preventSleep;
        current = request;
        if (address.Length == 0) { SetState("error", "未找到家庭网络，请检查网线或 Wi-Fi 后重试。"); return; }
        if (!Regex.IsMatch(name, @"^[\p{L}\p{N} _-]+$") || Encoding.UTF8.GetByteCount(name) > 50) {
            SetState("error", "请修改设备名称，建议使用简短的中文或英文名称。"); return;
        }
        try {
            Directory.CreateDirectory(profile);
            if (request.policy == "paired") {
                var clients = Path.Combine(profile,"clients.txt");
                if (!File.Exists(clients) || !File.ReadLines(clients).Any(line => Regex.IsMatch(line, @"^[A-Za-z0-9+/]{43}=,")) ||
                    !File.Exists(Path.Combine(profile,"identity.pem"))) {
                    SetState("error", "本机还没有已配对设备，请先在「设置 → 投屏与隐私」选择「首次连接时验证」。"); return;
                }
            }
            if (!File.Exists(Path.Combine(root, AirView.ReceiverFile))) {
                SetState("error", "缺少 AirPlay 组件，请完整解压应用后重试。"); return;
            }
            var net = IPGlobalProperties.GetIPGlobalProperties();
            if (net.GetActiveTcpListeners().Any(ep => ep.Port == ControlPort || ep.Port == 7100) ||
                net.GetActiveUdpListeners().Any(ep => ep.Port >= 7100 && ep.Port <= 7102)) {
                SetState("error", "接收端口已被占用，请先关闭其他 AirView 窗口或占用 7100–7102 的程序。"); return;
            }
            frames = new MirrorFrames();
            var child = new Process { StartInfo = LaunchInfo(request), EnableRaisingEvents = true };
            process = child;
            SetState("starting", "正在启动音视频接收与局域网发现…");
            child.OutputDataReceived += (s,e) => { if (e.Data != null) Dispatch(child, () => Event(e.Data)); };
            child.ErrorDataReceived += (s,e) => {
                // Discard third-party logs: only surface known categories, never client data.
                if (e.Data == null) return;
                if (e.Data.Contains("gst_parse_launch error") || e.Data.Contains("no element") || e.Data.Contains("plugin is missing"))
                    Dispatch(child, () => failure = "音视频组件加载失败，请完整解压应用，确认没有遗漏 DLL 或插件。");
                else if (e.Data.Contains("bind failed") || e.Data.Contains("could not bind"))
                    Dispatch(child, () => failure = "接收端口忙，请关闭其他投屏软件后重试。");
            };
            child.Exited += (s,e) => Dispatch(child, () => Exited(child));
            child.Start();
            child.BeginErrorReadLine(); child.BeginOutputReadLine();
            CheckFirewall(false);
            await Task.Delay(15000);
            if (process == child && state == "starting") Stop(null, "接收启动超时，请检查网络或重试。");
        } catch (Exception) {
            Release();
            SetState("error", "接收程序未能启动，请检查安装目录及本机数据目录的访问权限。");
        }
    }

    void Dispatch(Process child, Action callback)
    {
        if (disposed) return;
        try { owner.BeginInvoke((Action)(() => { if (!disposed && process == child) callback(); })); }
        catch (InvalidOperationException) { } // Window already closing.
    }

    void Event(string line)
    {
        if (state == "stopping" || !line.StartsWith("AIRVIEW ", StringComparison.Ordinal)) return;
        string[] fields = line.Split(new[]{' '}, 3);
        switch (fields[1]) {
            case "READY": if (state == "starting") SetState("ready", ""); break;
            case "PIN":
                if (fields.Length != 3 || !Regex.IsMatch(fields[2], "^[0-9]{4}$")) return;
                pairingError = "";
                pin = fields[2];
                pinTimer.Stop(); pinTimer.Start();
                SetState("connecting", "");
                ShowPin();
                break;
            case "AUTH":
                ClearPin(); pairingError = "";
                if (state != "streaming") SetState("connecting", "验证通过，正在等待媒体数据…");
                break;
            case "CLIENT":
                if (fields.Length != 3 || fields[2].Length > 350) return;
                try { device = Regex.Replace(Encoding.UTF8.GetString(Convert.FromBase64String(fields[2])), @"\p{C}", ""); }
                catch (FormatException) { return; }
                ClearPin(); pairingError = "";
                if (state != "streaming") SetState("connecting", "正在协商音视频格式…");
                else { if (mirror != null) mirror.SetDevice(device); Publish(); }
                break;
            case "AUDIO": case "VIDEO":
                if (fields[1] == "VIDEO") {
                    if (video) break;
                    video = true;
                    if (frames != null) OpenMirror();
                    SetState("streaming", "正在等待第一帧画面…");
                } else if (!audio) {
                    audio = true;
                    SetState("streaming", video ? message : "");
                }
                break;
            case "SIZE":
                if (fields.Length<3 || (mirror != null && !mirror.ViewSize.IsEmpty)) break;
                string[] size=fields[2].Split(' ');
                int w,h;
                if(size.Length!=2 || !Int32.TryParse(size[0],out w) || !Int32.TryParse(size[1],out h) || w<1 || h<1 || w>16384 || h>16384) break;
                if(width==w && height==h) break;
                width=w;height=h;
                if (video) Publish();
                break;
            case "FRAME_ERROR":
                Stop(null, "镜像画面初始化失败，请重新开启接收，或关闭 GPU 硬件解码后重试。"); break;
            case "DENIED":
                pairingError = "新设备未获允许。如需配对，请修改连接验证设置后重新开启。";
                SetState("ready", pairingError); break;
            case "PIN_FAILED":
                pairingError = "验证码无效或已过期，请在手机上重新选择本机。";
                SetState("ready", pairingError); break;
            case "IDLE":
                // iOS may open a fresh TCP connection to finish the same pairing.
                if (pin.Length == 0) SetState("ready", pairingError);
                break;
        }
    }

    void OpenMirror()
    {
        mirror = new MirrorWindow(owner, frames, device, current, () => {
            if (mirror == null || disposed) return;
            if (frames.Image != null) {
                width = frames.Image.Width; height = frames.Image.Height;
                message = "";
            } else if (mirror.Waiting) message = "尚未收到可显示的画面，请关闭 GPU 硬件解码后重新开启接收。";
            Publish();
        }, () => Stop(current, ""), value => process != null && WriteCommand(process, "volume " + value), label => {
            current.display = label;
            publish(json.Serialize(new {type = "mirrorDisplay", value = label}));
        });
    }

    void CloseMirror()
    {
        if (mirror == null) return;
        var window = mirror; mirror = null;
        window.Dispose();
        if (frames != null) frames.Reset();
        if (process != null && state == "ready") WriteCommand(process, "volume 100");
    }

    void ReleaseFrames()
    {
        CloseMirror();
        if (frames != null) { frames.Dispose(); frames = null; }
    }

    async void CheckFirewall(bool configure)
    {
        string lan = address;
        int check = ++firewallCheck;
        firewall = "checking"; firewallMessage = "";
        Publish();
        int result = await Task.Run(() => {
            try {
                if (!configure) return LanFirewall.Inspect(lan);
                var info = new ProcessStartInfo(Application.ExecutablePath, "--allow-lan " + lan) {
                    Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var helper = Process.Start(info)) { helper.WaitForExit(); return helper.ExitCode; }
            } catch (System.ComponentModel.Win32Exception e) { return e.NativeErrorCode == 1223 ? 3 : 1; }
            catch (Exception) { return 1; }
        });
        if (disposed || firewallCheck != check || address != lan) return;
        firewall = result == 0 ? "allowed" : "needed";
        switch (result) {
            case 0: firewallMessage = configure ? "已允许来自当前家庭网段的接收请求，请重新打开 iPhone 的屏幕镜像列表。" : ""; break;
            case 2: firewallMessage = "网络地址已变化，请重新开启接收。"; break;
            case 3: firewallMessage = "未获得管理员许可，网络权限未更改。"; break;
            case 4: firewallMessage = configure ? "存在其他阻止规则，请检查 Windows 防火墙中的「" + AirView.ProductTitle + "」入站规则。" : "Windows 防火墙正在阻止手机连接。"; break;
            default: firewallMessage = configure ? "未能配置接收权限，请检查 Windows 防火墙或系统管理策略。" : "尚未确认接收权限。若手机找不到电脑，可仅为当前家庭网段放行投屏端口。"; break;
        }
        Publish();
    }

    void Exited(Process child)
    {
        var next = restart;
        restart = null;
        bool expected = state == "stopping";
        if (!expected && failure == "") failure = child.ExitCode == unchecked((int)0xC0000135)
            ? "缺少必要的运行库。请将压缩包完整解压后再运行。"
            : "接收进程意外退出，请检查网络和音频输出后重试。";
        process = null; child.Dispose();
        ReleaseFrames();
        if (next != null) Start(next);
        else SetState(failure == "" ? "idle" : "error", failure);
    }

    static bool WriteCommand(Process child, string command)
    {
        try {
            byte[] bytes = Encoding.ASCII.GetBytes(command + "\n");
            child.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
            child.StandardInput.BaseStream.Flush();
            return true;
        }
        catch (IOException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    async void Stop(Request next, string error)
    {
        restart = next;
        failure = error;
        var child = process;
        if (child == null) {
            restart = null;
            if (next != null) Start(next); else SetState("idle", "");
            return;
        }
        if (state == "stopping") return;
        SetState("stopping", "");
        WriteCommand(child, "quit");
        await Task.Delay(2500);
        if (child == process && !child.HasExited) {
            try { child.Kill(); } catch (InvalidOperationException) { }
        }
    }

    void Release()
    {
        ReleaseFrames();
        var child = process;
        if (child == null) return;
        process = null;
        try {
            WriteCommand(child, "quit");
            if (!child.WaitForExit(1500)) child.Kill();
        } catch (InvalidOperationException) { }
        finally { child.Dispose(); }
    }

    public void Dispose()
    {
        disposed = true;
        ClearPin(); pinTimer.Dispose();
        if (sleepInhibited) SetThreadExecutionState(0x80000000u);
        Release();
    }
}
