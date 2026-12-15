using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

class UsbTest
{
    sealed class Entry { public string name {get;set;} public string status {get;set;} }
    sealed class Status {
        public string state {get;set;}
        public bool installed {get;set;}
        public Entry[] devices {get;set;}
        public string message {get;set;}
    }
    sealed class Envelope { public string type {get;set;} public Status value {get;set;} }

    static readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
    static readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
    static volatile string list = "", version = "0029";
    static volatile bool selected, wrongDevice, stopped;
    static int scans;
    static Status status;
    static bool leaked;
    const string sample = "USB_TEST device model:Pixel_8 transport_id:4\n";
    const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;

    static void Check(bool valid, string expectation)
    {
        if (!valid) throw new Exception(expectation + (status == null ? "" : ": " + status.message));
    }

    static void Serve()
    {
        while (!stopped) {
            try {
                using (var client = listener.AcceptTcpClient())
                using (var stream = client.GetStream())
                using (var reader = new BinaryReader(stream)) {
                    client.ReceiveTimeout = 2000;
                    string head = Encoding.ASCII.GetString(reader.ReadBytes(4));
                    if (head.Length == 0) continue;
                    string command = Encoding.ASCII.GetString(reader.ReadBytes(Convert.ToInt32(head, 16)));
                    string result = "", code = "OKAY";
                    if (command == "host:version") result = version;
                    else if (command == "host:devices-l") { ++scans; result = list; }
                    else {
                        // Deny all device operations. The real scrcpy should
                        // reach only the exact USB device selected by the user.
                        if (command.Contains("USB_TEST")) selected = true;
                        else if (command.Contains("OTHER_TEST") || command == "host:kill") wrongDevice = true;
                        code = "FAIL";
                        result = "device offline";
                    }
                    byte[] bytes = Encoding.ASCII.GetBytes(code + result.Length.ToString("X4") + result);
                    stream.Write(bytes, 0, bytes.Length);
                }
            } catch (SocketException) { if (!stopped) throw; }
            catch (IOException) { if (!stopped) throw; }
        }
    }

    static void Receive(string text)
    {
        leaked |= text.Contains("_TEST") || text.Contains("transport_id") || text.Contains("5555");
        var reply = serializer.Deserialize<Envelope>(text);
        Check(reply.type == "usb", "Wrong message type");
        status = reply.value;
    }

    static void Set(UsbMirror usb, string key, object value)
    {
        typeof(UsbMirror).GetField(key, Instance).SetValue(usb, value);
    }

    static void Call(UsbMirror usb, string action, string expected, object index = null)
    {
        usb.Handle(serializer.Serialize(new { action, index }));
        var watch = Stopwatch.StartNew();
        while (status != null && (status.state == "installing" || status.state == "scanning" || status.state == "starting")) {
            Check(watch.ElapsedMilliseconds < 45000, "Unexpected timeout: " + action);
            Check(usb.Active, "Active operation did not block an update");
            Thread.Sleep(15);
            Application.DoEvents();
        }
        Check(status != null && status.state == expected, "Unexpected state after " + action);
        Check(!usb.Active, "Idle operation still blocked an update");
        Check(!leaked, "Private data in UI");
    }

    static void Run(UsbMirror usb, string archive)
    {
        string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test mirror");
        Set(usb, "adbPort", ((IPEndPoint)listener.LocalEndpoint).Port);
        Set(usb, "directory", folder);
        Set(usb, "installed", false);
        Set(usb, "state", "missing");
        Call(usb, "sync", "missing");
        if (archive == null) Call(usb, "install", "idle");
        else {
            Directory.CreateDirectory(folder);
            using (var stream = File.OpenRead(archive))
                typeof(UsbMirror).GetMethod("Extract", BindingFlags.NonPublic | BindingFlags.Static)
                    .Invoke(null, new object[] {stream, folder});
            Set(usb, "installed", true);
        }
        Check(scans == 0, "Install or sync probed a phone");
        Call(usb, "refresh", "idle");
        Check(status.installed && status.devices.Length == 0 && scans == 1, "Empty device scan");
        version = "0028";
        Call(usb, "refresh", "error");
        Check(scans == 1 && !wrongDevice, "Touched incompatible adb server");
        version = "0029";
        list = "192.0.2.1:5555 device model:Network\n[::1]:5555 device\nemulator-5554 device\n" +
            "adb-ID_TEST-01._adb-tls-connect._tcp device model:Wireless\n--foo device\n" +
            "A_TEST unauthorized transport_id:2\nB_TEST offline transport_id:3\n" + sample;
        Call(usb, "refresh", "idle");
        Check(status.devices.Length == 3 && status.devices[0].status == "unauthorized" &&
            status.devices[1].status == "offline" && status.devices[2].name == "Pixel 8", "Unexpected devices");
        usb.Handle("{\"action\":\"start\",\"index\":2}");
        Check(status.state == "starting" && usb.Active, "Did not enter starting state");
        usb.Handle("{\"action\":\"refresh\"}");
        Check(status.state == "starting", "An overlapping operation replaced the active request");
        Call(usb, "stop", "idle");
        Check(!selected && scans == 2, "Cancelled start reached the phone");
        foreach (object index in new object[] {-1, 0, 1, 3, "2", 2.5, null})
            Call(usb, "start", "error", index);
        Check(scans == 2, "Invalid or unauthorized request reached adb");
        list = sample.Replace("id:4", "id:7");
        Call(usb, "start", "error", 2);
        Check(!selected && scans == 3, "USB reconnect used stale authorization");
        list = "OTHER_TEST device model:Other transport_id:5\n" + sample;
        Call(usb, "refresh", "idle");
        Call(usb, "start", "error", 1);
        Check(selected && !wrongDevice, "The selected device was not used by scrcpy");
        File.AppendAllText(Path.Combine(folder, "scrcpy-server"), "invalid");
        Call(usb, "refresh", "error");
        Check(!status.installed, "Corrupt tools were accepted");
        if (archive == null) {
            Call(usb, "install", "idle");
            Call(usb, "refresh", "idle");
            Check(status.installed, "Repair did not restore the tools");
        }
    }

    [STAThread] static int Main(string[] args)
    {
        AppContext.SetSwitch("Switch.System.Net.DontEnableSystemDefaultTlsVersions", false);
        AppContext.SetSwitch("Switch.System.Net.DontEnableSchUseStrongCrypto", false);
        ServicePointManager.SecurityProtocol = SecurityProtocolType.SystemDefault;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        listener.Start();
        var server = Task.Run((Action)Serve);
        try {
            using (var owner = new Form())
            using (var usb = new UsbMirror(owner, Receive)) {
                var handle = owner.Handle;
                Exception failure = null;
                owner.BeginInvoke((Action)(() => {
                    try { Run(usb, args.Length == 0 ? null : args[0]); }
                    catch (Exception error) { failure = error; }
                    finally { Application.ExitThread(); }
                }));
                Application.Run();
                if (failure != null) throw failure;
            }
            Console.WriteLine("USB OK: official tools, isolated adb, filtering, authorization, reconnect, target selection, disconnect, integrity" +
                (args.Length == 0 ? ", download and repair." : "."));
            return 0;
        } catch (Exception e) {
            Console.Error.WriteLine(e.GetBaseException().Message);
            return 1;
        } finally {
            stopped = true;
            listener.Stop();
            server.Wait(3000);
        }
    }
}
