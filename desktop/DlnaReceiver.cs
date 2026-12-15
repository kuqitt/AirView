using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
using System.Xml;
using System.Xml.Linq;
using Microsoft.Web.WebView2.Core;

// A single MediaRenderer for the desktop player. Only the selected LAN interface
// participates in SSDP; playback is granted by the desktop, not by discovery.
internal sealed class DlnaReceiver : IDisposable
{
    const int Port = 7191;
    const string MediaHost = "https://dlna.airview.local/";
    const string Server = "Windows/10.0 UPnP/1.0 AirView/1.0";
    const string Device = "urn:schemas-upnp-org:device:MediaRenderer:1";
    const string AV = "AVTransport", RC = "RenderingControl", CM = "ConnectionManager";
    const string Actions = "Play,Pause,Stop,Seek";
    static readonly string Sink = String.Join(",", new[] { "video/mp4", "video/webm", "video/quicktime",
        "application/vnd.apple.mpegurl", "application/x-mpegURL", "audio/mpeg", "audio/mp4", "audio/aac", "audio/wav", "audio/flac" }
        .Select(mime => "http-get:*:" + mime + ":*"));
    static readonly IPEndPoint Group = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
    static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";
    static readonly XNamespace Event = "urn:schemas-upnp-org:event-1-0";
    static readonly XNamespace Desc = "urn:schemas-upnp-org:device-1-0";
    static readonly XNamespace Scpd = "urn:schemas-upnp-org:service-1-0";
    static readonly XNamespace Dlna = "urn:schemas-dlna-org:device-1-0";
    static readonly string[] Services = { AV, RC, CM };
    static readonly string Udn = DeviceId();
    static readonly string[] Targets = new[] { "upnp:rootdevice", Udn, Device }.Concat(Services.Select(ServiceType)).ToArray();
    static readonly Dictionary<string, string> Schemas = Services.ToDictionary(s => s, Schema);

    static string DeviceId()
    {
        // Keep one UDN across renames and DHCP leases without publishing the PC name.
        using (var sha = SHA256.Create()) return "uuid:" + new Guid(sha.ComputeHash(Utf8.GetBytes(
            "AirView.DLNA:" + Environment.MachineName)).Take(16).ToArray());
    }
    static string ServiceType(string service) { return "urn:schemas-upnp-org:service:" + service + ":1"; }
    static string Xml(XElement root) { return "<?xml version=\"1.0\" encoding=\"utf-8\"?>" + root.ToString(SaveOptions.DisableFormatting); }
    static XElement Version(XNamespace ns)
    {
        return new XElement(ns + "specVersion", new XElement(ns + "major", 1), new XElement(ns + "minor", 0));
    }
    static string Description(string origin, string name)
    {
        return Xml(new XElement(Desc + "root", new XAttribute(XNamespace.Xmlns + "dlna", Dlna), Version(Desc),
            new XElement(Desc + "URLBase", origin), new XElement(Desc + "device",
                new XElement(Desc + "deviceType", Device), new XElement(Desc + "friendlyName", name),
                new XElement(Desc + "manufacturer", "AirView"), new XElement(Desc + "modelName", "AirView"),
                new XElement(Desc + "UDN", Udn), new XElement(Dlna + "X_DLNADOC", "DMR-1.50"),
                new XElement(Desc + "serviceList", Services.Select(s => new XElement(Desc + "service",
                    new XElement(Desc + "serviceType", ServiceType(s)), new XElement(Desc + "serviceId", "urn:upnp-org:serviceId:" + s),
                    new XElement(Desc + "SCPDURL", "/" + s + ".xml"), new XElement(Desc + "controlURL", "/" + s + "/control"),
                    new XElement(Desc + "eventSubURL", "/" + s + "/event")))))));
    }

    // Each action argument references a named state variable. Prefix outputs with
    // '>' and separate the argument from a distinct state variable with ':'.
    static string Schema(string service)
    {
        var actions = new XElement(Scpd + "actionList");
        var vars = new Dictionary<string, XElement>();
        Action<string> variable = key => {
            if (vars.ContainsKey(key)) return;
            bool events = key == "LastChange" || (service == CM && !key.StartsWith("A_ARG_TYPE_"));
            string type = "string", values = null;
            switch (key) {
                case "A_ARG_TYPE_InstanceID": case "CurrentTrack": case "NumberOfTracks": type = "ui4"; break;
                case "RelativeCounterPosition": case "AbsoluteCounterPosition": case "A_ARG_TYPE_ConnectionID":
                case "A_ARG_TYPE_AVTransportID": case "A_ARG_TYPE_RcsID": type = "i4"; break;
                case "AVTransportURI": case "CurrentTrackURI": case "NextAVTransportURI": type = "uri"; break;
                case "Volume": type = "ui2"; break;
                case "Mute": type = "boolean"; break;
                case "TransportState": values = "STOPPED PLAYING TRANSITIONING PAUSED_PLAYBACK NO_MEDIA_PRESENT"; break;
                case "TransportStatus": values = "OK ERROR_OCCURRED"; break;
                case "CurrentPlayMode": values = "NORMAL"; break;
                case "TransportPlaySpeed": values = "1"; break;
                case "PlaybackStorageMedium": values = "NETWORK NONE"; break;
                case "RecordStorageMedium": case "RecordMediumWriteStatus": case "CurrentRecordQualityMode": values = "NOT_IMPLEMENTED"; break;
                case "A_ARG_TYPE_SeekMode": values = "REL_TIME ABS_TIME"; break;
                case "A_ARG_TYPE_Channel": values = "Master"; break;
                case "A_ARG_TYPE_Direction": values = "Input Output"; break;
                case "A_ARG_TYPE_ConnectionStatus": values = "OK ContentFormatMismatch InsufficientBandwidth UnreliableChannel Unknown"; break;
            }
            vars[key] = new XElement(Scpd + "stateVariable", new XAttribute("sendEvents", events ? "yes" : "no"),
                new XElement(Scpd + "name", key), new XElement(Scpd + "dataType", type),
                values == null ? null : new XElement(Scpd + "allowedValueList", values.Split(' ').Select(v => new XElement(Scpd + "allowedValue", v))),
                key == "Volume" ? new XElement(Scpd + "allowedValueRange", new XElement(Scpd + "minimum", 0),
                    new XElement(Scpd + "maximum", 100), new XElement(Scpd + "step", 1)) : null);
        };
        Action<string, string> add = (action, spec) => {
            var args = new XElement(Scpd + "argumentList");
            if (service != CM) spec = "InstanceID:A_ARG_TYPE_InstanceID " + spec;
            foreach (var arg in spec.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) {
                var pair = arg.TrimStart('>').Split(':');
                string key = pair.Last();
                variable(key);
                args.Add(new XElement(Scpd + "argument", new XElement(Scpd + "name", pair[0]),
                    new XElement(Scpd + "direction", arg.StartsWith(">") ? "out" : "in"), new XElement(Scpd + "relatedStateVariable", key)));
            }
            actions.Add(new XElement(Scpd + "action", new XElement(Scpd + "name", action), args));
        };
        if (service != CM) variable("LastChange");
        if (service == AV) {
            add("SetAVTransportURI", "CurrentURI:AVTransportURI CurrentURIMetaData:AVTransportURIMetaData");
            add("Play", "Speed:TransportPlaySpeed"); add("Pause", ""); add("Stop", "");
            add("Seek", "Unit:A_ARG_TYPE_SeekMode Target:A_ARG_TYPE_SeekTarget");
            add("GetTransportInfo", ">CurrentTransportState:TransportState >CurrentTransportStatus:TransportStatus >CurrentSpeed:TransportPlaySpeed");
            add("GetTransportSettings", ">PlayMode:CurrentPlayMode >RecQualityMode:CurrentRecordQualityMode");
            add("GetCurrentTransportActions", ">Actions:CurrentTransportActions");
            add("GetDeviceCapabilities", ">PlayMedia:PossiblePlaybackStorageMedia >RecMedia:PossibleRecordStorageMedia >RecQualityModes:PossibleRecordQualityModes");
            add("GetPositionInfo", ">Track:CurrentTrack >TrackDuration:CurrentTrackDuration >TrackMetaData:CurrentTrackMetaData >TrackURI:CurrentTrackURI " +
                ">RelTime:RelativeTimePosition >AbsTime:AbsoluteTimePosition >RelCount:RelativeCounterPosition >AbsCount:AbsoluteCounterPosition");
            add("GetMediaInfo", ">NrTracks:NumberOfTracks >MediaDuration:CurrentMediaDuration >CurrentURI:AVTransportURI >CurrentURIMetaData:AVTransportURIMetaData " +
                ">NextURI:NextAVTransportURI >NextURIMetaData:NextAVTransportURIMetaData >PlayMedium:PlaybackStorageMedium >RecordMedium:RecordStorageMedium >WriteStatus:RecordMediumWriteStatus");
        } else if (service == RC) {
            foreach (string key in new[] { "Volume", "Mute" }) {
                add("Get" + key, "Channel:A_ARG_TYPE_Channel >Current" + key + ":" + key);
                add("Set" + key, "Channel:A_ARG_TYPE_Channel Desired" + key + ":" + key);
            }
        } else {
            add("GetProtocolInfo", ">Source:SourceProtocolInfo >Sink:SinkProtocolInfo");
            add("GetCurrentConnectionIDs", ">ConnectionIDs:CurrentConnectionIDs");
            add("GetCurrentConnectionInfo", "ConnectionID:A_ARG_TYPE_ConnectionID >RcsID:A_ARG_TYPE_RcsID >AVTransportID:A_ARG_TYPE_AVTransportID " +
                ">ProtocolInfo:A_ARG_TYPE_ProtocolInfo >PeerConnectionManager:A_ARG_TYPE_ConnectionManager >PeerConnectionID:A_ARG_TYPE_ConnectionID " +
                ">Direction:A_ARG_TYPE_Direction >Status:A_ARG_TYPE_ConnectionStatus");
        }
        return Xml(new XElement(Scpd + "scpd", Version(Scpd), actions, new XElement(Scpd + "serviceStateTable", vars.Values)));
    }

    sealed class Request
    {
        public string action { get; set; }
        public string name { get; set; }
        public string id { get; set; }
        public int volume { get; set; }
        public double duration { get; set; }
        public double position { get; set; }
        public bool paused { get; set; }
        public bool failed { get; set; }
        public bool ended { get; set; }
    }
    sealed class Media
    {
        public string Id = Guid.NewGuid().ToString("N"), Peer, Url, Host, Title, Metadata;
        public bool Relay;
        public string PlayerUrl { get { return Relay ? MediaHost + Id : Url; } }
        public DateTime Expires = DateTime.UtcNow.AddMinutes(1);
        public bool Playing, Opened, Failed, Ended;
        public double Duration, Position;
        public string State { get { return Failed || Ended ? "STOPPED" : Playing ? (Opened ? "PLAYING" : "TRANSITIONING") : Opened ? "PAUSED_PLAYBACK" : "STOPPED"; } }
    }
    readonly object gate = new object();
    readonly Action<string> publish;
    readonly System.Threading.Timer timer;
    readonly HashSet<TcpClient> clients = new HashSet<TcpClient>();
    readonly HashSet<HttpWebRequest> requests = new HashSet<HttpWebRequest>();
    readonly List<Subscription> subscriptions = new List<Subscription>();
    CoreWebView2 web;
    TcpListener listener;
    UdpClient ssdp;
    string address = "", name = "", description, origin, message = "";
    byte[] local, mask;
    DateTime nextAlive, lastSearch, lastRefresh;
    bool recentSearch;
    Media pending, current;
    int volume = 60, lastAudible = 60;
    bool muted, disposed;

    internal DlnaReceiver(Form owner, Action<string> publish)
    {
        this.publish = publish;
        timer = new System.Threading.Timer(Tick, null, Timeout.Infinite, Timeout.Infinite);
    }
    void Emit(object value)
    {
        if (!disposed) publish(new JavaScriptSerializer().Serialize(new { type = "dlna", value }));
    }
    void Update()
    {
        Emit(new {
            kind = "state", active = listener != null, name, address, message, recentSearch,
            current = current == null ? null : new { id = current.Id, peer = current.Peer, title = current.Title, opened = current.Opened },
            pending = pending == null ? null : new { id = pending.Id, peer = pending.Peer, title = pending.Title, host = pending.Host }
        });
    }
    void Command(string action, double value = 0)
    {
        Emit(new { kind = "command", id = current.Id, action, value });
    }
    void Open()
    {
        current.Opened = true;
        Emit(new { kind = "play", id = current.Id, url = current.PlayerUrl, title = current.Title, position = current.Position });
    }
    void Release(bool stopPlayer)
    {
        if (stopPlayer && current != null && current.Opened) Command("stop");
        foreach (var req in requests) req.Abort();
        requests.Clear();
        current = null;
    }
    public void Handle(string payload)
    {
        Request request;
        try { request = new JavaScriptSerializer { RecursionLimit = 4 }.Deserialize<Request>(payload); }
        catch (ArgumentException) { return; }
        catch (InvalidOperationException) { return; }
        if (request == null) return;
        lock (gate) {
            if (disposed) return;
            switch (request.action) {
                case "start": Start(request.name); break;
                case "stop": Stop(); break;
                case "sync": break;
                case "announce":
                    if (listener == null || DateTime.UtcNow < lastRefresh.AddSeconds(3)) return;
                    try {
                        Announce(true);
                        lastRefresh = DateTime.UtcNow;
                        nextAlive = lastRefresh.AddSeconds(2);
                        Emit(new { kind = "announce" });
                    } catch (SocketException) { NetworkLost(); }
                    return;
                case "approve": case "reject":
                    if (pending == null || pending.Id != request.id) return;
                    if (request.action == "approve" && DateTime.UtcNow < pending.Expires) {
                        Release(false);
                        current = pending;
                        current.Expires = DateTime.UtcNow.AddMinutes(1);
                        if (current.Playing) Open();
                    }
                    pending = null;
                    break;
                case "disconnect": case "detach":
                    if (current == null || current.Id != request.id) return;
                    Release(request.action == "disconnect");
                    break;
                case "deck":
                    if (listener == null) return;
                    if (request.volume > 0 && request.volume <= 100) volume = lastAudible = request.volume;
                    else if (!muted) volume = 0;
                    muted = request.volume == 0;
                    if (current != null && current.Id == request.id && current.Opened) {
                        current.Duration = Math.Max(0, request.duration);
                        current.Position = Math.Max(0, request.position);
                        current.Playing = !request.paused;
                        current.Failed = request.failed;
                        current.Ended = request.ended;
                    }
                    NotifyChanges();
                    return;
                default: return;
            }
            Update(); NotifyChanges();
        }
    }

    void Start(string displayName)
    {
        if (listener != null) return;
        try {
            IPAddress ip, netmask;
            string home = AirPlayReceiver.HomeAddress();
            if (!IPAddress.TryParse(home, out ip) || !IPAddress.TryParse(LanFirewall.SubnetMask(home), out netmask) ||
                ip.AddressFamily != AddressFamily.InterNetwork || netmask.AddressFamily != AddressFamily.InterNetwork) {
                message = "未找到家庭网络，请连接家中路由器后重试。"; return;
            }
            address = home; local = ip.GetAddressBytes(); mask = netmask.GetAddressBytes();
            name = String.IsNullOrWhiteSpace(displayName) ? "AirView 悦投" : XmlConvert.VerifyXmlChars(displayName.Trim());
            origin = "http://" + home + ":" + Port + "/";
            description = Description(origin, name);
            listener = new TcpListener(ip, Port) { ExclusiveAddressUse = true };
            listener.Start(16);
            ssdp = new UdpClient(AddressFamily.InterNetwork);
            ssdp.ExclusiveAddressUse = false;
            ssdp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            ssdp.Client.Bind(new IPEndPoint(ip, Group.Port));
            ssdp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local);
            ssdp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 2);
            ssdp.JoinMulticastGroup(Group.Address, ip);
            message = "";
            Announce(true);
            ssdp.BeginReceive(Receive, ssdp);
            listener.BeginAcceptTcpClient(Accept, listener);
            nextAlive = DateTime.UtcNow.AddSeconds(2);
            timer.Change(1000, 1000);
        } catch (Exception error) {
            Stop();
            message = error is SocketException ? "无法开启视频投放，请检查网络或 7191、1900 端口是否被占用。" : "启动失败，请检查设备名称和家庭网络。";
        }
    }
    void Stop()
    {
        timer.Change(Timeout.Infinite, Timeout.Infinite);
        if (ssdp != null) {
            Announce(false); ssdp.Close(); ssdp = null;
        }
        if (listener != null) { listener.Stop(); listener = null; }
        foreach (var client in clients) client.Close();
        clients.Clear(); subscriptions.Clear();
        pending = null; Release(true);
        recentSearch = false; lastSearch = lastRefresh = DateTime.MinValue;
        name = address = message = "";
    }
    public void Dispose()
    {
        lock (gate) {
            if (disposed) return;
            disposed = true; Stop(); timer.Dispose();
            if (web != null) { web.WebResourceRequested -= ServeMedia; web = null; }
        }
    }
    void Tick(object unused)
    {
        lock (gate) {
            if (listener == null) return;
            DateTime now = DateTime.UtcNow;
            if (recentSearch && now >= lastSearch.AddSeconds(30)) { recentSearch = false; Update(); }
            if (now >= nextAlive) {
                try { Announce(true); nextAlive = now.AddMinutes(3); }
                catch (SocketException) { NetworkLost(); return; }
            }
            subscriptions.RemoveAll(sub => sub.Expires <= now);
            if (pending != null && pending.Expires <= now) {
                pending = null; Update(); NotifyChanges();
            }
            if (current != null && !current.Opened && current.Expires <= now) {
                Release(false); Update(); NotifyChanges();
            }
        }
    }
    bool OnLan(IPAddress ip)
    {
        byte[] bytes = ip.GetAddressBytes();
        if (bytes.Length != 4) return false;
        for (int i = 0; i < 4; i++) if ((bytes[i] & mask[i]) != (local[i] & mask[i])) return false;
        return true;
    }
    static string Usn(string target) { return target == Udn ? Udn : Udn + "::" + target; }
    string Location { get { return "CACHE-CONTROL: max-age=600\r\nLOCATION: " + origin + "device.xml\r\nSERVER: " + Server + "\r\n"; } }
    void Send(string packet, IPEndPoint to)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(packet);
        ssdp.Send(bytes, bytes.Length, to);
    }
    void Announce(bool alive)
    {
        try {
            foreach (var target in Targets) Send("NOTIFY * HTTP/1.1\r\nHOST: " + Group + "\r\n" + (alive ? Location : "") +
                "NT: " + target + "\r\nNTS: ssdp:" + (alive ? "alive" : "byebye") + "\r\nUSN: " + Usn(target) + "\r\n\r\n", Group);
        } catch (SocketException) { if (alive) throw; }
    }
    static string Header(string[] lines, string key)
    {
        foreach (var line in lines) if (line.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase)) return line.Substring(key.Length + 1).Trim();
        return "";
    }
    void Receive(IAsyncResult result)
    {
        var socket = (UdpClient)result.AsyncState;
        var peer = new IPEndPoint(IPAddress.Any, 0);
        try {
            byte[] bytes = socket.EndReceive(result, ref peer);
            lock (gate) {
                if (ssdp != socket || !OnLan(peer.Address) || bytes.Length > 8192) return;
                var lines = Encoding.ASCII.GetString(bytes).Split('\n');
                if (!lines[0].Trim().Equals("M-SEARCH * HTTP/1.1", StringComparison.OrdinalIgnoreCase) ||
                    !Header(lines, "MAN").Trim('"').Equals("ssdp:discover", StringComparison.OrdinalIgnoreCase)) return;
                string st = Header(lines, "ST");
                foreach (string target in Targets) {
                    if (!st.Equals("ssdp:all", StringComparison.OrdinalIgnoreCase) && !st.Equals(target, StringComparison.OrdinalIgnoreCase)) continue;
                    Send("HTTP/1.1 200 OK\r\n" + Location + "DATE: " + DateTime.UtcNow.ToString("R") + "\r\nEXT:\r\nST: " + target +
                        "\r\nUSN: " + Usn(target) + "\r\n\r\n", peer);
                    lastSearch = DateTime.UtcNow;
                    if (!recentSearch) { recentSearch = true; Update(); }
                }
            }
        } catch (SocketException) { }
        catch (ObjectDisposedException) { }
        finally {
            lock (gate) if (ssdp == socket) {
                try { socket.BeginReceive(Receive, socket); }
                catch (SocketException) { NetworkLost(); }
            }
        }
    }
    void NetworkLost()
    {
        Stop(); message = "家庭网络已断开，请检查网线或 Wi-Fi 后重试。"; Update();
    }

    // A sender often hosts a local file over plain HTTP. WebView2 blocks that
    // request from our HTTPS origin. Map just the approved file, never an input
    // URL, and forward only one byte range. No cookies, proxy or redirection.
    internal void Attach(CoreWebView2 browser)
    {
        web = browser;
        web.AddWebResourceRequestedFilter(MediaHost + "*", CoreWebView2WebResourceContext.All);
        web.WebResourceRequested += ServeMedia;
    }
    static void SetRange(HttpWebRequest req, string range)
    {
        if (range == "") return;
        var parts = Regex.Match(range, @"^bytes=(\d*)-(\d*)$");
        if (!parts.Success) throw new ArgumentException();
        if (parts.Groups[1].Length == 0) req.AddRange(-Int64.Parse(parts.Groups[2].Value));
        else if (parts.Groups[2].Length == 0) req.AddRange(Int64.Parse(parts.Groups[1].Value));
        else req.AddRange(Int64.Parse(parts.Groups[1].Value), Int64.Parse(parts.Groups[2].Value));
    }
    async void ServeMedia(object sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        var input = args.Request;
        if (!input.Uri.StartsWith(MediaHost, StringComparison.Ordinal)) return;
        var wait = args.GetDeferral();
        HttpWebRequest req = null;
        HttpWebResponse res = null;
        bool handedOff = false;
        try {
            lock (gate) {
                if (current == null || !current.Opened || !current.Relay || current.PlayerUrl != input.Uri ||
                    (input.Method != "GET" && input.Method != "HEAD") || requests.Count >= 8) throw new InvalidOperationException();
                req = (HttpWebRequest)WebRequest.Create(current.Url);
                req.Proxy = null; req.AllowAutoRedirect = false; req.KeepAlive = false;
                req.Timeout = 8000; req.ReadWriteTimeout = 15000; req.Method = input.Method;
                if (input.Headers.Contains("Range")) SetRange(req, input.Headers.GetHeader("Range"));
                requests.Add(req);
            }
            res = await Task.Run(() => (HttpWebResponse)req.GetResponse());
            if (disposed) return;
            lock (gate) if (!requests.Contains(req)) throw new InvalidOperationException();
            int status = (int)res.StatusCode;
            if (status != 200 && status != 206) throw new InvalidOperationException();
            string mime = res.ContentType.Split(';')[0].Trim().ToLowerInvariant();
            if (mime == "" || mime == "application/octet-stream") mime = "video/mp4";
            if (!Regex.IsMatch(mime, @"^(audio|video)/[a-z0-9.+-]+$")) throw new InvalidOperationException();
            string headers = "Content-Type: " + mime + "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n";
            if (res.ContentLength >= 0) headers += "Content-Length: " + res.ContentLength + "\r\n";
            if (status == 206 || res.Headers["Accept-Ranges"] == "bytes") headers += "Accept-Ranges: bytes\r\n";
            if (status == 206) {
                string contentRange = res.Headers["Content-Range"] ?? "";
                if (!Regex.IsMatch(contentRange, @"^bytes \d+-\d+/(\d+|\*)$")) throw new InvalidOperationException();
                headers += "Content-Range: " + contentRange + "\r\n";
            }
            var body = input.Method == "HEAD" ? null : new RelayStream(res, () => { lock (gate) requests.Remove(req); });
            args.Response = web.Environment.CreateWebResourceResponse(body, status, status == 206 ? "Partial Content" : "OK", headers);
            handedOff = body != null;
        } catch (Exception error) {
            var fault = error as WebException;
            if (fault != null && fault.Response != null) fault.Response.Close();
            if (!disposed) args.Response = web.Environment.CreateWebResourceResponse(null, 502, "Bad Gateway", "");
        } finally {
            if (!handedOff) {
                if (res != null) res.Close();
                lock (gate) requests.Remove(req);
            }
            if (!disposed) wait.Complete();
        }
    }
    sealed class RelayStream : Stream
    {
        readonly HttpWebResponse response;
        readonly Stream body;
        readonly long length;
        Action done;
        long position;
        public RelayStream(HttpWebResponse response, Action done)
        {
            this.response = response; this.done = done; length = response.ContentLength; body = response.GetResponseStream();
        }
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { return length; } }
        public override long Position { get { return position; } set { throw new NotSupportedException(); } }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (done == null || count == 0) return 0;
            int n;
            try { n = body.Read(buffer, offset, count); }
            catch (IOException) { n = 0; }
            catch (ObjectDisposedException) { n = 0; }
            position += n;
            if (n == 0 || position == Length) Dispose();
            return n;
        }
        protected override void Dispose(bool disposing)
        {
            var finish = Interlocked.Exchange(ref done, null);
            if (finish != null) { response.Close(); finish(); }
            base.Dispose(disposing);
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long length) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
    }

    void Accept(IAsyncResult result)
    {
        var server = (TcpListener)result.AsyncState;
        TcpClient client = null;
        string peer;
        lock (gate) {
            if (server != listener) return;
            try {
                client = server.EndAcceptTcpClient(result);
                server.BeginAcceptTcpClient(Accept, server);
            } catch (SocketException) {
                if (client != null) client.Close();
                NetworkLost(); return;
            }
            try {
                var ip = ((IPEndPoint)client.Client.RemoteEndPoint).Address;
                if (clients.Count >= 24 || !OnLan(ip)) { client.Close(); return; }
                clients.Add(client); peer = ip.ToString();
            } catch (SocketException) { client.Close(); return; }
        }
        using (client) {
            try {
                client.ReceiveTimeout = client.SendTimeout = 5000;
                HandleHttp(client.GetStream(), server, peer);
            } catch (IOException) { }
            catch (SocketException) { }
            catch (InvalidOperationException) { }
            catch (ArgumentException) { }
            finally { lock (gate) clients.Remove(client); }
        }
    }
    static void Respond(NetworkStream stream, string status, string body = "", string extra = "", bool head = false)
    {
        byte[] bytes = Utf8.GetBytes(body);
        byte[] headers = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nServer: " + Server +
            "\r\nContent-Type: text/xml; charset=\"utf-8\"\r\nConnection: close\r\nContent-Length: " + bytes.Length + "\r\n" + extra + "\r\n");
        stream.Write(headers, 0, headers.Length);
        if (!head && bytes.Length > 0) stream.Write(bytes, 0, bytes.Length);
    }
    void HandleHttp(NetworkStream stream, TcpListener server, string peer)
    {
        var request = new byte[16384];
        DateTime deadline = DateTime.UtcNow.AddSeconds(8);
        int count = 0, end = -1;
        while (end < 0 && count < request.Length && DateTime.UtcNow < deadline) {
            int read = stream.Read(request, count, request.Length - count);
            if (read == 0) return;
            int from = Math.Max(3, count);
            count += read;
            for (int i = from; i < count; ++i) {
                if (request[i] == 10 && request[i - 1] == 13 && request[i - 2] == 10 && request[i - 3] == 13) { end = i + 1; break; }
            }
        }
        if (end < 0) { Respond(stream, "400 Bad Request"); return; }
        string[] headers = Encoding.ASCII.GetString(request, 0, end).Split('\n');
        var first = headers[0].Trim().Split(' ');
        if (first.Length != 3 || Header(headers, "Transfer-Encoding") != "" || Header(headers, "Origin") != "") {
            Respond(stream, "400 Bad Request"); return;
        }
        string method = first[0], path = first[1];
        if (method == "GET" || method == "HEAD") {
            string doc = path == "/device.xml" ? description : null;
            foreach (var entry in Schemas) if (path == "/" + entry.Key + ".xml") doc = entry.Value;
            Respond(stream, doc == null ? "404 Not Found" : "200 OK", doc ?? "", "", method == "HEAD"); return;
        }
        string service = Services.FirstOrDefault(s => path == "/" + s + (method == "POST" ? "/control" : "/event"));
        if (service == null) { Respond(stream, "404 Not Found"); return; }
        if (method == "SUBSCRIBE" || method == "UNSUBSCRIBE") {
            Subscription sub;
            lock (gate) {
                if (listener != server) return;
                sub = Subscribe(method, service, headers, peer);
            }
            if (sub == null) { Respond(stream, "412 Precondition Failed"); return; }
            Respond(stream, "200 OK", "", method == "SUBSCRIBE" ? "SID: " + sub.Sid + "\r\nTIMEOUT: Second-300\r\n" : "");
            lock (gate) {
                if (listener == server && !sub.Ready) { sub.Ready = true; NotifyChanges(); }
            }
            return;
        }
        if (method != "POST") { Respond(stream, "405 Method Not Allowed"); return; }
        int length;
        if (!Int32.TryParse(Header(headers, "Content-Length"), out length) || length <= 0 || length > 256 * 1024) {
            Respond(stream, "400 Bad Request"); return;
        }
        if (Header(headers, "Expect").Equals("100-continue", StringComparison.OrdinalIgnoreCase)) {
            var ack = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
            stream.Write(ack, 0, ack.Length);
        }
        byte[] payload = new byte[length];
        int offset = Math.Min(length, count - end);
        Buffer.BlockCopy(request, end, payload, 0, offset);
        while (offset < length) {
            if (DateTime.UtcNow > deadline) return;
            int n = stream.Read(payload, offset, length - offset);
            if (n == 0) return;
            offset += n;
        }
        try {
            var envelope = Parse(Utf8.GetString(payload));
            var body = envelope.Element(Soap + "Body");
            var action = body == null ? null : body.Elements().FirstOrDefault();
            string header = Header(headers, "SOAPACTION").Trim('"');
            if (envelope.Name != Soap + "Envelope" || action == null || action.Name.NamespaceName != ServiceType(service) ||
                header != ServiceType(service) + "#" + action.Name.LocalName) throw new Fault(401, "Invalid Action");
            XElement response;
            lock (gate) {
                if (listener != server) return;
                response = Control(service, action, peer);
            }
            Respond(stream, "200 OK", Envelope(response), "EXT:\r\n");
        } catch (Fault fault) { fault.Send(stream); }
        catch (XmlException) { Respond(stream, "400 Bad Request"); }
        catch (DecoderFallbackException) { Respond(stream, "400 Bad Request"); }
    }
    static XElement Parse(string input)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 262144 };
        using (var reader = XmlReader.Create(new StringReader(input.TrimStart('\uFEFF')), settings)) return XElement.Load(reader);
    }
    static string Envelope(XElement content)
    {
        return Xml(new XElement(Soap + "Envelope", new XAttribute(XNamespace.Xmlns + "s", Soap),
            new XAttribute(Soap + "encodingStyle", "http://schemas.xmlsoap.org/soap/encoding/"), new XElement(Soap + "Body", content)));
    }
    sealed class Fault : Exception
    {
        readonly int code;
        public Fault(int code, string message) : base(message) { this.code = code; }
        public void Send(NetworkStream stream)
        {
            XNamespace ns = "urn:schemas-upnp-org:control-1-0";
            Respond(stream, "500 Internal Server Error", Envelope(new XElement(Soap + "Fault",
                new XElement("faultcode", "s:Client"), new XElement("faultstring", "UPnPError"),
                new XElement("detail", new XElement(ns + "UPnPError", new XElement(ns + "errorCode", code),
                    new XElement(ns + "errorDescription", Message))))));
        }
    }
    static string Arg(XElement action, string key)
    {
        var value = action.Elements().FirstOrDefault(x => x.Name.LocalName == key);
        return value == null ? "" : value.Value.Trim();
    }
    static string Time(double seconds)
    {
        int t = (int)Math.Max(0, Math.Min(Int32.MaxValue, seconds));
        return String.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}", t / 3600, t / 60 % 60, t % 60);
    }
    static double SeekTime(string target)
    {
        string[] parts = target.Split(':');
        int h, m; double s;
        if (parts.Length != 3 || !Int32.TryParse(parts[0], out h) || h < 0 || h > 9999 ||
            !Int32.TryParse(parts[1], out m) || m < 0 || m > 59 ||
            !Double.TryParse(parts[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out s) || !(s >= 0 && s < 60))
            throw new Fault(711, "Illegal seek target");
        return h * 3600 + m * 60 + s;
    }
    static Media Source(XElement action, string peer)
    {
        string url = Arg(action, "CurrentURI");
        Uri uri;
        if (url.Length > 8192 || url.Contains('\\') || url.Any(Char.IsControl) || !Uri.TryCreate(url, UriKind.Absolute, out uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.UserInfo.Length > 0 || uri.IsLoopback ||
            uri.Host.Length == 0 || uri.Port < 1 || uri.Host == "0.0.0.0" || uri.Host == "[::]") throw new Fault(714, "Illegal MIME-type");
        string metadata = Arg(action, "CurrentURIMetaData"), title = "";
        if (metadata.Length > 0 && metadata.Length <= 65536) {
            try {
                var node = Parse(metadata).Descendants().FirstOrDefault(n => n.Name.LocalName == "title");
                if (node != null && node.Value.Length <= 160) title = node.Value.Trim();
            } catch (XmlException) { metadata = ""; }
        } else metadata = "";
        return new Media { Peer = peer, Host = uri.Authority, Title = title == "" ? "视频投放 · " + uri.Host : title,
            Relay = uri.Scheme == "http" && uri.HostNameType == UriHostNameType.IPv4 && uri.Host == peer &&
                !uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase),
            Url = uri.AbsoluteUri, Metadata = metadata };
    }
    Media ForPeer(string peer)
    {
        if (pending != null && pending.Peer == peer) return pending;
        return current != null && current.Peer == peer ? current : null;
    }
    static XElement Reply(XElement action, params object[] values)
    {
        var result = new XElement(action.Name.Namespace + (action.Name.LocalName + "Response"), new XAttribute(XNamespace.Xmlns + "u", action.Name.Namespace));
        for (int i = 0; i < values.Length; i += 2) result.Add(new XElement((string)values[i], values[i + 1]));
        return result;
    }
    XElement Control(string service, XElement action, string peer)
    {
        string command = action.Name.LocalName;
        if (service == CM) {
            switch (command) {
                case "GetProtocolInfo": return Reply(action, "Source", "", "Sink", Sink);
                case "GetCurrentConnectionIDs": return Reply(action, "ConnectionIDs", "0");
                case "GetCurrentConnectionInfo":
                    if (Arg(action, "ConnectionID") != "0") throw new Fault(706, "Invalid connection reference");
                    return Reply(action, "RcsID", 0, "AVTransportID", 0, "ProtocolInfo", "http-get:*:*:*", "PeerConnectionManager", "",
                        "PeerConnectionID", -1, "Direction", "Input", "Status", "OK");
                default: throw new Fault(401, "Invalid Action");
            }
        }
        string instance = Arg(action, "InstanceID");
        if (instance != "" && instance != "0") throw new Fault(service == AV ? 718 : 702, "Invalid InstanceID");
        Media item = ForPeer(peer);
        if (service == RC) {
            string channel = Arg(action, "Channel");
            if (channel != "" && channel != "Master") throw new Fault(402, "Invalid Args");
            if (command == "GetVolume") return Reply(action, "CurrentVolume", volume);
            if (command == "GetMute") return Reply(action, "CurrentMute", muted ? 1 : 0);
            if (item == null || item != current || !current.Opened) throw new Fault(501, "Action Failed");
            if (command == "SetVolume") {
                int value;
                if (!Int32.TryParse(Arg(action, "DesiredVolume"), out value) || value < 0 || value > 100) throw new Fault(601, "Argument Value Out of Range");
                muted = value == 0;
                volume = value;
                if (!muted) lastAudible = value;
            } else if (command == "SetMute") {
                string value = Arg(action, "DesiredMute").ToLowerInvariant();
                if (value == "true" || value == "1" || value == "yes") muted = true;
                else if (value == "false" || value == "0" || value == "no") muted = false;
                else throw new Fault(402, "Invalid Args");
                if (!muted && volume == 0) volume = lastAudible;
            } else throw new Fault(401, "Invalid Action");
            Command("volume", muted ? 0 : volume);
            NotifyChanges(); return Reply(action);
        }
        string duration = Time(item == null ? 0 : item.Duration), time = Time(item == null ? 0 : item.Position);
        string url = item == null ? "" : item.Url, metadata = item == null ? "" : item.Metadata;
        switch (command) {
            case "GetTransportInfo": return Reply(action, "CurrentTransportState", item == null ? "NO_MEDIA_PRESENT" : item.State,
                "CurrentTransportStatus", item != null && item.Failed ? "ERROR_OCCURRED" : "OK", "CurrentSpeed", "1");
            case "GetPositionInfo": return Reply(action, "Track", item == null ? 0 : 1, "TrackDuration", duration,
                "TrackMetaData", metadata, "TrackURI", url, "RelTime", time, "AbsTime", time, "RelCount", 2147483647, "AbsCount", 2147483647);
            case "GetMediaInfo": return Reply(action, "NrTracks", item == null ? 0 : 1, "MediaDuration", duration, "CurrentURI", url,
                "CurrentURIMetaData", metadata, "NextURI", "", "NextURIMetaData", "", "PlayMedium", item == null ? "NONE" : "NETWORK",
                "RecordMedium", "NOT_IMPLEMENTED", "WriteStatus", "NOT_IMPLEMENTED");
            case "GetCurrentTransportActions": return Reply(action, "Actions", item == null ? "" : Actions);
            case "GetTransportSettings": return Reply(action, "PlayMode", "NORMAL", "RecQualityMode", "NOT_IMPLEMENTED");
            case "GetDeviceCapabilities": return Reply(action, "PlayMedia", "NETWORK", "RecMedia", "NOT_IMPLEMENTED", "RecQualityModes", "NOT_IMPLEMENTED");
            case "SetAVTransportURI":
                Media source = Source(action, peer);
                if (item != null && item.Url == source.Url) return Reply(action);
                if (pending != null || (current != null && current.Peer != peer)) throw new Fault(705, "Transport is locked");
                pending = source; Update(); break;
            case "Stop":
                if (item == null) return Reply(action);
                if (item == pending) pending = null;
                else Release(true);
                Update(); break;
            case "Seek": case "Play": case "Pause":
                if (item == null) throw new Fault(701, "Transition not available");
                if (command == "Seek") {
                    string unit = Arg(action, "Unit");
                    if (unit != "REL_TIME" && unit != "ABS_TIME") throw new Fault(710, "Seek mode not supported");
                    double seconds = SeekTime(Arg(action, "Target"));
                    item.Position = item.Duration > 0 ? Math.Min(item.Duration, seconds) : seconds;
                    if (item.Opened) Command("seek", item.Position);
                } else if (command == "Pause") {
                    item.Playing = false;
                    if (item.Opened) Command("pause");
                } else {
                    string speed = Arg(action, "Speed");
                    if (speed != "" && speed != "1") throw new Fault(717, "Play speed not supported");
                    if (item.Ended || item.Failed) { item.Position = 0; item.Ended = item.Failed = item.Opened = false; }
                    item.Playing = true;
                    if (item.Opened) Command("resume");
                    else if (item == current) { Open(); Update(); }
                }
                break;
            default: throw new Fault(401, "Invalid Action");
        }
        NotifyChanges();
        return Reply(action);
    }

    // GENA subscriptions are scoped to the requesting address. Send only the
    // latest state per listener, never concurrent or redirected callbacks.
    sealed class Subscription
    {
        public string Sid = "uuid:" + Guid.NewGuid(), Service, Peer, Last, Queued;
        public DateTime Expires;
        public Uri Callback;
        public uint Sequence;
        public bool Ready, Sending;
    }
    Subscription Subscribe(string method, string service, string[] headers, string peer)
    {
        string sid = Header(headers, "SID"), callback = Header(headers, "CALLBACK"), type = Header(headers, "NT");
        Subscription sub;
        if (sid != "") {
            sub = subscriptions.Find(s => s.Sid == sid && s.Peer == peer && s.Service == service);
            if (sub == null || callback != "" || type != "") return null;
            if (method == "UNSUBSCRIBE") subscriptions.Remove(sub);
        } else {
            Uri url;
            if (method != "SUBSCRIBE" || type != "upnp:event" || subscriptions.Count >= 24 || callback.Length > 2048 ||
                !callback.StartsWith("<") || !callback.EndsWith(">") || !Uri.TryCreate(callback.Substring(1, callback.Length - 2), UriKind.Absolute, out url) ||
                url.Scheme != "http" || url.HostNameType != UriHostNameType.IPv4 || url.Host != peer || url.Port < 1024 ||
                url.UserInfo != "" || url.Fragment != "") return null;
            sub = new Subscription { Service = service, Peer = peer, Callback = url };
            subscriptions.Add(sub);
        }
        sub.Expires = DateTime.UtcNow.AddMinutes(5);
        return sub;
    }
    static XElement Property(string name, string value)
    {
        return new XElement(Event + "property", new XElement(name, value));
    }
    XElement Changes(string service, Media item)
    {
        XNamespace ns = "urn:schemas-upnp-org:metadata-1-0/" + (service == AV ? "AVT" : "RCS") + "/";
        var state = new XElement(ns + "InstanceID", new XAttribute("val", 0));
        Action<string, object> add = (key, value) => state.Add(new XElement(ns + key, new XAttribute("val", value),
            service == RC ? new XAttribute("channel", "Master") : null));
        if (service == RC) {
            add("Mute", muted ? 1 : 0); add("Volume", volume);
        } else {
            add("TransportState", item == null ? "NO_MEDIA_PRESENT" : item.State);
            add("TransportStatus", item != null && item.Failed ? "ERROR_OCCURRED" : "OK");
            add("TransportPlaySpeed", 1); add("CurrentPlayMode", "NORMAL");
            add("CurrentTransportActions", item == null ? "" : Actions);
            add("NumberOfTracks", item == null ? 0 : 1); add("CurrentTrack", item == null ? 0 : 1);
            add("CurrentTrackDuration", Time(item == null ? 0 : item.Duration));
            add("CurrentMediaDuration", Time(item == null ? 0 : item.Duration));
            add("AVTransportURI", item == null ? "" : item.Url);
            add("CurrentTrackURI", item == null ? "" : item.Url);
        }
        return Property("LastChange", new XElement(ns + "Event", state).ToString(SaveOptions.DisableFormatting));
    }
    void NotifyChanges()
    {
        foreach (var sub in subscriptions) {
            if (!sub.Ready) continue;
            var properties = new XElement(Event + "propertyset", new XAttribute(XNamespace.Xmlns + "e", Event));
            if (sub.Service == CM) properties.Add(Property("SourceProtocolInfo", ""), Property("SinkProtocolInfo", Sink), Property("CurrentConnectionIDs", "0"));
            else properties.Add(Changes(sub.Service, ForPeer(sub.Peer)));
            string body = Xml(properties);
            if (body == sub.Last) continue;
            sub.Last = sub.Queued = body;
            if (sub.Sending) continue;
            sub.Sending = true;
            ThreadPool.QueueUserWorkItem(Deliver, sub);
        }
    }
    void Deliver(object state)
    {
        var sub = (Subscription)state;
        for (;;) {
            string message; uint sequence;
            lock (gate) {
                if (!subscriptions.Contains(sub)) return;
                message = sub.Queued;
                if (message == null) { sub.Sending = false; return; }
                sub.Queued = null;
                sequence = sub.Sequence++;
                if (sub.Sequence == 0) sub.Sequence = 1;
            }
            try {
                var req = (HttpWebRequest)WebRequest.Create(sub.Callback);
                req.Proxy = null; req.AllowAutoRedirect = false; req.KeepAlive = false;
                req.Method = "NOTIFY"; req.ContentType = "text/xml; charset=\"utf-8\"";
                req.Timeout = req.ReadWriteTimeout = 2500;
                req.Headers.Add("NT", "upnp:event"); req.Headers.Add("NTS", "upnp:propchange");
                req.Headers.Add("SID", sub.Sid); req.Headers.Add("SEQ", sequence.ToString(CultureInfo.InvariantCulture));
                byte[] data = Utf8.GetBytes(message);
                req.ContentLength = data.Length;
                using (var stream = req.GetRequestStream()) stream.Write(data, 0, data.Length);
                using (req.GetResponse()) { }
            } catch (WebException e) {
                if (e.Response != null) e.Response.Close();
                lock (gate) subscriptions.Remove(sub);
                return;
            } catch (IOException) {
                lock (gate) subscriptions.Remove(sub);
                return;
            }
        }
    }
}
