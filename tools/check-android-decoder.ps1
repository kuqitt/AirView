param([string]$Exe = (Join-Path $PSScriptRoot '..\dist\receiver\AndroidPlayer.exe'))

# Real codecs and the desktop frame reader, with no network, capture, or user media.
$ErrorActionPreference = 'Stop'
$path = (Resolve-Path -LiteralPath $Exe).Path
$reader = [IO.File]::ReadAllText((Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\desktop\MirrorFrames.cs')).Path)
$checks = @'
public sealed class AndroidDecoderCheck {
    // Synthetic I420 red portrait and blue landscape encoded with libx264
    // ultrafast/zerolatency (one IDR, no SEI); stereo 48 kHz silence via libav AAC.
    const string RedSps = "AAAAAWdCwAvcYV5OEAAAAwAQAAADAyjxQrg=";
    const string BlueSps = "AAAAAWdCwAvcKN+SEAAAAwAQAAADAyjxQrg=";
    const string Pps = "AAAAAWjOD8g=";
    const string RedIdr = "AAABZYiEOhGKAAIY8cAAQPY4AAh5ScnJycnXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXg==";
    const string BlueIdr = "AAABZYiEOhGKAAIxccAAQ8o4AAgFycnJycnJycnJ111111111111111111111111111111111111111111111111114=";
    const string Silence = "//FMgAG//CEQAAAAHA==";
    readonly System.Diagnostics.Process child = new System.Diagnostics.Process();
    readonly MirrorFrames frames = new MirrorFrames();
    System.IO.Stream pipe;

    void Expect(string expected) {
        var read = child.StandardOutput.ReadLineAsync();
        if (!read.Wait(10000)) throw new Exception("Timed out waiting for " + expected);
        if (read.Result != expected) throw new Exception("Expected " + expected + ", got " + (read.Result ?? "EOF"));
    }
    void Send(byte kind, params byte[] bytes) {
        int n = bytes.Length;
        pipe.WriteByte(kind);
        byte[] size = BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(n));
        pipe.Write(size, 0, 4);
        pipe.Write(bytes, 0, n);
        pipe.Flush();
    }
    void Picture(bool red, bool first) {
        Send(1, Convert.FromBase64String(red ? RedSps : BlueSps));
        Send(1, Convert.FromBase64String(Pps));
        Send(1, Convert.FromBase64String(red ? RedIdr : BlueIdr));
        if (first) Expect("VIDEO");
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!frames.Read()) {
            if (timeout.ElapsedMilliseconds > 3000) throw new Exception("No frame after orientation change");
            Thread.Sleep(10);
        }
        Bitmap image = frames.Image;
        var pixel = image.GetPixel(image.Width / 2, image.Height / 2);
        if (image.Width != (red ? 90 : 160) || image.Height != (red ? 160 : 90) ||
            (red ? pixel.R - pixel.B : pixel.B - pixel.R) < 180)
            throw new Exception("Incorrect BGRA pixels or dimensions: " + pixel + " at " + image.Size);
    }
    void Run(string path, string profile, string scenario) {
        var root = System.IO.Path.GetDirectoryName(path);
        var info = new System.Diagnostics.ProcessStartInfo(path, frames.Name) {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = profile,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        var env = info.EnvironmentVariables;
        env["PATH"] = root + ";" + Environment.SystemDirectory + ";" + Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        env["GST_PLUGIN_SYSTEM_PATH_1_0"] = env["GST_PLUGIN_PATH_1_0"] = System.IO.Path.Combine(root, "plugins");
        env["GST_REGISTRY_1_0"] = System.IO.Path.Combine(profile, "registry.bin");
        env["GST_REGISTRY_FORK"] = "no";
        env["GST_PLUGIN_SCANNER_1_0"] = System.IO.Path.Combine(root, "gst-plugin-scanner.exe");
        child.StartInfo = info;
        using (frames) using (child) {
            child.Start();
            try {
                child.BeginErrorReadLine();
                pipe = child.StandardInput.BaseStream;
                Expect("READY");
                bool invalid = false;
                switch (scenario) {
                    case "mirror":
                        Send(3);
                        Send(5, 0);
                        Picture(true, true);
                        for (int i=0; i<8; ++i) Send(2, Convert.FromBase64String(Silence));
                        Expect("AUDIO");
                        Picture(false, false);
                        Picture(true, false);
                        Send(4);
                        break;
                    case "eof":
                        Picture(false, true);
                        pipe.Close();
                        break;
                    case "oversize":
                        pipe.Write(new byte[]{1,0,64,0,1}, 0, 5);
                        pipe.Flush();
                        invalid = true;
                        break;
                    case "truncated":
                        pipe.Write(new byte[]{1,0,0,0,10,0}, 0, 6);
                        pipe.Close();
                        invalid = true;
                        break;
                    case "invalid-volume":
                        Send(5, 101);
                        invalid = true;
                        break;
                    default: throw new Exception("Unknown scenario");
                }
                if (invalid) Expect("ERROR");
                if (!child.WaitForExit(4000)) throw new Exception("Decoder failed to exit: " + scenario);
                if (child.ExitCode != (invalid ? 1 : 0) || child.StandardOutput.ReadToEnd().Length != 0)
                    throw new Exception("Unexpected decoder result: " + scenario);
            } finally {
                if (!child.HasExited) { child.Kill(); child.WaitForExit(4000); }
            }
        }
    }
    public static void Verify(string path) {
        string profile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AirViewDecoder-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(profile);
        try {
            foreach (string scenario in new[] {"mirror", "eof", "oversize", "truncated", "invalid-volume"}) {
                try { new AndroidDecoderCheck().Run(path, profile, scenario); }
                catch (Exception e) { throw new Exception(scenario + ": " + e.Message, e); }
            }
        } finally {
            System.IO.File.Delete(System.IO.Path.Combine(profile, "registry.bin"));
            System.IO.Directory.Delete(profile);
        }
    }
}
'@
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition ($reader + "`n" + $checks)
[AndroidDecoderCheck]::Verify($path)
Write-Output 'Android decoder OK: H.264 portrait/landscape BGRA, muted AAC, control framing, EOF and invalid packets.'
