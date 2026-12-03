using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SiliconCheck;

[DataContract]
internal sealed class GitHubRelease
{
    [DataMember(Name = "tag_name")] public string? Tag { get; set; }
    [DataMember(Name = "prerelease")] public bool Prerelease { get; set; }
    [DataMember(Name = "draft")] public bool Draft { get; set; }
    [DataMember(Name = "assets")] public GitHubAsset[]? Assets { get; set; }
}

[DataContract]
internal sealed class GitHubAsset
{
    [DataMember(Name = "name")] public string? Name { get; set; }
    [DataMember(Name = "digest")] public string? Digest { get; set; }
    [DataMember(Name = "size")] public long Size { get; set; }
}

internal static class Updates
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = Timeout.InfiniteTimeSpan };

    internal static Version? ParseTag(string? tag)
    {
        if (tag == null || !Regex.IsMatch(tag, @"\Av[0-9]{1,8}\.[0-9]{1,8}\.[0-9]{1,8}\z"))
            return null;
        return Version.TryParse(tag.Substring(1), out var parsed) ? parsed : null;
    }

    internal static async Task<GitHubRelease?> Check()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var request = Request(new Uri("https://api.github.com/repos/BabyCRTTV/SiliconCheck/releases/latest"));
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Client.SendAsync(request, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        var release = (GitHubRelease?)new DataContractJsonSerializer(typeof(GitHubRelease)).ReadObject(stream);
        return release != null && !release.Draft && !release.Prerelease && ParseTag(release.Tag) != null ? release : null;
    }

    internal static GitHubAsset FindAsset(GitHubRelease release, string name)
    {
        var matches = release.Assets?.Where(asset => asset.Name == name).ToArray();
        if (matches == null || matches.Length != 1)
            throw new InvalidDataException("GitHub does not have an update package for this build yet.");
        var match = matches[0];
        if (match.Size <= 0 || match.Size > UpdatePackage.Limit || !UpdatePackage.ValidDigest(match.Digest))
            throw new InvalidDataException("GitHub did not provide a valid update checksum.");
        return match;
    }

    internal static Uri DownloadUri(string? tag, string name)
    {
        if (ParseTag(tag) == null || name is not (UpdatePackage.Setup or "SiliconCheck-Windows-x64-Portable.zip" or
            "SiliconCheck-Windows-x86-Portable.zip" or "SiliconCheck-Windows-arm64-Portable.zip"))
            throw new InvalidDataException("Unrecognized SiliconCheck release.");
        return new Uri(Program.Repository + "/releases/download/" + tag + "/" + name);
    }

    internal static bool TrustedDownloadHost(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.Host is "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    internal static async Task Download(Uri uri, GitHubAsset asset, string target, IProgress<int> progress,
        CancellationToken cancellation, HttpClient? client = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        client ??= Client;

        for (int redirects = 0; redirects < 5; redirects++)
        {
            if (!TrustedDownloadHost(uri)) throw new InvalidDataException("GitHub redirected the update to an unexpected host.");
            using var request = Request(uri);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is Uri location)
            {
                uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
                continue;
            }
            response.EnsureSuccessStatusCode();
            using var interrupt = timeout.Token.Register(response.Dispose);
            if (response.Content.Headers.ContentLength is long expected && expected != asset.Size)
                throw new InvalidDataException("GitHub returned a different update size.");

            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            {
                long total = 0;
                var buffer = new byte[65536];
                int count;
                while ((count = await input.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false)) > 0)
                {
                    total += count;
                    if (total > asset.Size) throw new InvalidDataException("The update exceeded its published size.");
                    await output.WriteAsync(buffer, 0, count, timeout.Token).ConfigureAwait(false);
                    progress.Report((int)(total * 100 / asset.Size));
                }
            }
            timeout.Token.ThrowIfCancellationRequested();
            using var package = File.OpenRead(target);
            UpdatePackage.Verify(package, asset.Size, asset.Digest);
            return;
        }
        throw new HttpRequestException("GitHub redirected the download too many times.");
    }

    internal static string CreateWork()
    {
        string root = UpdatePackage.WorkRoot;
        Directory.CreateDirectory(root);
        foreach (string folder in Directory.GetDirectories(root))
        {
            if (Guid.TryParseExact(Path.GetFileName(folder), "N", out _) &&
                Directory.GetCreationTimeUtc(folder) < DateTime.UtcNow.AddDays(-2) &&
                (File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0)
                UpdatePackage.DeleteWork(folder);
        }
        return Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
    }

    internal static void StartRunner(string work, UpdateJob job)
    {
        string helper = Path.Combine(work, UpdatePackage.Runner);
        File.Copy(Path.Combine(job.Target, UpdatePackage.Runner), helper);
        job.Save(work);
        using var runner = Process.Start(new ProcessStartInfo(helper)
        {
            WorkingDirectory = work,
            UseShellExecute = false
        }) ?? throw new IOException("The update helper could not start.");
    }

    private static HttpRequestMessage Request(Uri uri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("SiliconCheck/" + Program.VersionText);
        return request;
    }

    internal static void OpenLink(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}
