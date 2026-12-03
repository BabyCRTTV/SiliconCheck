using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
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
}

internal static class Updates
{
    internal const string Setup = "SiliconCheck-Setup.exe";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(12) };

    internal static Version? ParseTag(string? tag)
    {
        if (tag == null || !Regex.IsMatch(tag, @"\Av[0-9]{1,8}\.[0-9]{1,8}\.[0-9]{1,8}\z"))
            return null;
        return Version.TryParse(tag.Substring(1), out var parsed) ? parsed : null;
    }

    internal static async Task<GitHubRelease?> Check()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            "https://api.github.com/repos/BabyCRTTV/SiliconCheck/releases/latest");
        request.Headers.UserAgent.ParseAdd("SiliconCheck/" + Program.VersionText);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Client.SendAsync(request).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        using Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        var release = (GitHubRelease?)new DataContractJsonSerializer(typeof(GitHubRelease)).ReadObject(stream);
        return release != null && !release.Draft && !release.Prerelease && ParseTag(release.Tag) != null ? release : null;
    }

    internal static string ReleaseUrl(GitHubRelease release)
    {
        if (ParseTag(release.Tag) == null)
            throw new ArgumentException("Unrecognized release tag.");
        return Program.Repository + (release.Assets?.Any(asset => asset.Name == Setup) == true
            ? "/releases/download/" + release.Tag + "/" + Setup
            : "/releases/tag/" + release.Tag);
    }

    internal static void OpenLink(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}
