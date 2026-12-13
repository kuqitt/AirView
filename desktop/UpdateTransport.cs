using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;

// GitHub Releases and mirrors both serve the same signed manifest. Pin GitHub
// downloads to its verified version, even if 'latest' changes mid-update.
internal static class UpdateTransport
{
    const string Releases = "https://github.com/kuqitt/AirView/releases/";

    internal static bool ValidSource(string value)
    {
        if (value == "") return true;
        Uri uri;
        if (String.IsNullOrEmpty(value) || value.Length > 2048 || value.Any(Char.IsWhiteSpace) ||
            value.Contains("\\") || !Uri.TryCreate(value, UriKind.Absolute, out uri)) return false;
        return ValidAddress(uri);
    }

    static bool ValidAddress(Uri uri)
    {
        if (uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Host.Length == 0) return false;
        return uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp &&
            (uri.Host == "127.0.0.1" || uri.Host == "[::1]" || uri.Host == "localhost"));
    }

    internal static Uri Target(string source, UpdateRelease release)
    {
        if (source == "") return new Uri(Releases + (release == null ? "latest/download/latest.json" :
            "download/v" + release.Version + "/" + release.FileName));
        if (!ValidSource(source)) throw new InvalidDataException("请输入有效的 HTTPS 更新清单地址。");
        var url = new Uri(source);
        return release == null ? url : new Uri(url, release.FileName);
    }

    static void Copy(Stream input, Stream output, long limit, IProgress<long> progress, CancellationToken token)
    {
        byte[] buffer = new byte[81920];
        var watch = Stopwatch.StartNew();
        int n;
        while ((n = input.Read(buffer, 0, buffer.Length)) > 0) {
            token.ThrowIfCancellationRequested();
            if (output.Position + n > limit) throw new InvalidDataException("更新文件超过预期大小，已停止下载。");
            output.Write(buffer, 0, n);
            if (progress != null && watch.ElapsedMilliseconds >= 150) { progress.Report(output.Position); watch.Restart(); }
        }
        token.ThrowIfCancellationRequested();
    }

    internal static Uri Redirect(Uri current, string location, bool official)
    {
        // CDN signatures can exceed the 2048-character settings field.
        Uri next;
        if (String.IsNullOrEmpty(location) || location.Length > 16384 || location.Contains("\\") ||
            !Uri.TryCreate(current, location, out next) || !ValidAddress(next) ||
            (current.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps))
            throw new InvalidDataException("更新地址的跳转无效。");
        if (official && (next.Scheme != Uri.UriSchemeHttps || !next.IsDefaultPort ||
            (next.Host != "github.com" && next.Host != "release-assets.githubusercontent.com" &&
             next.Host != "objects.githubusercontent.com" && next.Host != "github-releases.githubusercontent.com")))
            throw new InvalidDataException("官方更新地址未指向 GitHub 发布服务。");
        return next;
    }

    internal static void Fetch(string source, UpdateRelease release, Stream output, IProgress<long> progress, CancellationToken token)
    {
        long limit = release == null ? UpdateRelease.MaxManifest : release.Size;
        var uri = Target(source, release);
        for (int i = 0; i < 6; ++i) {
            token.ThrowIfCancellationRequested();
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.AllowAutoRedirect = false;
            request.Timeout = request.ReadWriteTimeout = 20000;
            request.UserAgent = "AirView/" + typeof(UpdateTransport).Assembly.GetName().Version.ToString(3);
            request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            if (uri.IsLoopback) request.Proxy = null;
            using (token.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse()) {
                var status = (int)response.StatusCode;
                if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308) {
                    uri = Redirect(uri, response.Headers["Location"], source == "");
                    continue;
                }
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > limit)
                    throw new InvalidDataException("更新来源返回的文件不符合要求。");
                using (var input = response.GetResponseStream()) Copy(input, output, limit, progress, token);
                return;
            }
        }
        throw new InvalidDataException("更新地址的跳转次数过多。");
    }
}
