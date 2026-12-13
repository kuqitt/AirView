using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

// Shared by the desktop app and the independent installer. Trust the embedded
// release key, even when the manifest is fetched from a user-supplied mirror.
internal sealed class UpdateRelease
{
    public const int MaxManifest = 32768;
    public Version Version { get; private set; }
    public string FileName { get; private set; }
    public long Size { get; private set; }
    public string Sha256 { get; private set; }
    public string Notes { get; private set; }

    sealed class Envelope {
        public string payload { get; set; }
        public string signature { get; set; }
    }
    sealed class Payload {
        public string product { get; set; }
        public string platform { get; set; }
        public string version { get; set; }
        public string file { get; set; }
        public long size { get; set; }
        public string sha256 { get; set; }
        public string notes { get; set; }
    }

    public static UpdateRelease Parse(byte[] document)
    {
        if (document == null || document.Length > MaxManifest) throw new InvalidDataException("更新清单过大。");
        try {
            var utf8 = new UTF8Encoding(false, true);
            var json = new JavaScriptSerializer { MaxJsonLength = MaxManifest, RecursionLimit = 5 };
            var envelope = json.Deserialize<Envelope>(utf8.GetString(document));
            if (envelope == null || envelope.payload == null || envelope.signature == null) throw new FormatException();
            byte[] bytes = Convert.FromBase64String(envelope.payload);
            using (var key = new RSACryptoServiceProvider(new CspParameters(24) { Flags = CspProviderFlags.CreateEphemeralKey }))
            using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("AirView.UpdateKey"))) {
                key.FromXmlString(reader.ReadToEnd());
                if (!key.VerifyData(bytes, "SHA256", Convert.FromBase64String(envelope.signature)))
                    throw new InvalidDataException("更新清单的悦投签名无效，已停止更新。");
            }
            var data = json.Deserialize<Payload>(utf8.GetString(bytes));
            Version version;
            if (data == null || data.product != "airview-desktop" || data.platform != "win11-x64" ||
                !Version.TryParse(data.version, out version) || version.Build < 0 || version.Revision != -1 ||
                version.ToString(3) != data.version || version.Major > 65534 || version.Minor > 65534 || version.Build > 65534 ||
                data.file != "AirView-" + data.version + "-Win11-x64.zip" || data.size <= 0 || data.size > 1024L * 1024 * 1024 ||
                !Regex.IsMatch(data.sha256 ?? "", @"\A[0-9a-fA-F]{64}\z") || (data.notes ?? "").Length > 2000)
                throw new InvalidDataException("更新清单与悦投 Windows 桌面版不匹配。");
            return new UpdateRelease { Version = version, FileName = data.file, Size = data.size, Sha256 = data.sha256, Notes = data.notes ?? "" };
        } catch (InvalidDataException) { throw; }
        catch (Exception error) { throw new InvalidDataException("无法验证更新清单，请检查更新来源。", error); }
    }

    public void VerifyPackage(Stream stream)
    {
        stream.Position = 0;
        if (stream.Length != Size) throw new InvalidDataException("更新包大小不符，请重新下载。");
        using (var hash = SHA256.Create()) {
            var digest = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
            if (!String.Equals(digest, Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新包完整性校验未通过，请重新下载。");
        }
        stream.Position = 0;
    }
}
