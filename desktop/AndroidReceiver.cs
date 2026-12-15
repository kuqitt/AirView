using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// All session transitions run on the owner UI thread. Blocking TLS, file and
// decoder operations run on workers; a closed socket cannot resume a later session.
internal sealed class AndroidReceiver : IDisposable
{
    const int Port = 7106;
    static readonly string Apk = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "phone", "AirView-Android.apk");
    readonly string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AirView", "Android");
    readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 4096, RecursionLimit = 4 };
    readonly Form owner;
    readonly Action<string> publish;
    readonly Action<bool> playing;
    readonly Timer timer = new Timer { Interval = 1000 };
    readonly HashSet<TcpClient> clients = new HashSet<TcpClient>();
    readonly Func<bool> occupied;
    AndroidIdentity identity;
    AirPlayReceiver.Request settings = new AirPlayReceiver.Request();
    TcpListener server;
    UdpClient discovery;
    TcpClient phone;
    MirrorFrames frames;
    AndroidDecoder decoder;
    MirrorWindow mirror;
    TaskCompletionSource<bool> approval;
    bool disposed, audio, silent, download;
    string address = "", device = "", message = "", id = "", invite = "", state = "idle";
    DateTime expiry;
    int generation;

    internal AndroidReceiver(Form owner, Action<string> publish, Action<bool> playing, Func<bool> occupied)
    {
        this.owner = owner; this.publish = publish; this.playing = playing; this.occupied = occupied;
        timer.Tick += (s,e) => {
            // The phone waits silently for our answer. A close or any further
            // input before approval ends this request, not the next one.
            if (approval != null && WaitingEnded()) { Finish("手机已取消连接。"); return; }
            if (DateTime.UtcNow < expiry || phone != null) return;
            if (download) Stop("安装码已过期，重新获取即可。"); else Refresh("");
        };
    }

    bool WaitingEnded()
    {
        try {
            Socket socket = phone.Client;
            return socket == null || socket.Poll(0, SelectMode.SelectRead);
        } catch (SocketException) { return true; }
        catch (ObjectDisposedException) { return true; }
    }

    void Status(string value, string detail = "") { state = value; message = detail; Publish(); }
    void Publish()
    {
        if (disposed) return;
        string uri = "";
        if (state == "ready") uri = "airview://mirror?v=1&host=" + address + "&port=" + Port + "&pin=" + identity.Pin + "&token=" + invite;
        if (state == "download") uri = "http://" + address + ":" + Port + "/" + invite + "/AirView-Android.apk";
        publish(json.Serialize(new { type="android", value=new {
            state, message, address, device, uri, id, audio, silent, paired=identity != null && identity.Paired,
            apk=File.Exists(Apk), expires=uri == "" ? "" : expiry.ToString("o"),
            privacy=mirror != null && mirror.Private, fullscreen=mirror != null && mirror.Fullscreen,
            width=mirror == null ? 0 : mirror.ViewSize.Width, height=mirror == null ? 0 : mirror.ViewSize.Height
        } }));
    }

    internal void Handle(string payload)
    {
        if (disposed) return;
        AirPlayReceiver.Request req;
        try { req = json.Deserialize<AirPlayReceiver.Request>(payload); }
        catch (ArgumentException) { return; }
        catch (InvalidOperationException) { return; }
        if (req == null) return;
        switch (req.action) {
            case "sync": Publish(); break;
            case "layout":
                settings = req;
                if (mirror != null) { mirror.Configure(settings); playing(settings.preventSleep); }
                break;
            case "start": case "download":
                if (phone == null && state != "opening") Start(req.action == "download");
                break;
            case "refresh": if (state == "ready") Refresh(""); break;
            case "approve": case "reject":
                if (approval != null && id == req.id && state == "pending") approval.TrySetResult(req.action == "approve");
                break;
            case "forget":
                if (state != "ready" || identity == null) break;
                try { identity.Forget(); Refresh("已清除记录，下次连接需重新扫码。"); }
                catch (Exception) { Status(state, "无法清除记录，请检查用户目录权限。"); }
                break;
            case "show": if (mirror != null) mirror.RevealVideo(); break;
            case "hide": if (mirror != null) mirror.Conceal(); break;
            case "disconnect": if (phone != null) Finish("镜像已结束。"); break;
            case "stop": Stop(""); break;
        }
    }

    async void Start(bool shareApk)
    {
        Stop("");
        int run = generation;
        Status("opening");
        try {
            if (shareApk && !File.Exists(Apk)) { Stop("未找到安装包，请从电脑复制安卓版 APK。"); return; }
            if (!shareApk && !File.Exists(AndroidDecoder.FileName)) { Stop("缺少安卓解码组件，请重新安装悦投。"); return; }
            string lan = AirPlayReceiver.HomeAddress();
            IPAddress ip, mask;
            if (!IPAddress.TryParse(lan, out ip) || !IPAddress.TryParse(LanFirewall.SubnetMask(lan), out mask)) {
                Stop("未找到家庭网络，请检查网线或 Wi-Fi 后重试。"); return;
            }
            if (!shareApk && identity == null) {
                var key = await Task.Run(() => new AndroidIdentity(profile));
                if (run != generation) { key.Dispose(); return; }
                identity = key;
            }
            address = lan; download = shareApk;
            server = new TcpListener(ip, Port) { ExclusiveAddressUse = true };
            server.Start(6);
            var local = ip.GetAddressBytes(); var subnet = mask.GetAddressBytes();
            timer.Start(); Refresh("");
            if (!shareApk) Discover(ip, local, subnet);
            while (run == generation) {
                var client = await server.AcceptTcpClientAsync();
                if (run != generation || clients.Count >= 6 || !Local((IPEndPoint)client.Client.RemoteEndPoint, local, subnet)) {
                    client.Close(); continue;
                }
                clients.Add(client);
                Serve(client, run);
            }
        } catch (Exception e) {
            if (generation == run) Stop(e is SocketException ? "无法开启接收，请检查网络或 7106 端口占用。" : "无法创建配对信息，请检查本机用户目录权限。");
        }
    }

    static bool Local(IPEndPoint peer, byte[] local, byte[] subnet)
    {
        var bytes = peer.Address.GetAddressBytes();
        return bytes.Length == 4 && !bytes.Where((b,i) => ((b ^ local[i]) & subnet[i]) != 0).Any();
    }
    async void Discover(IPAddress ip, byte[] local, byte[] subnet)
    {
        UdpClient socket = null;
        try {
            socket = discovery = new UdpClient(new IPEndPoint(ip, Port));
            byte[] response = Encoding.ASCII.GetBytes("AIRVIEW_MIRROR_V1 " + identity.Pin + " " + Port);
            DateTime next = DateTime.MinValue;
            while (socket == discovery) {
                var query = await socket.ReceiveAsync();
                if (socket != discovery || !identity.Paired || state != "ready" || DateTime.UtcNow < next ||
                    !Local(query.RemoteEndPoint, local, subnet) || query.Buffer.Length != 19 ||
                    Encoding.ASCII.GetString(query.Buffer) != "AIRVIEW_DISCOVER_V1") continue;
                next = DateTime.UtcNow.AddMilliseconds(200);
                await socket.SendAsync(response, response.Length, query.RemoteEndPoint);
            }
        } catch (ObjectDisposedException) { }
        catch (SocketException) { if (socket == discovery && state == "ready") Status(state, "自动发现暂不可用，请用悦投扫码。"); }
    }

    void Refresh(string detail)
    {
        expiry = DateTime.UtcNow.AddMinutes(download ? 5 : 3);
        invite = AndroidIdentity.Token();
        Status(download ? "download" : "ready", detail);
    }

    sealed class Hello
    {
        public int v { get; set; }
        public string token { get; set; }
        public string next { get; set; }
        public string name { get; set; }
    }
    static Hello Authenticate(SslStream tls, AndroidIdentity key)
    {
        tls.AuthenticateAsServer(key.Certificate, false, SslProtocols.Tls12, false);
        var line = new byte[1024];
        for (int i = 0; i < line.Length; ++i) {
            int b = tls.ReadByte();
            if (b == -1) throw new EndOfStreamException();
            if (b != 10) { line[i] = (byte)b; continue; }
            var hello = new JavaScriptSerializer { MaxJsonLength=1024, RecursionLimit=2 }
                .Deserialize<Hello>(new UTF8Encoding(false, true).GetString(line, 0, i));
            if (hello == null || hello.v != 1 || String.IsNullOrWhiteSpace(hello.name) || hello.name.Length > 64 ||
                Regex.IsMatch(hello.name, @"[\p{Cc}\p{Cf}\p{Cs}]") || !AndroidIdentity.Valid(hello.next)) break;
            return hello;
        }
        throw new InvalidDataException();
    }
    static Task Respond(SslStream tls, string status)
    {
        byte[] data = Encoding.ASCII.GetBytes(status + "\n");
        return tls.WriteAsync(data, 0, data.Length);
    }
    static bool Download(TcpClient client, string host, string token, DateTime expires)
    {
        var request = new PhoneHub.Request { Client = client };
        if (!request.Parse() || request.Header("Host") != host || request.Length != 0 || DateTime.UtcNow >= expires ||
            request.Route != "GET /" + token + "/AirView-Android.apk") return false;
        using (var file = File.OpenRead(Apk)) {
            request.Begin("200 OK", "application/vnd.android.package-archive", file.Length,
                "Content-Disposition: attachment; filename=\"AirView-Android.apk\"\r\n");
            file.CopyTo(request.Output);
        }
        return true;
    }

    async void Serve(TcpClient client, int run)
    {
        string detail = "连接已断开，请在手机上重新连接。";
        try {
            client.NoDelay = true; client.ReceiveTimeout = client.SendTimeout = 8000;
            if (download) {
                string host = address + ":" + Port, token = invite;
                DateTime expires = expiry;
                bool sent = await Task.Run(() => Download(client, host, token, expires));
                if (sent && generation == run && download) Status("download", "安装包已发送，安装完成后切换到配对码。");
                return;
            }
            using (var tls = new SslStream(client.GetStream(), false)) {
                var read = Task.Run(() => Authenticate(tls, identity));
                if (await Task.WhenAny(read, Task.Delay(10000)) != read) client.Close();
                var hello = await read;
                if (generation != run) return;
                bool paired = identity.Known(hello.token);
                if (!paired && (DateTime.UtcNow >= expiry || !AndroidIdentity.Matches(hello.token, invite))) {
                    await Respond(tls, "EXPIRED"); return;
                }
                if (phone != null || occupied()) { await Respond(tls, "BUSY"); return; }
                phone = client; device = hello.name.Trim(); id = Guid.NewGuid().ToString("N");
                approval = new TaskCompletionSource<bool>();
                var answer = approval.Task;
                Status("pending");
                bool allowed = await Task.WhenAny(answer, Task.Delay(50000)) == answer && answer.Result;
                if (phone != client) return;
                approval = null;
                if (!allowed || occupied()) {
                    detail = allowed ? "其他设备正在投屏。" : answer.IsCompleted ? "已拒绝此次连接。" : "确认已超时，请重新连接。";
                    await Respond(tls, allowed ? "BUSY" : "DENIED"); return;
                }
                Status("starting", "正在准备播放器…");
                frames = new MirrorFrames();
                decoder = new AndroidDecoder();
                Task<bool> loaded = decoder.Start(profile, frames.Name, line => Dispatch(client, line));
                bool ready = await Task.WhenAny(loaded, Task.Delay(8000)) == loaded && loaded.Result;
                if (phone != client) return;
                if (!ready) { detail = "播放器启动失败，请检查组件并重试。"; await Respond(tls, "BUSY"); return; }
                if (paired && !AndroidIdentity.Matches(hello.token, hello.next)) { await Respond(tls, "DENIED"); return; }
                await Respond(tls, "OK");
                if (phone != client) return;
                if (!paired) identity.Remember(hello.next);
                Status("starting", "等待手机允许屏幕共享…");
                tls.ReadTimeout = 70000;
                var player = decoder;
                var stream = Task.Run(() => player.Receive(tls));
                if (await Task.WhenAny(stream, Task.Delay(70000)) != stream && phone == client && mirror == null)
                    Finish("未收到画面，请在手机上重新授权共享。");
                await stream;
                detail = "手机已结束镜像。";
            }
        } catch (InvalidDataException) { detail = "手机数据格式不兼容，请使用配套版本。"; }
        catch (Exception) { /* No packet contents, token, key or peer address in errors. */ }
        finally {
            clients.Remove(client);
            if (phone == client) Finish(detail);
            client.Close();
        }
    }

    void Dispatch(TcpClient client, string line)
    {
        try { owner.BeginInvoke((Action)(() => {
            if (disposed || phone != client) return;
            switch (line) {
                case "ERROR": Finish("解码器未能继续播放，请重新连接。"); return;
                case "AUDIO": audio = true; silent = false; break;
                case "SILENT": audio = false; silent = true; break;
                case "VIDEO":
                    if (mirror != null) return;
                    client.ReceiveTimeout = 30000;
                    mirror = new MirrorWindow(owner, frames, device, settings, Publish,
                        () => owner.BeginInvoke((Action)(() => { if (phone == client) Finish("镜像已结束。"); })),
                        decoder.SetVolume, label => {
                            settings.display = label;
                            publish(json.Serialize(new {type="mirrorDisplay", value=label}));
                        });
                    playing(settings.preventSleep);
                    Status("streaming"); return;
            }
            Publish();
        })); } catch (InvalidOperationException) { }
    }

    void Finish(string detail)
    {
        // Completing the task can synchronously resume Serve on this thread.
        var client = phone; phone = null;
        var pending = approval; approval = null;
        if (pending != null) pending.TrySetResult(false);
        if (client != null) client.Close();
        if (decoder != null) { decoder.Dispose(); decoder = null; }
        if (mirror != null) { mirror.Dispose(); mirror = null; }
        if (frames != null) { frames.Dispose(); frames = null; }
        id = device = ""; silent = audio = false; playing(false);
        if (server != null) Refresh(detail);
    }

    void Stop(string reason)
    {
        ++generation; timer.Stop();
        if (server != null) { server.Stop(); server = null; }
        if (discovery != null) { discovery.Close(); discovery = null; }
        Finish("");
        foreach (var socket in clients) socket.Close();
        clients.Clear();
        address = invite = "";
        Status(reason == "" ? "idle" : "error", reason);
    }

    public void Dispose()
    {
        disposed = true; Stop(""); timer.Dispose();
        if (identity != null) identity.Dispose();
    }
}
