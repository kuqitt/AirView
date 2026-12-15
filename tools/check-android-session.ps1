param([string]$Exe = (Join-Path $PSScriptRoot '..\dist\AirView.exe'))

# Use Windows PowerShell 5.1 -STA. Requires an active home adapter and free
# TCP/UDP 7106. Connect only to this machine. Never use the user's pairing data.
$ErrorActionPreference = 'Stop'
$path = (Resolve-Path -LiteralPath $Exe).Path
$checksDir = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot '..\.checks'))
if ($checksDir.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected test directory' }
$scratch = Join-Path $checksDir.FullName ('android-session-' + [Guid]::NewGuid().ToString('N'))
Add-Type -ReferencedAssemblies System.Windows.Forms,System.Drawing,System.Web.Extensions,System.Web -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Web.Script.Serialization;
using System.Windows.Forms;

public sealed class AndroidSessionCheck {
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
    [DllImport("user32.dll", SetLastError=true)] static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    const BindingFlags Fields = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
    const string Phone = "AirView Android Test";
    static volatile string stage = "desktop";
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    public sealed class State {
        public string state, id, uri, device;
        public int width, height;
        public bool paired, privacy, fullscreen, apk;
    }
    public sealed class Event { public string type; public State value; }
    State status;
    object receiver;
    bool busy, playing;
    int pending;
    sealed class TestFailure : Exception { internal TestFailure(string message) : base(message) {} }
    static void Check(bool ok, string message) { if (!ok) throw new TestFailure(message); }
    public static void Run(string exe, string profile) {
        IntPtr desktop = CreateDesktop("AirViewAndroidTest" + Guid.NewGuid().ToString("N"), IntPtr.Zero, IntPtr.Zero,
            0, 0x0001 | 0x0002 | 0x0040 | 0x0080, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try {
            var done = new TaskCompletionSource<string>();
            var thread = new Thread(() => {
                try {
                    Check(SetThreadDesktop(desktop), "desktop unavailable");
                    Check(SetThreadDpiAwarenessContext(new IntPtr(-4)) != IntPtr.Zero, "PerMonitorV2 unavailable");
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException, true);
                    try { new AndroidSessionCheck().Exercise(exe, profile); }
                    finally { Application.ExitThread(); }
                    done.SetResult(null);
                } catch (Exception e) {
                    // Never print a socket endpoint, QR payload, PIN, key, or device data.
                    Exception cause = e.GetBaseException();
                    done.SetResult(stage + ": " + (cause is TestFailure ? cause.Message : cause.GetType().Name));
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            if (!done.Task.Wait(55000)) throw new TimeoutException("Session timeout at " + stage);
            if (done.Task.Result != null) throw new InvalidOperationException(done.Task.Result);
        } finally { CloseDesktop(desktop); }
    }

    void Wait(Func<bool> complete) {
        var watch = Stopwatch.StartNew();
        while (!complete()) {
            Application.DoEvents();
            Check(status == null || status.state != "error", "receiver not available (check adapter and port)");
            Check(watch.ElapsedMilliseconds < 12000, "timed out, receiver state=" + (status == null ? "unset" : status.state));
            Thread.Sleep(8);
        }
    }
    object Field(string name) { return receiver.GetType().GetField(name, Fields).GetValue(receiver); }
    void Handle(object request) {
        receiver.GetType().GetMethod("Handle", Fields).Invoke(receiver, new object[] {json.Serialize(request)});
    }
    void Publish(string message) {
        var item = json.Deserialize<Event>(message);
        if (item.type != "android") return;
        if (item.value.state == "pending" && (status == null || item.value.id != status.id)) pending++;
        status = item.value;
    }

    static IPAddress Local(string address) {
        var ip = IPAddress.Parse(address);
        Check(ip.AddressFamily == AddressFamily.InterNetwork && NetworkInterface.GetAllNetworkInterfaces()
            .Any(n => n.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(ip))), "test endpoint is not local");
        return ip;
    }
    // A phone on a separate worker so server callbacks keep running on the STA.
    sealed class Peer : IDisposable {
        readonly TcpClient client = new TcpClient(AddressFamily.InterNetwork);
        SslStream tls;
        internal Task<string> answer;
        internal void Connect(Uri qr, string token, string next) {
            var fields = HttpUtility.ParseQueryString(qr.Query);
            var ip = Local(fields["host"]);
            Check(qr.Scheme == "airview" && qr.Host == "mirror" && fields["v"] == "1" && fields["port"] == "7106",
                "invalid pairing link");
            client.SendTimeout = client.ReceiveTimeout = 15000;
            client.NoDelay = true;
            client.Connect(ip, 7106);
            tls = new SslStream(client.GetStream(), false, (sender, cert, chain, errors) => {
                using (var sha = SHA256.Create()) return cert != null &&
                    BitConverter.ToString(sha.ComputeHash(cert.GetRawCertData())).Replace("-", "").ToLowerInvariant() == fields["pin"];
            });
            tls.AuthenticateAsClient("AirView", null, SslProtocols.Tls12, false);
            Check(tls.IsEncrypted && tls.SslProtocol == SslProtocols.Tls12, "TLS unavailable");
            byte[] hello = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(new {v=1, token, next, name=Phone}) + "\n");
            tls.Write(hello, 0, hello.Length);
            answer = Task.Run(() => {
                var response = new StringBuilder();
                for (int i=0; i<20; i++) {
                    int b = tls.ReadByte();
                    if (b == 10) return response.ToString();
                    if (b == -1) break;
                    response.Append((char)b);
                }
                return "";
            });
        }
        internal void Packet(byte type, string base64 = "") {
            byte[] bytes = Convert.FromBase64String(base64);
            int count = bytes.Length;
            tls.Write(new byte[] {type, (byte)(count >> 24), (byte)(count >> 16), (byte)(count >> 8), (byte)count}, 0, 5);
            if (count != 0) tls.Write(bytes, 0, bytes.Length);
        }
        internal void Frame(bool portrait) {
            // Same synthetic Annex B IDRs as check-android-decoder.ps1.
            Packet(1, portrait ? "AAAAAWdCwAvcYV5OEAAAAwAQAAADAyjxQrg=" : "AAAAAWdCwAvcKN+SEAAAAwAQAAADAyjxQrg=");
            Packet(1, "AAAAAWjOD8g=");
            Packet(1, portrait ? "AAABZYiEOhGKAAIY8cAAQPY4AAh5ScnJycnXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXg==" :
                "AAABZYiEOhGKAAIxccAAQ8o4AAgFycnJycnJycnJ111111111111111111111111111111111111111111111111114=");
        }
        public void Dispose() {
            client.Close();
            if (tls != null) tls.Dispose();
        }
    }
    Peer Connect(string token, string next) {
        var qr = new Uri(status.uri);
        var peer = new Peer();
        try {
            var task = Task.Run(() => peer.Connect(qr, token, next));
            Wait(() => task.IsCompleted);
            task.GetAwaiter().GetResult();
            return peer;
        } catch { peer.Dispose(); throw; }
    }
    void Answer(Peer peer, string expected) {
        Wait(() => peer.answer.IsCompleted);
        Check(peer.answer.GetAwaiter().GetResult() == expected, "unexpected handshake, expected " + expected);
    }
    static string NewToken() {
        byte[] bytes = new byte[32];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
        return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
    }
    string Invite() { return HttpUtility.ParseQueryString(new Uri(status.uri).Query)["token"]; }
    string Pin() { return HttpUtility.ParseQueryString(new Uri(status.uri).Query)["pin"]; }
    void Discovery() {
        var ip = Local(HttpUtility.ParseQueryString(new Uri(status.uri).Query)["host"]);
        using (var socket = new UdpClient(new IPEndPoint(ip, 0))) {
            var endpoint = new IPEndPoint(ip, 7106);
            var request = Encoding.ASCII.GetBytes("AIRVIEW_DISCOVER_V1");
            socket.EnableBroadcast = false;
            socket.Connect(endpoint);
            socket.Send(request, request.Length);
            var reply = socket.ReceiveAsync();
            Wait(() => reply.IsCompleted);
            var answer = reply.GetAwaiter().GetResult();
            Check(answer.RemoteEndPoint.Equals(endpoint) &&
                Encoding.ASCII.GetString(answer.Buffer) == "AIRVIEW_MIRROR_V1 " + Pin() + " 7106", "discovery identity mismatch");
        }
    }
    void Download(Uri uri, string path, byte[] expected) {
        Check(uri.Scheme == "http" && uri.Port == 7106, "invalid installer address");
        var ip = Local(uri.Host);
        var task = Task.Run(() => {
            using (var client = new TcpClient(AddressFamily.InterNetwork)) {
                client.SendTimeout = client.ReceiveTimeout = 5000;
                client.Connect(ip, 7106);
                var request = Encoding.ASCII.GetBytes("GET " + path + " HTTP/1.1\r\nHost: " + uri.Authority + "\r\nConnection: close\r\n\r\n");
                var stream = client.GetStream();
                stream.Write(request, 0, request.Length);
                using (var reply = new MemoryStream()) { stream.CopyTo(reply); return reply.ToArray(); }
            }
        });
        Wait(() => task.IsCompleted);
        var data = task.GetAwaiter().GetResult();
        var ascii = Encoding.ASCII.GetString(data);
        if (expected == null) {
            Check(data.Length == 0 || ascii.StartsWith("HTTP/1.1 4"), "invalid installer link was accepted");
            return;
        }
        int end = ascii.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        Check(end > 0 && ascii.StartsWith("HTTP/1.1 200 OK\r\n") &&
            ascii.Substring(0, end).Contains("Content-Type: application/vnd.android.package-archive") &&
            ascii.Substring(0, end).Contains("Content-Length: " + expected.Length) &&
            data.Skip(end + 4).SequenceEqual(expected), "wrong installer response");
    }
    void Denied(string token, string expected) {
        int before = pending;
        using (var peer = Connect(token, NewToken())) Answer(peer, expected);
        Check(status.state == "ready" && pending == before && Field("phone") == null, "invalid request triggered approval");
    }
    void AwaitPrompt(Peer peer) {
        Wait(() => status.state == "pending" || peer.answer.IsCompleted);
        Check(status.state == "pending" && status.device == Phone && !String.IsNullOrEmpty(status.id) &&
            status.uri == "" && Field("mirror") == null && Field("decoder") == null, "incorrect approval prompt");
        Handle(new {action="approve", id="outdated-request"});
        Application.DoEvents();
        Check(status.state == "pending" && !peer.answer.IsCompleted, "stale approval accepted");
    }
    void Allow(Peer peer) {
        AwaitPrompt(peer);
        Handle(new {action="approve", id=status.id});
        Answer(peer, "OK");
        Wait(() => status.state == "starting" && status.paired);
        Check(Field("mirror") == null && !playing, "a stale frame was shown on connect");
        peer.Packet(3);
    }
    Form Picture(Peer peer, bool portrait) {
        peer.Frame(portrait);
        Wait(() => status.state == "streaming" && status.width == (portrait ? 90 : 160) &&
            status.height == (portrait ? 160 : 90) && status.fullscreen != portrait);
        var window = (Form)Field("mirror");
        Check(playing && window != null && window.Visible, "no mirror window or sleep prevention");
        using (var image = (Bitmap)window.GetType().GetMethod("Snapshot", Fields).Invoke(window, null)) {
            Check(image != null, "snapshot unavailable");
            var pixel = image.GetPixel(image.Width / 2, image.Height / 2);
            Check((portrait ? pixel.R - pixel.B : pixel.B - pixel.R) > 180, "incorrect mirror pixels");
        }
        return window;
    }
    void Released(Form window) {
        Wait(() => status.state == "ready");
        Check(!playing && window.IsDisposed && status.paired && status.id == "" && status.device == "" &&
            Field("phone") == null && Field("mirror") == null && Field("decoder") == null && Field("frames") == null,
            "mirror resources not released");
    }
    void Listen(string profile) {
        receiver.GetType().GetField("profile", Fields).SetValue(receiver, profile);
        Check((string)Field("profile") == profile, "profile must be isolated");
        Handle(new {action="layout", viewPolicy="landscape", mirrorRatio="smart", preventSleep=true});
        Handle(new {action="start"});
        Wait(() => status != null && status.state == "ready");
    }
    void Exercise(string exe, string profile) {
        stage = "setup";
        var app = Assembly.LoadFrom(exe);
        // Windows PowerShell hosts this assembly, so its AppDomain.BaseDirectory
        // is not the application's folder. Point only at the tested decoder.
        var decoder = app.GetType("AndroidDecoder", true);
        var root = Path.Combine(Path.GetDirectoryName(exe), "receiver");
        const BindingFlags statics = BindingFlags.NonPublic | BindingFlags.Static;
        decoder.GetField("Root", statics).SetValue(null, root);
        decoder.GetField("FileName", statics).SetValue(null, Path.Combine(root, "AndroidPlayer.exe"));
        var type = app.GetType("AndroidReceiver", true);
        var fixture = Path.Combine(profile, "fixture.bin");
        var apkField = type.GetField("Apk", statics);
        apkField.SetValue(null, fixture);
        Check(!Directory.Exists(profile) && (string)apkField.GetValue(null) == fixture, "installer fixture must be isolated");
        using (var owner = new Form()) {
            owner.ShowInTaskbar = false;
            owner.Show();
            var args = new object[] {owner, (Action<string>)Publish, (Action<bool>)(value => playing = value), (Func<bool>)(() => busy)};
            receiver = Activator.CreateInstance(type, Fields, null, args, null);
            try {
                stage = "listen";
                Listen(profile);
                Check(!status.paired && File.Exists(Path.Combine(profile, "identity.dat")), "unexpected pairing state");
                stage = "invalid token";
                Denied(NewToken(), "EXPIRED");
                string old = Invite();
                Handle(new {action="refresh"});
                Denied(old, "EXPIRED");
                stage = "already playing";
                busy = true;
                Denied(Invite(), "BUSY");
                busy = false;
                stage = "cancel before approval";
                string cancelled = Invite();
                using (var peer = Connect(cancelled, NewToken())) AwaitPrompt(peer);
                Wait(() => status.state == "ready");
                Check(!status.paired && status.id == "" && Field("phone") == null && Invite() != cancelled,
                    "cancelled request is still active");
                stage = "reject";
                string secret = NewToken();
                using (var peer = Connect(Invite(), secret)) {
                    AwaitPrompt(peer);
                    Handle(new {action="reject", id=status.id});
                    Answer(peer, "DENIED");
                    Wait(() => status.state == "ready");
                    Check(!status.paired, "denied client was remembered");
                }
                Denied(secret, "EXPIRED");
                stage = "approve";
                using (var peer = Connect(Invite(), secret)) {
                    Allow(peer);
                    stage = "portrait";
                    var window = Picture(peer, true);
                    stage = "rotate";
                    Check(window == Picture(peer, false), "rotation replaced the player");
                    Handle(new {action="hide"});
                    Check(!window.Visible && status.privacy, "privacy did not hide mirror");
                    Handle(new {action="show"});
                    Check(window.Visible && !status.privacy, "privacy restore failed");
                    stage = "phone disconnect";
                    peer.Packet(4);
                    Released(window);
                }
                stage = "restart receiver";
                string pin = Pin(), prior = Invite();
                ((IDisposable)receiver).Dispose();
                status = null;
                receiver = Activator.CreateInstance(type, Fields, null, args, null);
                Listen(profile);
                Check(status.paired && pin == Pin() && prior != Invite(), "certificate or pairing did not survive restart");
                stage = "local discovery";
                Discovery();
                stage = "known phone";
                using (var peer = Connect(secret, secret)) {
                    Allow(peer);
                    var window = Picture(peer, false);
                    stage = "desktop disconnect";
                    Handle(new {action="disconnect"});
                    Released(window);
                }
                stage = "forget";
                Handle(new {action="forget"});
                Check(!status.paired && !File.Exists(Path.Combine(profile, "recent.dat")), "forget did not clear pairing");
                Denied(secret, "EXPIRED");
                stage = "installer mode";
                var bytes = new byte[65539];
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
                File.WriteAllBytes(fixture, bytes);
                prior = Invite();
                Handle(new {action="download"});
                Wait(() => status.state == "download");
                Check(status.apk && Field("discovery") == null, "unexpected installer mode");
                var uri = new Uri(status.uri);
                Check(uri.AbsolutePath.EndsWith("/AirView-Android.apk"), "incorrect installer filename");
                stage = "invalid installer link";
                Download(uri, "/" + NewToken() + "/AirView-Android.apk", null);
                stage = "installer bytes";
                Download(uri, uri.AbsolutePath, bytes);
                stage = "resume pairing";
                Handle(new {action="start"});
                Wait(() => status.state == "ready");
                Check(!status.paired && Pin() == pin && Field("discovery") != null, "receiver did not restore pairing mode");
                Denied(prior, "EXPIRED");
                using (var peer = Connect(Invite(), NewToken())) {
                    AwaitPrompt(peer);
                    Handle(new {action="reject", id=status.id});
                    Answer(peer, "DENIED");
                    Wait(() => status.state == "ready");
                }
                stage = "stop";
                Handle(new {action="stop"});
                Check(status.state == "idle" && status.uri == "" && Field("server") == null && Field("discovery") == null,
                    "listener was not released");
            } finally { ((IDisposable)receiver).Dispose(); }
        }
    }
}
'@
try { [AndroidSessionCheck]::Run($path, $scratch) }
finally {
    if (Test-Path -LiteralPath $scratch) {
        foreach ($name in 'identity.dat', 'recent.dat', 'android-registry.bin', 'fixture.bin') { [IO.File]::Delete((Join-Path $scratch $name)) }
        [IO.Directory]::Delete($scratch)
    }
}
Write-Output 'Android session OK: TLS pin, expired invitation, busy, cancellation, reject, approval, H.264, rotation, privacy, both disconnects, restart, local UDP, reconnect, forget, temporary HTTP download and return to pairing.'
