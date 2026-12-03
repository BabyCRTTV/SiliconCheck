using System;
using System.Collections.Generic;

namespace SiliconCheck;

internal static class DemoData
{
    private const string Source = "Demo";
    public static Snapshot Make()
    {
        double pulse = Math.Sin(DateTime.Now.TimeOfDay.TotalSeconds / 5);
        var cpu = new Device("demo-cpu", Component.Processor, "8-core desktop processor", Source);
        cpu.Measure("package", "CPU package", 54 + pulse, "°C", Source);
        for (int core = 1; core <= 8; core++)
            cpu.Measure("core-" + core, "Core #" + core, 45 + core + pulse, "°C", Source);
        cpu.Measure("load", "CPU total", 21, "%", Source);

        var gpu = new Device("demo-gpu", Component.Graphics, "Discrete graphics adapter", Source, "Example driver");
        gpu.Measure("gpu-edge", "GPU core", 63 + pulse, "°C", Source);
        gpu.Measure("gpu-hotspot", "GPU hot spot", 94 + pulse, "°C", Source);
        gpu.Measure("gpu-load", "GPU Core", 42, "%", Source);
        gpu.Measure("vram", "GPU memory used", 3.1, "GB", Source);

        var ssd = new Device("demo-nvme", Component.Storage, "1 TB NVMe drive", Source)
        { Number = 0, Type = "NVMe SSD", ReportedStatus = "SMART reports normal" };
        ssd.Measure("temperature", "Composite temperature", 41, "°C", Source);
        ssd.Measure("hours", "Power-on hours", 8420, "h", Source);
        ssd.Measure("written", "Host writes", 36.9, "TB", Source);
        ssd.Measure("power-cycles", "Power cycles", 1108, "cycles", Source);
        Health.Endurance(ssd, 8, Source);

        var disk = new Device("demo-hdd", Component.Storage, "4 TB SATA hard drive", Source) { Number = 1, Type = "HDD" };
        disk.Measure("temperature", "Drive temperature", 34, "°C", Source);
        disk.Measure("hours", "Power-on hours", 22540, "h", Source);
        disk.Measure("sectors", "Pending sectors", 2, "count", Source);
        disk.Report(Level.Attention, "Pending sectors reported by SMART.");

        var battery = new Device("demo-battery", Component.Battery, "Internal battery", Source);
        battery.Measure("design", "Design capacity", 60000, "mWh", Source);
        battery.Measure("full", "Full-charge capacity", 50400, "mWh", Source);
        battery.Measure("cycles", "Charge cycles", 183, "cycles", Source);
        Health.BatteryCapacity(battery, 60000, 50400, Source);

        var memory = new Device("demo-ram", Component.Memory, "Installed memory", Source);
        memory.Measure("capacity", "Physical memory", 32, "GiB", Source);
        memory.Measure("memory-temp", "DIMM temperature", 39, "°C", Source);

        return new Snapshot(new List<Device> { cpu, gpu, ssd, disk, battery, memory }, Array.Empty<string>(), true);
    }
}
