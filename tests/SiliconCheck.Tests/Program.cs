using System;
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
Verify(Updates.ReleaseUrl(new GitHubRelease { Tag = "v1.2.0", Assets = new[] { new GitHubAsset { Name = Updates.Setup } } })
    .EndsWith("/releases/download/v1.2.0/SiliconCheck-Setup.exe", StringComparison.Ordinal),
    "An update URL stays on the expected repository and release asset.");

namespace SiliconCheck
{
    internal static class Program
    {
        internal const string Repository = "https://github.com/BabyCRTTV/SiliconCheck";
        internal const string VersionText = "1.0.0";
    }
}
