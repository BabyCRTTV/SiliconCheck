using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SiliconCheck;

void Verify(bool passed, string description)
{
    if (!passed) throw new InvalidOperationException(description);
    Console.WriteLine("PASS  " + description);
}

Device Drive(string type = "SSD") => new("disk", Component.Storage, "Test disk", "Test") { Type = type };

var log = new byte[512];
Verify(!NvmeLog.Apply(Drive(), log, 1), "A truncated NVMe log is rejected.");
Verify(!NvmeLog.Apply(Drive(), log, 0), "An empty NVMe response does not assert health or endurance.");
log[0] = 8;
log[1] = 55;
log[2] = 1; // 311 K.
log[3] = 99;
log[4] = 10;
log[5] = 125;
log[48] = 100;
log[128] = 20;
log[160] = 1;
log[200] = 62;
log[201] = 1; // 318 K.
var nvme = Drive();
Verify(NvmeLog.Apply(nvme, log, 0), "A complete NVMe log is read.");
Verify(nvme.Value("wear") == 125 && nvme.Value("endurance") == 0, "Reported wear can exceed rated endurance.");
Verify(nvme.Value("hours") == 20 && nvme.Value("media-errors") == 1, "NVMe 128-bit counters use their proper offsets.");
Verify(Math.Abs(nvme.Value("written")!.Value - 0.0000512) < 1e-12, "NVMe host-write units scale correctly.");
Verify(Math.Abs(nvme.Value("nvme-temp-0")!.Value - 44.85) < 0.01, "NVMe auxiliary temperatures use Kelvin.");
Verify(Health.Status(nvme) == "Warning", "A device critical warning overrides the endurance status.");
log[0] = log[5] = log[160] = 0;
var newDrive = Drive();
Verify(NvmeLog.Apply(newDrive, log, 0) && newDrive.Value("endurance") == 100, "A valid zero wear counter is preserved.");

var hdd = Drive("HDD");
Health.Endurance(hdd, 12, "Test");
Verify(hdd.Value("endurance") == null, "Mechanical disks do not inherit an SSD endurance number.");
var ssd = Drive();
Health.Endurance(ssd, 97, "Test");
Verify(ssd.Value("endurance") == 3 && Health.Status(ssd) == "Attention", "Near-endurance SSDs receive a distinct alert.");

var battery = new Device("battery", Component.Battery, "Test battery", "Test");
Health.BatteryCapacity(battery, 0, 10, "Test");
Verify(battery.Value("battery-wear") == null, "An unreported design capacity cannot create a wear estimate.");
Health.BatteryCapacity(battery, 60, 48, "Test");
Verify(battery.Value("retained") == 80 && battery.Value("battery-wear") == 20, "Battery wear uses full and design capacity.");
Health.BatteryCapacity(battery, 60, 65, "Test");
Verify(battery.Value("retained") > 100 && battery.Value("battery-wear") == 0, "Above-design battery capacity never creates negative wear.");

Verify(Updates.ParseTag("v1.2.0") == new Version(1, 2, 0), "Stable update tags map to numeric versions.");
Verify(Updates.ParseTag("v9.1.0-preview.1") == null && Updates.ParseTag("v1.0.0/extra") == null,
    "Preview and malformed update tags cannot become download URLs.");
var download = Updates.DownloadUri("v1.2.0", UpdatePackage.Setup);
Verify(download.AbsoluteUri.EndsWith("/releases/download/v1.2.0/SiliconCheck-Setup.exe", StringComparison.Ordinal),
    "An update URL stays on the expected repository and release asset.");
Verify(!Updates.TrustedDownloadHost(new Uri("http://github.com/example")) &&
    !Updates.TrustedDownloadHost(new Uri("https://github.com.example.org/example")), "Untrusted redirects are rejected.");

byte[] bytes = { 27, 52, 89 };
var asset = new GitHubAsset { Name = UpdatePackage.Setup, Size = bytes.Length,
    Digest = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)) };
var release = new GitHubRelease { Tag = "v1.2.0", Assets = new[] { asset } };
Verify(Updates.FindAsset(release, UpdatePackage.Setup) == asset, "The updater selects the expected asset with a valid digest.");
var scratch = Directory.CreateTempSubdirectory("siliconcheck-tests-");
try
{
    string file = Path.Combine(scratch.FullName, "download.exe");
    using var client = new HttpClient(new TestDownload(bytes));
    await Updates.Download(download, asset, file, new Progress<int>(), CancellationToken.None, client);
    Verify(File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes), "The updater streams and verifies the release download.");

    byte[] wrong = { 0, 0, 0 };
    bool rejected = false;
    try { using var stream = new MemoryStream(wrong); UpdatePackage.Verify(stream, asset.Size, asset.Digest); }
    catch (InvalidDataException) { rejected = true; }
    Verify(rejected, "A same-size package with a mismatched hash is rejected.");

    using var archive = new MemoryStream();
    using (var writer = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        writer.CreateEntry("../unrelated.txt");
    archive.Position = 0;
    rejected = false;
    try { UpdatePackage.ExtractZip(archive, scratch.FullName); }
    catch (InvalidDataException) { rejected = true; }
    Verify(rejected, "A portable package cannot write outside its staging folder.");
}
finally { scratch.Delete(recursive: true); }

sealed class TestDownload(byte[] bytes) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = request.RequestUri!.Host == "github.com"
            ? new HttpResponseMessage(HttpStatusCode.Redirect)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        if (response.StatusCode == HttpStatusCode.Redirect)
            response.Headers.Location = new Uri("https://release-assets.githubusercontent.com/siliconcheck-test");
        return Task.FromResult(response);
    }
}

namespace SiliconCheck
{
    internal static class Program
    {
        internal const string Repository = "https://github.com/BabyCRTTV/SiliconCheck";
        internal const string VersionText = "1.0.0";
    }
}
