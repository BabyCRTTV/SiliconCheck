using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Linq;
using System.Management;

namespace SiliconCheck;

internal sealed class WindowsInventory
{
    private const string Cim = @"root\cimv2";
    private const string Root = @"root\wmi";
    internal const string Windows = "Windows";
    private readonly DriveReader storage = new();

    public Snapshot Read(bool rescan)
    {
        var devices = new List<Device>();
        var notes = new List<string>();

        Inventory(Cim, "SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor",
            Component.Processor, devices, notes, (row, device) =>
            {
                device.Measure("cores", "Physical cores", Number(row, "NumberOfCores"), "count", Windows);
                device.Measure("threads", "Logical processors", Number(row, "NumberOfLogicalProcessors"), "count", Windows);
            });
        Inventory(Cim, "SELECT Name, DriverVersion, VideoProcessor FROM Win32_VideoController",
            Component.Graphics, devices, notes, (row, device) =>
            {
                string version = String(row, "DriverVersion");
                string chip = String(row, "VideoProcessor");
                device.Detail = string.Join("  |  ", new[] { chip, version.Length > 0 ? "Driver " + version : "" }
                    .Where(text => text.Length > 0));
            });
        Inventory(Cim, "SELECT Name, Manufacturer, Product FROM Win32_BaseBoard",
            Component.Motherboard, devices, notes, (row, device) =>
            {
                string board = (String(row, "Manufacturer") + " " + String(row, "Product")).Trim();
                if (board.Length > 0) device.Name = board;
            });
        Inventory(Cim, "SELECT Name, TotalPhysicalMemory FROM Win32_ComputerSystem",
            Component.Memory, devices, notes, (row, device) =>
            {
                device.Name = "Installed memory";
                double? bytes = Number(row, "TotalPhysicalMemory");
                device.Measure("memory", "Physical memory visible to Windows", bytes / (1024d * 1024 * 1024), "GiB", Windows);
            });

        ReadThermalZones(devices);
        ReadBattery(devices);
        ReadEvents(devices, notes);
        devices.AddRange(storage.Read(rescan, notes));
        return new Snapshot(devices, notes);
    }

    private static void Inventory(string scope, string query, Component kind, List<Device> devices, List<string> notes,
        Action<ManagementBaseObject, Device> details)
    {
        int index = 0;
        if (!Query(scope, query, row =>
        {
            var name = String(row, "Name");
            if (name.Length == 0) return;
            var device = new Device("windows-" + kind + "-" + index++, kind, name, Windows);
            details(row, device);
            devices.Add(device);
        }))
            notes.Add("Windows inventory was unavailable for " + kind.ToString().ToLowerInvariant() + ".");
    }

    private static void ReadThermalZones(List<Device> devices)
    {
        var zones = new Device("acpi-zones", Component.Motherboard, "Firmware thermal zones", "Windows ACPI",
            "Firmware thermal zones can cover different parts of the system.");
        int index = 0;
        Query(Root, "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature", row =>
        {
            double? celsius = Number(row, "CurrentTemperature") / 10 - 273.15;
            if (celsius >= -60 && celsius <= 180)
                zones.Measure("zone-" + index, "Zone " + ++index, celsius, "°C", zones.Source);
        });
        if (zones.Readings.Count > 0)
            devices.Add(zones);
    }

    private static void ReadBattery(List<Device> devices)
    {
        var batteries = new Dictionary<string, Device>(StringComparer.OrdinalIgnoreCase);
        Query(Root, "SELECT InstanceName, DesignedCapacity FROM BatteryStaticData WHERE Active=True", row =>
        {
            string key = String(row, "InstanceName");
            if (key.Length == 0 || batteries.ContainsKey(key)) return;
            var device = new Device("windows-battery-" + batteries.Count, Component.Battery,
                "Battery " + (batteries.Count + 1), Windows + " battery data");
            device.Measure("design", "Design capacity", Capacity(row, "DesignedCapacity"), "mWh", device.Source);
            batteries[key] = device;
        });
        Query(Root, "SELECT InstanceName, FullChargedCapacity FROM BatteryFullChargedCapacity WHERE Active=True", row =>
        {
            if (batteries.TryGetValue(String(row, "InstanceName"), out var battery))
            {
                var full = Capacity(row, "FullChargedCapacity");
                battery.Measure("full", "Full-charge capacity", full, "mWh", battery.Source);
                Health.BatteryCapacity(battery, battery.Value("design"), full, battery.Source);
            }
        });
        Query(Root, "SELECT InstanceName, CycleCount FROM BatteryCycleCount WHERE Active=True", row =>
        {
            if (batteries.TryGetValue(String(row, "InstanceName"), out var battery))
                battery.Measure("cycles", "Charge cycles", Capacity(row, "CycleCount"), "cycles", battery.Source);
        });
        devices.AddRange(batteries.Values);

        if (batteries.Count == 0)
        {
            Query(Cim, "SELECT Name, EstimatedChargeRemaining FROM Win32_Battery", row =>
            {
                string name = String(row, "Name");
                var device = new Device("windows-battery-" + devices.Count, Component.Battery, name.Length > 0 ? name : "Battery", Windows);
                var charge = Number(row, "EstimatedChargeRemaining");
                if (charge >= 0 && charge <= 100)
                    device.Measure("charge", "Charge", charge, "%", Windows);
                devices.Add(device);
            });
        }
    }

    private static double? Capacity(ManagementBaseObject row, string name)
    {
        var value = Number(row, name);
        return value > 0 && value < uint.MaxValue ? value : null;
    }

    private static void ReadEvents(List<Device> devices, List<string> notes)
    {
        const string source = "Windows System event log";
        try
        {
            const string range = "TimeCreated[timediff(@SystemTime) <= 604800000]";
            var device = new Device("events", Component.System, "Recent hardware events", source,
                "Last 7 days, across the system. Display resets and WHEA entries can have more than one cause.");
            int resets = CountEvents("*[System[Provider[@Name='Display'] and EventID=4101 and " + range + "]]");
            int whea = CountEvents("*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] and " + range + "]]");
            device.Measure("display-resets", "Display driver recoveries", resets, "count", source);
            device.Measure("whea", "WHEA hardware events", whea, "count", source);
            if (resets > 0 || whea > 0)
                device.Report(Level.Info, "To inspect individual events, open Event Viewer and select Windows Logs > System.");
            if (resets == 500 || whea == 500)
                device.Detail += " Counts are capped at 500.";
            devices.Add(device);
        }
        catch (Exception error) when (ProbeError.IsRecoverable(error))
        {
            notes.Add("Windows System event log was unavailable.");
        }
    }

    private static int CountEvents(string xpath)
    {
        using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath));
        int count = 0;
        while (count < 500)
        {
            using var item = reader.ReadEvent();
            if (item == null) break;
            count++;
        }
        return count;
    }

    internal static bool Query(string scope, string query, Action<ManagementBaseObject> read)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, query,
                new EnumerationOptions { ReturnImmediately = true, Timeout = TimeSpan.FromSeconds(4) });
            using var rows = searcher.Get();
            foreach (ManagementObject row in rows)
            {
                using (row) read(row);
            }
            return true;
        }
        catch (Exception error) when (ProbeError.IsRecoverable(error)) { return false; }
    }

    internal static object? Field(ManagementBaseObject item, string name)
    {
        try { return item[name]; }
        catch (ManagementException) { return null; }
    }

    internal static string String(ManagementBaseObject item, string name) =>
        Convert.ToString(Field(item, name), CultureInfo.InvariantCulture)?.Trim() ?? "";

    internal static double? Number(ManagementBaseObject item, string name)
    {
        if (double.TryParse(String(item, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
            return result;
        return null;
    }
}
