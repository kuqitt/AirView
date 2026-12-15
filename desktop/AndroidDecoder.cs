using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

// Only validated audio and video packets reach the local player. In particular
// the volume command belongs to this desktop, never to the remote socket.
internal sealed class AndroidDecoder : IDisposable
{
    readonly Process child = new Process();
    readonly TaskCompletionSource<bool> ready = new TaskCompletionSource<bool>();
    int volume = -1;
    internal static readonly string Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "receiver");
    internal static readonly string FileName = Path.Combine(Root, "AndroidPlayer.exe");

    internal Task<bool> Start(string profile, string mapping, Action<string> report)
    {
        var info = new ProcessStartInfo(FileName, mapping) {
            CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = profile,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        var env = info.EnvironmentVariables;
        env["PATH"] = Root + ";" + Environment.SystemDirectory + ";" + Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        env["GST_PLUGIN_SYSTEM_PATH_1_0"] = env["GST_PLUGIN_PATH_1_0"] = Path.Combine(Root, "plugins");
        env["GST_REGISTRY_1_0"] = Path.Combine(profile, "android-registry.bin");
        env["GST_REGISTRY_FORK"] = "no";
        env["GST_PLUGIN_SCANNER_1_0"] = Path.Combine(Root, "gst-plugin-scanner.exe");
        child.StartInfo = info;
        child.EnableRaisingEvents = true;
        child.Exited += (s, e) => { ready.TrySetResult(false); report("ERROR"); };
        child.OutputDataReceived += (s, e) => {
            switch (e.Data) {
                case "READY": ready.TrySetResult(true); break;
                case "VIDEO": case "AUDIO": case "SILENT": case "ERROR": report(e.Data); break;
            }
        };
        child.Start();
        child.BeginOutputReadLine(); child.BeginErrorReadLine();
        return ready.Task;
    }

    internal bool SetVolume(int level) { Interlocked.Exchange(ref volume, level); return true; }
    static void Read(Stream stream, byte[] bytes, int count)
    {
        for (int i = 0; i < count;) {
            int n = stream.Read(bytes, i, count - i);
            if (n == 0) throw new EndOfStreamException();
            i += n;
        }
    }

    internal void Receive(Stream input)
    {
        Stream output = child.StandardInput.BaseStream;
        byte[] header = new byte[5], body = new byte[65536];
        while (true) {
            Read(input, header, 5);
            int type = header[0], count = (header[1] << 24) | (header[2] << 16) | (header[3] << 8) | header[4];
            if (type == 4 && count == 0) return;
            if (type == 3 && count == 0) continue;
            if (count < 1 || count > (type == 1 ? 4 * 1024 * 1024 : type == 2 ? 65536 : 0)) throw new InvalidDataException();
            if (body.Length < count) body = new byte[count];
            Read(input, body, count);
            int level = Interlocked.Exchange(ref volume, -1);
            if (level >= 0) output.Write(new byte[] { 5, 0, 0, 0, 1, (byte)level }, 0, 6);
            output.Write(header, 0, 5); output.Write(body, 0, count); output.Flush();
        }
    }

    public void Dispose()
    {
        ready.TrySetResult(false);
        // A decoder blocked on a full pipe must not hold up the UI or app exit.
        try { if (!child.HasExited) child.Kill(); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        child.Dispose();
    }
}
