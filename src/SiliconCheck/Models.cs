using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SiliconCheck;

internal enum Component { Processor, Graphics, Storage, Battery, Memory, Motherboard, Cooling, Power, System }
internal enum Level { Info, Attention, Warning }

internal sealed class Reading
{
    public Reading(string key, string name, double value, string unit, string source, bool optional = false)
    {
        Key = key;
        Name = name;
        Value = value;
        Unit = unit;
        Source = source;
        Optional = optional;
    }

    public string Key { get; }
    public string Name { get; }
    public double Value { get; }
    public string Unit { get; }
    public string Source { get; }
    public bool Optional { get; }
    public bool IsTemperature => Unit == "°C";

    public string Format(double value, bool fahrenheit)
    {
        if (IsTemperature && fahrenheit)
            return (value * 1.8 + 32).ToString("0.0", CultureInfo.CurrentCulture) + " °F";
        string format = Unit is "h" or "mWh" or "RPM" or "cycles" or "count" ? "N0" : "0.##";
        return value.ToString(format, CultureInfo.CurrentCulture) + (Unit is "" or "%" or "count" ? (Unit == "%" ? "%" : "") : " " + Unit);
    }
}

internal sealed class Notice
{
    public Notice(Level level, string message) { Level = level; Message = message; }
    public Level Level { get; }
    public string Message { get; }
}

internal sealed class Device
{
    public Device(string id, Component component, string name, string source, string detail = "")
    {
        Id = id;
        Component = component;
        Name = name;
        Source = source;
        Detail = detail;
    }

    public string Id { get; }
    public Component Component { get; }
    public string Name { get; set; }
    public string Source { get; set; }
    public string Detail { get; set; }
    public string Type { get; set; } = "";
    public string? ReportedStatus { get; set; }
    public int? Number { get; set; }
    public Dictionary<string, Reading> Readings { get; } = new();
    public List<Notice> Notices { get; } = new();
    public List<string> Attributes { get; } = new();

    public double? Value(string key) => Readings.TryGetValue(key, out var reading) ? reading.Value : null;

    public void Measure(string key, string name, double? value, string unit, string source, bool optional = false)
    {
        if (value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value))
            Readings[key] = new Reading(key, name, value.Value, unit, source, optional);
    }

    public void Report(Level level, string message)
    {
        if (!Notices.Any(notice => notice.Message == message))
            Notices.Add(new Notice(level, message));
    }
}

internal sealed class Snapshot
{
    public Snapshot(IEnumerable<Device> devices, IEnumerable<string> notes, bool demo = false)
    {
        Devices = devices.ToArray();
        Notes = notes.Distinct().ToArray();
        Demo = demo;
    }

    public DateTime Time { get; } = DateTime.Now;
    public IReadOnlyList<Device> Devices { get; }
    public IReadOnlyList<string> Notes { get; }
    public bool Demo { get; }
}

internal static class Health
{
    public static void Endurance(Device drive, double used, string source)
    {
        if (drive.Type is not ("SSD" or "NVMe SSD") || used < 0 || used > 255)
            return;

        drive.Measure("wear", "Rated endurance used", used, "%", source);
        drive.Measure("endurance", "Rated endurance remaining (estimate)", Math.Max(0, 100 - used), "%", source);
        if (used >= 100)
            drive.Report(Level.Attention, "The drive reports it has reached or exceeded its rated write endurance.");
        else if (used >= 90)
            drive.Report(Level.Attention, "The drive reports that at least 90% of its rated write endurance is used.");
    }

    public static void BatteryCapacity(Device battery, double? designed, double? full, string source)
    {
        if (!(designed > 0) || !(full > 0))
            return;

        var retained = 100 * full!.Value / designed!.Value;
        battery.Measure("retained", "Original capacity retained (estimate)", retained, "%", source);
        battery.Measure("battery-wear", "Capacity wear (estimate)", Math.Max(0, 100 - retained), "%", source);
        if (retained < 70)
            battery.Report(Level.Attention, "Reported full-charge capacity is below 70% of the original design capacity.");
    }

    public static string Status(Device device)
    {
        if (device.Notices.Any(item => item.Level == Level.Warning))
            return "Warning";
        if (device.Notices.Any(item => item.Level == Level.Attention))
            return "Attention";
        if (device.ReportedStatus != null)
            return device.ReportedStatus;
        return device.Readings.Count > 0 ? "Readings available" : "Inventory only";
    }
}
