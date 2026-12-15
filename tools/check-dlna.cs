using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Xml.Linq;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

// Use the compiled receiver and the same WebView2 player as the desktop app.
// The only controller is a synthetic local peer; never log the LAN identity.
sealed class DlnaTest : Form
{
    const string Device = "urn:schemas-upnp-org:device:MediaRenderer:1";
    const string TestName = "AirView DLNA Test";
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    static readonly IPEndPoint Group = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
    readonly WebView2 view = new WebView2 { Dock = DockStyle.Fill };
    readonly string root = AppDomain.CurrentDomain.BaseDirectory;
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    readonly TaskCompletionSource<bool> browserExit = new TaskCompletionSource<bool>();
    CoreWebView2 web;
    IDisposable receiver;
    MethodInfo handle;
    IPAddress host;
    Uri origin;
    UdpClient observer;
    TcpListener media;
    string stage = "startup", expectedTitle, expectedMedia;
    bool closing, safeOffer;
    int alive, bye, refreshes, requests;

    [STAThread] static int Main()
    {
        Environment.ExitCode = 1;
        Application.EnableVisualStyles();
        using (var form = new DlnaTest()) Application.Run(form);
        return Environment.ExitCode;
    }

    DlnaTest()
    {
        Size = new Size(1280, 780);
        ShowInTaskbar = false;
        Opacity = 0;
        Controls.Add(view);
    }
    protected override bool ShowWithoutActivation { get { return true; } }

    void Publish(string text)
    {
        if (closing) return;
        if (InvokeRequired) { BeginInvoke((Action<string>)Publish, text); return; }
        var envelope = json.Deserialize<Envelope>(text);
        var value = envelope.value;
        if (value.kind == "announce") ++refreshes;
        if (value.kind == "state") {
            var item = value.pending;
            safeOffer = item != null && item.peer == host.ToString() && item.title == expectedTitle && item.host == expectedMedia;
        }
        web.PostWebMessageAsJson(text);
    }
    sealed class Offer { public string title {get;set;} public string peer {get;set;} public string host {get;set;} }
    sealed class State { public string kind {get;set;} public Offer pending {get;set;} }
    sealed class Envelope { public State value {get;set;} }

    void Send(string payload) { handle.Invoke(receiver, new object[] { payload }); }
    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try {
            var app = Assembly.LoadFrom(Path.Combine(root, "AirView.exe"));
            var lan = app.GetType("AirPlayReceiver", true).GetMethod("HomeAddress", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            host = IPAddress.Parse((string)lan.Invoke(null, null));
            origin = new Uri("http://" + host + ":7191/");
            var type = app.GetType("DlnaReceiver", true);
            receiver = (IDisposable)Activator.CreateInstance(type, All, null, new object[] {this, (Action<string>)Publish}, null);
            handle = type.GetMethod("Handle", All);
            var options = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required --mute-audio");
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(root, "profile"), options);
            env.BrowserProcessExited += (s, args) => browserExit.TrySetResult(true);
            await view.EnsureCoreWebView2Async(env);
            web = view.CoreWebView2;
            type.GetMethod("Attach", All).Invoke(receiver, new object[] {web});
            web.SetVirtualHostNameToFolderMapping("airview.local", Path.Combine(root,"app"), CoreWebView2HostResourceAccessKind.Deny);
            web.WebMessageReceived += (s, args) => {
                string msg = args.TryGetWebMessageAsString();
                if (msg == null || !msg.StartsWith("dlna:")) return;
                if (msg.Contains("\"approve\"") && !safeOffer) return;
                Send(msg.Substring(5));
            };
            await web.AddScriptToExecuteOnDocumentCreatedAsync("localStorage.setItem('airview.preview.options',JSON.stringify({castMethod:1,name:'" + TestName + "',private:true}))");
            web.Navigate("https://airview.local/index.html#cast");
            await TestDiscovery();
            await TestPlayback();
            await TestStop();
            Environment.ExitCode = 0;
        } catch (Exception error) {
            Console.Error.WriteLine("DLNA check failed: " + stage + " (" + error.GetBaseException().GetType().Name + ")");
        } finally {
            closing = true;
            if (receiver != null) receiver.Dispose();
            if (observer != null) observer.Close();
            if (media != null) media.Stop();
            view.Dispose();
        }
        if (web != null) await Task.WhenAny(browserExit.Task, Task.Delay(8000));
        Close();
    }

    async Task Until(string label, Func<Task<bool>> condition, int timeout = 6000)
    {
        stage = label;
        var clock = Stopwatch.StartNew();
        do {
            if (await condition()) return;
            await Task.Delay(60);
        } while (clock.ElapsedMilliseconds < timeout);
        throw new TimeoutException();
    }
    async Task<bool> Boolean(string expression)
    {
        return await web.ExecuteScriptAsync("Boolean(" + expression + ")") == "true";
    }
    Task PressButton(string text)
    {
        return Until("button: " + text, () => Boolean("[...document.querySelectorAll('.dlna-session button,.dlna-offer button')].some(b=>!b.disabled&&b.textContent.trim()==='" + text + "'&&(b.click(),true))"));
    }
    static void Require(bool check) { if (!check) throw new InvalidOperationException(); }

    async void WatchAnnouncements()
    {
        try {
            while (!closing) {
                var datagram = await observer.ReceiveAsync();
                var text = Encoding.ASCII.GetString(datagram.Buffer);
                if (!datagram.RemoteEndPoint.Address.Equals(host) || !text.Contains("NT: " + Device + "\r\n")) continue;
                if (text.Contains("NTS: ssdp:alive") && text.Contains("LOCATION: " + origin + "device.xml")) ++alive;
                if (text.Contains("NTS: ssdp:byebye")) ++bye;
            }
        } catch (ObjectDisposedException) { }
        catch (SocketException) { }
    }

    async Task TestDiscovery()
    {
        stage = "join multicast group";
        observer = new UdpClient(AddressFamily.InterNetwork);
        observer.ExclusiveAddressUse = false;
        observer.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        observer.Client.Bind(new IPEndPoint(host, Group.Port));
        observer.JoinMulticastGroup(Group.Address, host);
        WatchAnnouncements();
        await PressButton("开启接收");
        await Until("initial and repeated announcements", () => Task.FromResult(alive >= 2));
        stage = "device XML";
        using (var wc = new WebClient { Proxy = null }) {
            var description = await wc.DownloadDataTaskAsync(new Uri(origin, "device.xml"));
            Require(XElement.Parse(Encoding.UTF8.GetString(description)).Descendants().Any(e => e.Name.LocalName == "friendlyName" && e.Value == TestName));
        }
        int previous = alive;
        await PressButton("重新广播");
        await Until("refresh over UDP and UI", async () => alive > previous && refreshes == 1 &&
            await Boolean("document.body.innerText.includes('已重新广播')"));
        stage = "duplicate refresh cooldown";
        Send("{\"action\":\"announce\"}");
        Require(refreshes == 1 && await Boolean("[...document.querySelectorAll('.dlna-session button')].some(b=>b.disabled&&b.textContent.trim()==='重新广播')"));
        using (var probe = new UdpClient(new IPEndPoint(host, 0))) {
            probe.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, host.GetAddressBytes());
            probe.Ttl = 1;
            var data = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: " + Group + "\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: " + Device + "\r\n\r\n");
            await probe.SendAsync(data, data.Length, Group);
            var response = probe.ReceiveAsync();
            await Until("M-SEARCH unicast response", async () => {
                if (!response.IsCompleted) return false;
                var packet = await response;
                string text = Encoding.ASCII.GetString(packet.Buffer);
                if (packet.RemoteEndPoint.Address.Equals(host) && text.StartsWith("HTTP/1.1 200") &&
                    text.Contains("ST: " + Device) && text.Contains("LOCATION: " + origin + "device.xml")) return true;
                response = probe.ReceiveAsync();
                return false;
            });
        }
        await Until("recent search text", () => Boolean("document.querySelector('.dlna-session')?.innerText.includes('最近 30 秒已响应')"));
        // Advance only this isolated receiver's timestamp to cover expiration
        // without relying on a completely quiet household network for 30 sec.
        var t = receiver.GetType();
        lock (t.GetField("gate", All).GetValue(receiver)) {
            t.GetField("lastSearch", All).SetValue(receiver, DateTime.UtcNow.AddSeconds(-31));
            t.GetMethod("Tick", All).Invoke(receiver, new object[] { null });
        }
        await Until("recent search expiration", () => Boolean("document.querySelector('.dlna-session')?.innerText.includes('还未收到新的设备搜索请求')"));
        await PressButton("重新广播");
        await Until("refresh after cooldown", () => Task.FromResult(refreshes == 2));
        Console.WriteLine("DLNA OK: announcements, refresh, cooldown, M-SEARCH response, recent search and expiration.");
    }

    async Task TestStop()
    {
        Send("{\"action\":\"stop\"}");
        await Until("receiver shutdown", () => Task.FromResult(bye > 0));
        stage = "listener released";
        using (var probe = new TcpClient()) {
            try { await probe.ConnectAsync(host, 7191); throw new InvalidOperationException(); }
            catch (SocketException ex) { Require(ex.SocketErrorCode == SocketError.ConnectionRefused); }
        }
        Console.WriteLine("DLNA OK: goodbye and listener release.");
    }

    // A 24-second PCM fixture, generated in memory, contains no user media.
    static byte[] Wave()
    {
        const int bytes = 24 * 8000 * 2;
        using (var stream = new MemoryStream())
        using (var wave = new BinaryWriter(stream)) {
            wave.Write(Encoding.ASCII.GetBytes("RIFF")); wave.Write(bytes + 36);
            wave.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); wave.Write(16);
            wave.Write((short)1); wave.Write((short)1); wave.Write(8000); wave.Write(16000);
            wave.Write((short)2); wave.Write((short)16);
            wave.Write(Encoding.ASCII.GetBytes("data")); wave.Write(bytes); wave.Write(new byte[bytes]);
            return stream.ToArray();
        }
    }

    void Serve()
    {
        var data = Wave();
        while (!closing) {
            try {
                using (var client = media.AcceptTcpClient()) {
                    if (!host.Equals(((IPEndPoint)client.Client.RemoteEndPoint).Address)) continue;
                    client.ReceiveTimeout = client.SendTimeout = 3000;
                    using (var stream = client.GetStream())
                    using (var reader = new StreamReader(stream, Encoding.ASCII)) {
                        var request = reader.ReadLine();
                        if (request != "GET /clip.wav HTTP/1.1" && request != "HEAD /clip.wav HTTP/1.1") continue;
                        Interlocked.Increment(ref requests);
                        int start = 0, end = data.Length - 1;
                        string header;
                        bool range = false;
                        while (!String.IsNullOrEmpty(header = reader.ReadLine())) {
                            var match = Regex.Match(header, @"^Range:\s*bytes=(\d+)-(\d*)$", RegexOptions.IgnoreCase);
                            if (!match.Success) continue;
                            range = true;
                            start = Int32.Parse(match.Groups[1].Value);
                            if (match.Groups[2].Length > 0) end = Math.Min(end, Int32.Parse(match.Groups[2].Value));
                        }
                        if (start > end) continue;
                        int count = end - start + 1;
                        string reply = range ? "206 Partial Content\r\nContent-Range: bytes " + start + "-" + end + "/" + data.Length : "200 OK";
                        byte[] headers = Encoding.ASCII.GetBytes("HTTP/1.1 " + reply + "\r\nContent-Type: audio/wav\r\nAccept-Ranges: bytes\r\nContent-Length: " + count + "\r\nConnection: close\r\n\r\n");
                        stream.Write(headers, 0, headers.Length);
                        if (request.StartsWith("GET")) stream.Write(data, start, count);
                    }
                }
            } catch (IOException) { }
            catch (SocketException) { return; }
        }
    }

    async Task<XElement> Soap(string action, bool denied, params XElement[] fields)
    {
        string service = action.Contains("Volume") || action.Contains("Mute") ? "RenderingControl" : "AVTransport";
        XNamespace soap = "http://schemas.xmlsoap.org/soap/envelope/";
        XNamespace api = "urn:schemas-upnp-org:service:" + service + ":1";
        var xml = new XElement(soap+"Envelope", new XElement(soap+"Body", new XElement(api+action, new XElement("InstanceID", 0), fields)));
        var request = (HttpWebRequest)WebRequest.Create(new Uri(origin, service + "/control"));
        request.Method = "POST";
        request.Proxy = null;
        request.ContentType = "text/xml";
        request.Timeout = request.ReadWriteTimeout = 3000;
        request.Headers["SOAPAction"] = "\"" + api.NamespaceName + "#" + action + "\"";
        var body = Encoding.UTF8.GetBytes(xml.ToString());
        request.ContentLength = body.Length;
        return await Task.Run(() => {
            using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
            HttpWebResponse response;
            try { response = (HttpWebResponse)request.GetResponse(); }
            catch (WebException error) {
                if (!denied || error.Response == null) throw;
                response = (HttpWebResponse)error.Response;
            }
            using (response) {
                Require((int)response.StatusCode == (denied ? 500 : 200));
                return XElement.Load(response.GetResponseStream());
            }
        });
    }

    async Task<string> Read(string action, string key)
    {
        var response = await Soap(action, false);
        return response.Descendants().Single(v => v.Name.LocalName == key).Value;
    }

    async Task OfferClip()
    {
        expectedTitle = "DLNA fixture " + Guid.NewGuid().ToString("N");
        stage = "offer clip";
        await Soap("SetAVTransportURI", false, new XElement("CurrentURI", "http://" + expectedMedia + "/clip.wav"),
            new XElement("CurrentURIMetaData", new XElement("item", new XElement("title", expectedTitle)).ToString()));
        await Soap("Play", false);
        await Until("offer dialog", async () => safeOffer && await Boolean("document.querySelector('.dlna-offer[open]')"));
        Require(requests == 0);
    }

    async Task TestPlayback()
    {
        media = new TcpListener(host, 0);
        media.Start();
        expectedMedia = media.LocalEndpoint.ToString();
        var server = Task.Run((Action)Serve);
        await OfferClip();
        await Soap("SetVolume", true, new XElement("DesiredVolume", 42));
        await PressButton("拒绝");
        await Until("reject without media fetch", async () => !safeOffer && await Read("GetTransportInfo", "CurrentTransportState") == "NO_MEDIA_PRESENT");
        await Soap("Play", true);
        Require(requests == 0);
        await OfferClip();
        await PressButton("允许本次投放");
        await Until("real media playback", async () => requests > 0 && await Boolean("[...document.querySelectorAll('video')].some(v=>!v.paused&&v.duration===24&&v.currentTime>1)"), 10000);
        await Until("elapsed time", async () => await Read("GetPositionInfo", "RelTime") != "00:00:00");
        await Soap("Pause", false);
        await Until("pause", () => Boolean("document.querySelector('video')?.paused"));
        await Soap("Seek", false, new XElement("Unit", "REL_TIME"), new XElement("Target", "00:00:12"));
        await Until("seek", () => Boolean("document.querySelector('video')?.currentTime>=12"));
        await Soap("Play", false);
        await Until("resume", () => Boolean("document.querySelector('video')?.currentTime>=13"));
        await Soap("SetVolume", false, new XElement("DesiredVolume", 73));
        await Until("volume", () => Boolean("Math.round(document.querySelector('video')?.volume*100)===73"));
        Require(await Read("GetVolume", "CurrentVolume") == "73");
        await Soap("SetMute", false, new XElement("DesiredMute", 1));
        await Until("muted", () => Boolean("document.querySelector('video')?.muted"));
        await Soap("SetMute", false, new XElement("DesiredMute", 0));
        await Until("unmuted", () => Boolean("!document.querySelector('video')?.muted && Math.round(document.querySelector('video')?.volume*100)===73"));
        await Soap("Stop", false);
        await Until("release video", () => Boolean("!document.querySelector('video')"));
        Require(await Read("GetTransportInfo", "CurrentTransportState") == "NO_MEDIA_PRESENT");
        await Soap("SetVolume", true, new XElement("DesiredVolume", 11));
        media.Stop();
        await server;
        Console.WriteLine("DLNA OK: reject, approve, WebView2 playback, pause, seek, resume, volume, mute, stop and permissions.");
    }
}
