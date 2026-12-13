using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

// The receiver appends one record per PIN registration. Only a random list
// revision and row positions cross the bridge, never keys or device IDs.
internal static class PairedDevices
{
    static readonly string Register = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AirView", "Receiver", "clients.txt");
    static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    static readonly object Gate = new object();
    static string stamp;
    static byte[] fingerprint;

    sealed class Request
    {
        public string action { get; set; }
        public int? index { get; set; }
        public string stamp { get; set; }
    }
    sealed class Device
    {
        public string Name, Date;
        public HashSet<string> Keys = new HashSet<string>(StringComparer.Ordinal);
    }

    static List<Device> Parse(string[] lines)
    {
        var result = new List<Device>();
        var byDevice = new Dictionary<string, Device>(StringComparer.OrdinalIgnoreCase);
        var byKey = new Dictionary<string, Device>(StringComparer.Ordinal);
        for (int i = lines.Length - 1; i >= 0; --i) {
            // A display name can contain commas. Malformed rows stay verbatim
            // on disk but their unverified columns are never shown as names.
            string[] fields = lines[i].TrimEnd('\r').Split(new[] { ',' }, 4);
            if (fields.Length < 2 || !Regex.IsMatch(fields[0], @"^[A-Za-z0-9+/]{43}=$")) continue;
            DateTime date;
            bool valid = fields.Length == 4 && DateTime.TryParseExact(fields[1], "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
            string id = valid ? fields[2].Trim() : "";
            Device item;
            if (!byKey.TryGetValue(fields[0], out item) && (id == "" || !byDevice.TryGetValue(id, out item))) {
                string name = valid ? Regex.Replace(fields[3], @"[\p{Cc}\p{Cf}]", "").Trim() : "";
                if (name.Length == 0 || name.Contains(fields[0]) || (id.Length > 0 && name.IndexOf(id, StringComparison.OrdinalIgnoreCase) >= 0))
                    name = "未命名设备";
                item = new Device { Name = name, Date = valid ? fields[1].Substring(0, 10) : "" };
                result.Add(item);
            }
            item.Keys.Add(fields[0]);
            byKey[fields[0]] = item;
            if (id.Length > 0) byDevice[id] = item;
        }
        return result;
    }

    static void Replace(string contents)
    {
        string temp = Register + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                byte[] bytes = Utf8.GetBytes(contents);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            File.Replace(temp, Register, null);
        } finally {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static object Process(Request request, bool stopped)
    {
        bool remove = request.action == "remove";
        string message = "";
        string[] lines;
        List<Device> devices;
        using (var stream = File.Exists(Register) ? new FileStream(Register, FileMode.Open, FileAccess.Read,
            remove && stopped ? FileShare.Read | FileShare.Delete : FileShare.ReadWrite | FileShare.Delete) : null) {
            if (stream != null && stream.Length > 4 * 1024 * 1024) throw new InvalidDataException();
            string content = "";
            if (stream != null) {
                using (var reader = new StreamReader(stream, Utf8, false, 4096, true)) content = reader.ReadToEnd();
            }
            lines = content.Split('\n');
            devices = Parse(lines);
            using (var hash = SHA256.Create()) {
                byte[] actual = hash.ComputeHash(Utf8.GetBytes(content));
                if (remove) {
                    int row = request.index ?? -1;
                    if (!stopped) message = "请先停止 AirPlay 接收，再取消配对。";
                    else if (fingerprint == null || request.stamp != stamp || !actual.SequenceEqual(fingerprint) || row < 0 || row >= devices.Count)
                        message = "配对列表已变化，请重新选择设备。";
                    else {
                        Device chosen = devices[row];
                        content = String.Join("\n", lines.Where(line => line.Length < 45 || line[44] != ',' || !chosen.Keys.Contains(line.Substring(0, 44))));
                        Replace(content);
                        actual = hash.ComputeHash(Utf8.GetBytes(content));
                        devices.RemoveAt(row);
                        message = "已取消配对。";
                    }
                }
                fingerprint = actual;
                stamp = Guid.NewGuid().ToString("N");
            }
        }
        return new { stamp, stopped, message, devices = devices.Select(d => new { name = d.Name, date = d.Date }).ToArray() };
    }

    public static void Handle(string payload, bool stopped, Action<string> publish)
    {
        var json = new JavaScriptSerializer { RecursionLimit = 6 };
        Request request;
        try { request = json.Deserialize<Request>(payload); }
        catch (ArgumentException) { return; }
        catch (InvalidOperationException) { return; }
        if (request == null || (request.action != "remove" && request.action != "sync")) return;
        string result;
        lock (Gate) {
            try {
                result = json.Serialize(new { type = "paired", value = Process(request, stopped) });
            } catch (Exception) {
                stamp = null; fingerprint = null;
                result = json.Serialize(new { type = "paired", value = new { stopped, error = "未能访问配对记录，请稍后刷新。" } });
            }
        }
        publish(result);
    }
}
