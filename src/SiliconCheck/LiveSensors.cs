using System;
using System.Collections.Generic;
using System.Linq;
using LibreHardwareMonitor.Hardware;

namespace SiliconCheck;

internal sealed class LiveSensors : IDisposable
{
    private const string Source = "LibreHardwareMonitor";
    private Computer? computer;
    private bool extended;
    private readonly List<string> unavailable = new();

    public Snapshot Read(bool rescan, bool readExternal)
    {
        if (computer == null || rescan || extended != readExternal)
            Open(readExternal);

        var notes = new List<string>(unavailable);
        var devices = new List<Device>();
        if (computer != null)
        {
            foreach (var hardware in computer.Hardware)
                ReadHardware(hardware, devices, notes);
        }

        if (!devices.Any(device => device.Component == Component.Processor &&
                                    device.Readings.Values.Any(reading => reading.IsTemperature)))
            notes.Add("CPU core temperatures can require a supported sensor interface and optional PawnIO access.");

        return new Snapshot(devices, notes);
    }

    private void Open(bool readExternal)
    {
        Dispose();
        unavailable.Clear();
        extended = readExternal;
        var monitor = new Computer();
        try
        {
            monitor.Open();
            computer = monitor;
        }
        catch (Exception error) when (ProbeError.IsRecoverable(error))
        {
            unavailable.Add("The live sensor provider could not open. Windows inventory and drive checks can still run.");
            return;
        }

        Enable("CPU", () => monitor.IsCpuEnabled = true);
        Enable("graphics", () => monitor.IsGpuEnabled = true);
        Enable("memory", () => monitor.IsMemoryEnabled = true);
        Enable("motherboard", () => monitor.IsMotherboardEnabled = true);
        Enable("battery", () => monitor.IsBatteryEnabled = true);
        if (readExternal)
        {
            Enable("external cooling", () => monitor.IsControllerEnabled = true);
            Enable("power supply", () => monitor.IsPsuEnabled = true);
            Enable("external power monitor", () => monitor.IsPowerMonitorEnabled = true);
        }
    }

    private void Enable(string group, Action enable)
    {
        try { enable(); }
        catch (Exception error) when (ProbeError.IsRecoverable(error))
        {
            unavailable.Add("The live sensor provider could not open its " + group + " interface.");
        }
    }

    private static void ReadHardware(IHardware hardware, List<Device> devices, List<string> notes)
    {
        var component = hardware.HardwareType switch
        {
            HardwareType.Cpu => Component.Processor,
            HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => Component.Graphics,
            HardwareType.Memory => Component.Memory,
            HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController => Component.Motherboard,
            HardwareType.Cooler => Component.Cooling,
            HardwareType.Psu or HardwareType.PowerMonitor => Component.Power,
            HardwareType.Battery => Component.Battery,
            _ => Component.System
        };

        var device = new Device(hardware.Identifier.ToString(), component, hardware.Name, Source);
        try
        {
            hardware.Update();
            foreach (var sensor in hardware.Sensors)
            {
                var value = sensor.Value;
                if (sensor.SensorType == SensorType.Temperature && !(value >= -100 && value <= 250))
                    continue;
                if (component == Component.Battery && sensor.Name == "Degradation Level")
                    continue;
                device.Measure(sensor.Identifier.ToString(), sensor.Name, value, Unit(sensor.SensorType), Source,
                    sensor.IsDefaultHidden);
            }

            if (component == Component.Battery)
            {
                var designed = device.Readings.Values.FirstOrDefault(reading => reading.Name == "Designed Capacity");
                var full = device.Readings.Values.FirstOrDefault(reading => reading.Name == "Fully-Charged Capacity");
                Health.BatteryCapacity(device, designed?.Value, full?.Value, Source);
            }
        }
        catch (Exception error) when (ProbeError.IsRecoverable(error))
        {
            notes.Add("A live sensor stopped responding on " + hardware.Name + ".");
        }

        devices.Add(device);
        foreach (var child in hardware.SubHardware)
            ReadHardware(child, devices, notes);
    }

    private static string Unit(SensorType type) => type.ToString() switch
    {
        "Temperature" => "°C",
        "Voltage" => "V",
        "Current" => "A",
        "Power" => "W",
        "Clock" => "MHz",
        "Load" or "Control" or "Level" or "Humidity" => "%",
        "Fan" => "RPM",
        "Flow" => "L/h",
        "Data" => "GB",
        "SmallData" => "MB",
        "Throughput" => "B/s",
        "Energy" => "mWh",
        "TimeSpan" => "s",
        "Frequency" => "Hz",
        "Noise" => "dBA",
        _ => ""
    };

    public void Dispose()
    {
        var monitor = computer;
        computer = null;
        try { monitor?.Close(); }
        catch (Exception error) when (ProbeError.IsRecoverable(error)) { }
    }
}

internal static class ProbeError
{
    public static bool IsRecoverable(Exception error) =>
        !(error is OutOfMemoryException || error is StackOverflowException || error is AccessViolationException ||
          error is System.Threading.ThreadAbortException);
}
