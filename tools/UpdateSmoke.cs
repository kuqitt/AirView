// A tiny stand-in for the WebView host. It uses the production client, transport
// and installer, but only inside the test installation created by check-updates.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("AirView 悦投")]
[assembly: AssemblyProduct("AirView 悦投")]
class UpdateSmoke
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static UpdateClient client;
    static System.Collections.IDictionary snapshot;
    static bool restart;
    static string origin;

    static void Wait(Func<bool> done, string label) {
        var watch = Stopwatch.StartNew();
        while (!done()) {
            Application.DoEvents();
            if (watch.ElapsedMilliseconds > 15000) throw new Exception(label + ": " + Json.Serialize(snapshot));
            Thread.Sleep(10);
        }
    }
    static void Send(string action, string result, string route = "") {
        client.Handle(Json.Serialize(new { action, source = origin + route + "/latest.json", auto = false }));
        Wait(() => (string)snapshot["state"] == result, action + " -> " + result);
    }
    static void Select(string path) { Send("configure", "idle", path); }

    // Exercise both anonymous GitHub routes without needing a live public release.
    static void CheckFeed() {
        const string releases = "https://github.com/kuqitt/AirView/releases/";
        var manifest = UpdateTransport.Target("", null);
        if (manifest.AbsoluteUri != releases + "latest/download/latest.json") throw new Exception("Missing public update feed");
        using (var output = new MemoryStream()) {
            UpdateTransport.Fetch(origin + "/test/latest.json", null, output, null, CancellationToken.None);
            var release = UpdateRelease.Parse(output.ToArray());
            if (UpdateTransport.Target("", release).AbsoluteUri != releases + "download/v" + release.Version + "/" + release.FileName)
                throw new Exception("Package not pinned to signed release");
        }
        string asset = "https://release-assets.githubusercontent.com/test?signature=" + new string('a', 2500);
        if (UpdateTransport.Redirect(manifest, asset, true).AbsoluteUri != asset) throw new Exception("Invalid GitHub asset redirect");
        foreach (string target in new[] { "https://github.com.example.org/download", "https://github.com:8443/", origin }) {
            try { UpdateTransport.Redirect(manifest, target, true); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Unexpected official redirect to " + target);
        }
        if (UpdateTransport.Redirect(manifest, "https://example.org/download", false).Host != "example.org")
            throw new Exception("Invalid mirror redirect");
        try { UpdateTransport.Redirect(manifest, origin, false); }
        catch (InvalidDataException) { return; }
        throw new Exception("Allowed HTTPS downgrade");
    }

    [STAThread] static int Main(string[] args) {
        string root = Application.StartupPath;
        if (args.Length == 1 && args[0] == "--receive") {
            string name = Environment.GetEnvironmentVariable("AIRVIEW_UPDATE_READY");
            if (!String.IsNullOrEmpty(name) && File.Exists(Path.Combine(root, "reject-launch"))) return 5;
            if (!String.IsNullOrEmpty(name)) using (var signal = EventWaitHandle.OpenExisting(name)) signal.Set();
            File.WriteAllText(Path.Combine(root, "started"), typeof(UpdateSmoke).Assembly.GetName().Version.ToString(3));
            return 0;
        }
        origin = args[0];
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        try {
            CheckFeed();
            using (client = new UpdateClient(Path.Combine(root, "updates"), false,
                raw => {
                    var ev = Json.Deserialize<System.Collections.Generic.Dictionary<string,object>>(raw);
                    if ((string)ev["type"] == "update") snapshot = (System.Collections.IDictionary)ev["value"];
                },
                () => true, () => restart = true)) {
                Select("/current"); Send("sync", "idle"); Send("check", "current");
                Select("/offline"); Send("check", "error");
                Select("/invalid"); Send("check", "error");
                Select("/test"); Send("check", "available");
                Send("download", "downloading");
                Wait(() => Convert.ToInt64(snapshot["received"]) > 0, "first progress");
                Send("cancel", "available");
                Send("download", "error");
                if ((string)snapshot["retry"] != "download") throw new Exception("missing retry");
                Send("download", "ready");
                Send("install", "installing");
                Wait(() => restart, "install preparation");
            }
            return 0;
        } catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
