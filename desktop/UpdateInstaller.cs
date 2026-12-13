using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("AirView 悦投")]
[assembly: AssemblyProduct("AirView 悦投")]

// This copy runs outside the installation, under the same user as the player.
// Prepare on the destination volume before asking the old application to quit.
internal sealed class UpdateInstaller
{
    const string Product = "AirView 悦投", Player = "AirView.exe", Helper = "AirView.Update.exe";
    const string Receiver = @"receiver\AirView 悦投.exe";
    static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
    static readonly string[] Required = { Player, Helper, Receiver, "airview.js", "airview.css", "index.html",
        "WebView2Loader.dll", "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll",
        @"phone\index.html", @"phone\phone.js", @"phone\phone.css" };
    static readonly string[] TopLevel = { "art", "icons", "lucide", "phone", "receiver", "design" };
    static readonly string[] Documents = { "ThirdPartyNotices.txt", "WebView2-LICENSE.txt", "WebView2-NOTICE.txt",
        "README.md", "家庭影音中心需求与验收.md" };
    readonly string job = Application.StartupPath;
    readonly List<string> files = new List<string>(), saved = new List<string>(), replaced = new List<string>();
    string root, work, next, backup, id;
    bool receive, keep;

    static void Require(bool valid) {
        if (!valid) throw new InvalidDataException("安装目录、更新包或版本不匹配，请重新下载完整更新。");
    }

    static void CheckPath(string path) {
        for (string p = path; p != null; p = Path.GetDirectoryName(p)) {
            try { Require((File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    static Version CheckBinary(string path) {
        CheckPath(path);
        var info = FileVersionInfo.GetVersionInfo(path);
        Require(info.ProductName == Product && info.FileDescription == Product && info.FilePrivatePart == 0);
        return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
    }

    Version ValidateTarget(Process parent) {
        string requested = Environment.GetEnvironmentVariable("AIRVIEW_UPDATE_ROOT") ?? "";
        Require(Regex.IsMatch(requested, @"^[A-Za-z]:\\"));
        root = Path.GetFullPath(requested).TrimEnd('\\');
        Require(root.Length > 3 && Directory.Exists(root) && Same.Equals(parent.MainModule.FileName, Path.Combine(root, Player)));
        string installed = Path.Combine(root, Helper);
        Version version = CheckBinary(Path.Combine(root, Player));
        Require(CheckBinary(installed) == version && CheckBinary(Path.Combine(root, Receiver)) == version);
        using (var sha = SHA256.Create())
        using (var original = File.OpenRead(installed))
        using (var copy = File.OpenRead(Application.ExecutablePath))
            Require(sha.ComputeHash(original).SequenceEqual(sha.ComputeHash(copy)));
        return version;
    }

    static string CheckName(ZipArchiveEntry entry) {
        // Release archives only contain regular files, with '/' separators.
        string[] parts = entry.FullName.Split('/');
        int type = (entry.ExternalAttributes >> 16) & 0xf000;
        Require((type == 0 || type == 0x8000) && (entry.ExternalAttributes & 0x410) == 0);
        foreach (var part in parts) {
            Require(part.Length > 0 && part == part.Trim() && !part.EndsWith(".") && !part.Contains("~") &&
                part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
                !Regex.IsMatch(part, @"^(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(?:\.|$)", RegexOptions.IgnoreCase));
        }
        Require(parts.Length == 1 ? Required.Contains(parts[0], Same) || Documents.Contains(parts[0], Same)
                                  : TopLevel.Contains(parts[0], Same));
        return String.Join("\\", parts);
    }

    void Prepare(Version current) {
        string manifest = Path.Combine(job, "manifest.json"), archive = Path.Combine(job, "package.zip");
        CheckPath(manifest); CheckPath(archive);
        Require(new FileInfo(manifest).Length <= UpdateRelease.MaxManifest);
        var release = UpdateRelease.Parse(File.ReadAllBytes(manifest));
        var version = release.Version;
        Require(version > current);
        using (var stream = File.OpenRead(archive)) {
            // Hold the very same read-only file handle from verification to extraction.
            release.VerifyPackage(stream);
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read)) {
                var seen = new HashSet<string>(Same);
                long remaining = 1024L * 1024 * 1024;
                byte[] buffer = new byte[81920];
                Require(zip.Entries.Count <= 4096);
                foreach (var entry in zip.Entries) {
                    string file = CheckName(entry);
                    Require(entry.Length >= 0 && entry.Length <= remaining && seen.Add(file));
                    remaining -= entry.Length;
                    string target = Path.Combine(root, file), staged = Path.Combine(next, file);
                    CheckPath(target); CheckPath(staged);
                    Require(!Directory.Exists(target));
                    Directory.CreateDirectory(Path.GetDirectoryName(staged));
                    using (var input = entry.Open())
                    using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write)) {
                        int n;
                        while ((n = input.Read(buffer, 0, buffer.Length)) > 0) {
                            Require(output.Position + n <= entry.Length);
                            output.Write(buffer, 0, n);
                        }
                        Require(output.Length == entry.Length);
                    }
                    files.Add(file);
                }
                Require(Required.All(seen.Contains));
            }
        }
        foreach (string binary in new[] { Player, Helper, Receiver })
            Require(CheckBinary(Path.Combine(next, binary)) == version);
    }

    static void Move(string from, string to) {
        CheckPath(from); CheckPath(to);
        Directory.CreateDirectory(Path.GetDirectoryName(to));
        // The receiver and WebView2 may release their last handles just after exit.
        for (int i = 0; ; i++) {
            try { File.Move(from, to); return; }
            catch (IOException e) {
                if (i >= 20 || ((e.HResult & 65535) != 32 && (e.HResult & 65535) != 33)) throw;
                Thread.Sleep(150);
            }
        }
    }

    void Replace() {
        // Remove the launcher first and put it back last. Never replace a directory:
        // unrelated files next to the app (or in a subdirectory) must survive.
        foreach (var file in files.OrderByDescending(f => Same.Equals(f, Player))) {
            string path = Path.Combine(root, file);
            if (!File.Exists(path)) continue;
            Move(path, Path.Combine(backup, file));
            saved.Add(file);
        }
        foreach (var file in files.OrderBy(f => Same.Equals(f, Player))) {
            Move(Path.Combine(next, file), Path.Combine(root, file));
            replaced.Add(file);
        }
    }

    Process Launch(string ready, string result) {
        var start = new ProcessStartInfo(Path.Combine(root, Player), receive ? "--receive" : "") {
            WorkingDirectory = root, UseShellExecute = false
        };
        start.EnvironmentVariables.Remove("AIRVIEW_UPDATE_ROOT");
        start.EnvironmentVariables["AIRVIEW_UPDATE_READY"] = ready;
        start.EnvironmentVariables["AIRVIEW_UPDATE_RESULT"] = result;
        return Process.Start(start);
    }

    bool RunNewVersion() {
        string name = @"Local\AirViewReady_" + Guid.NewGuid().ToString("N");
        using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, name))
        using (var app = Launch(name, "")) {
            for (int i = 0; i < 180; i++) {
                if (ready.WaitOne(250)) return true;
                if (app.HasExited) throw new IOException("新版未能启动。");
            }
            // A slow but live instance might already be in use. Keep its backup
            // instead of killing the app or replacing files under its feet.
            return false;
        }
    }

    bool Rollback() {
        bool restored = true;
        replaced.Reverse(); saved.Reverse();
        foreach (string file in replaced) {
            try { Move(Path.Combine(root, file), Path.Combine(next, file)); }
            catch { restored = false; }
        }
        foreach (string file in saved) {
            try { Move(Path.Combine(backup, file), Path.Combine(root, file)); }
            catch { restored = false; }
        }
        return restored;
    }

    void Alert(string reason) {
        keep = true;
        MessageBox.Show(reason + "\n\n安装目录：" + root + "\n更新备份：" + backup, Product,
            MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    int Apply() {
        try {
            Replace();
            if (RunNewVersion()) return 0;
        } catch {
            if (!Rollback()) Alert("部分文件被占用，未能完整还原。请退出悦投后从备份目录还原文件。");
            else {
                try { using (Launch("", "升级失败，已恢复原版。请关闭其他悦投窗口后重试。")) { } }
                catch { Alert("已恢复原版，请手动打开安装目录内的 AirView.exe。"); }
            }
            return 2;
        }
        Alert("新版仍在启动，暂未确认界面就绪。已保留原版备份。");
        return 3;
    }

    int Run(string[] args) {
        id = Path.GetFileName(job);
        int pid;
        Require(Regex.IsMatch(id, "^[a-f0-9]{32}$") && Same.Equals(Path.GetFileName(Application.ExecutablePath), Helper));
        Require(args.Length == 1 || (args.Length == 2 && args[1] == "--receive"));
        Require(Int32.TryParse(args[0], out pid) && pid > 0);
        receive = args.Length == 2;
        using (var parent = Process.GetProcessById(pid))
        using (var prepared = EventWaitHandle.OpenExisting(@"Local\AirViewPrepared_" + id)) {
            var current = ValidateTarget(parent);
            using (var guard = new FileStream(Path.Combine(root, ".av-update.lock"), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) {
                string folder = Path.Combine(root, ".av-update-" + id);
                Require(!Directory.Exists(folder));
                Directory.CreateDirectory(folder);
                work = folder;
                next = Path.Combine(work, "next"); backup = Path.Combine(work, "old");
                Prepare(current);
                Require(!parent.HasExited);
                prepared.Set();
                if (!parent.WaitForExit(30000)) return 1;
                return Apply();
            }
        }
    }

    [STAThread]
    static int Main(string[] args) {
        var install = new UpdateInstaller();
        try { return install.Run(args); }
        catch (Exception error) {
            try {
                if (install.root != null) {
                    string message = error is UnauthorizedAccessException ? "无法写入悦投目录，请在可写目录解压后使用。" :
                        error is IOException ? "更新文件无法读写，请检查剩余空间并关闭其他悦投窗口。" :
                        "更新包或程序版本校验失败，请重新下载。";
                    using (var log = new StreamWriter(new FileStream(Path.Combine(install.job, "error.txt"), FileMode.CreateNew))) log.Write(message);
                }
            } catch { }
            return 1;
        } finally {
            if (install.work != null && !install.keep) {
                try {
                    string expected = Path.Combine(install.root, ".av-update-" + install.id);
                    Require(Same.Equals(Path.GetFullPath(install.work), expected));
                    CheckPath(install.work);
                    Directory.Delete(install.work, true);
                } catch { }
            }
        }
    }
}
