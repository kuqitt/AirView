using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

// The phone pins the leaf fingerprint from the QR code. Neither the certificate
// nor a private trust root is added to the Windows or Android trust stores.
internal sealed class AndroidIdentity : IDisposable
{
    internal readonly X509Certificate2 Certificate;
    internal readonly string Pin;
    readonly string record;
    string known = "";
    internal bool Paired { get { return known.Length != 0; } }

    internal static string Hex(byte[] data) { return BitConverter.ToString(data).Replace("-", "").ToLowerInvariant(); }
    internal static string Token()
    {
        var data = new byte[32];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(data);
        return Hex(data);
    }

    static void Store(string path, byte[] bytes)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllBytes(temp, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        } finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    static byte[] Load(string path)
    {
        return ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
    }

    static X509Certificate2 Open(string path)
    {
        if (File.Exists(path)) {
            try {
                var existing = new X509Certificate2(Load(path));
                if (existing.HasPrivateKey && existing.NotAfter > DateTime.Now.AddDays(1)) return existing;
                existing.Dispose();
            } catch (CryptographicException) { }
        }
        using (var rsa = new RSACng(2048)) {
            var request = new CertificateRequest("CN=AirView", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var now = DateTimeOffset.UtcNow;
            using (var created = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(3))) {
                byte[] pfx = created.Export(X509ContentType.Pfx);
                Store(path, pfx);
                return new X509Certificate2(pfx);
            }
        }
    }

    internal AndroidIdentity(string profile)
    {
        Directory.CreateDirectory(profile);
        record = Path.Combine(profile, "recent.dat");
        Certificate = Open(Path.Combine(profile, "identity.dat"));
        using (var sha = SHA256.Create()) Pin = Hex(sha.ComputeHash(Certificate.RawData));
        if (File.Exists(record)) {
            try {
                string saved = Encoding.ASCII.GetString(Load(record));
                if (saved.StartsWith(Pin, StringComparison.Ordinal) && Valid(saved.Substring(Pin.Length))) known = saved.Substring(Pin.Length);
            } catch (CryptographicException) { }
        }
    }

    internal static bool Valid(string value) { return value != null && Regex.IsMatch(value, @"\A[0-9a-f]{64}\z"); }
    internal static bool Matches(string token, string expected)
    {
        if (!Valid(token) || expected.Length != 64) return false;
        int diff = 0;
        for (int i = 0; i < 64; ++i) diff |= token[i] ^ expected[i];
        return diff == 0;
    }
    internal bool Known(string token)
    {
        if (!Paired || !Valid(token)) return false;
        using (var sha = SHA256.Create()) return Matches(Hex(sha.ComputeHash(Encoding.ASCII.GetBytes(token))), known);
    }
    internal void Remember(string token)
    {
        if (!Valid(token)) return;
        string digest;
        using (var sha = SHA256.Create()) digest = Hex(sha.ComputeHash(Encoding.ASCII.GetBytes(token)));
        Store(record, Encoding.ASCII.GetBytes(Pin + digest));
        known = digest;
    }
    internal void Forget() { File.Delete(record); known = ""; }
    public void Dispose() { Certificate.Dispose(); }
}
