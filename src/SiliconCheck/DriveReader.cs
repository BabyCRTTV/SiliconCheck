using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using DiskInfoToolkit;
using Microsoft.Win32.SafeHandles;
using static SiliconCheck.WindowsInventory;

namespace SiliconCheck;

internal sealed class DriveReader
{
    private const string StorageScope = @"root\Microsoft\Windows\Storage";
    private const string Counters = "Windows storage reliability";
    private const string Smart = "DiskInfoToolkit SMART";
    private bool toolkitInitialized;

    private sealed class Slot
    {
        public Slot(Device device) => Device = device;
        public Device Device { get; }
        public string Serial { get; set; } = "";
        public int Bus { get; set; }
        public Storage? SmartDevice { get; set; }
        public bool MatchedPhysicalDisk { get; set; }
    }

    public IEnumerable<Device> Read(bool rescan, List<string> notes)
    {
        var slots = new Dictionary<int, Slot>();
        Query(@"root\cimv2", "SELECT Index, Model, Size, SerialNumber FROM Win32_DiskDrive", row =>
        {
            var slot = FindSlot(slots, Number(row, "Index"), String(row, "Model"));
            if (slot == null) return;
            slot.Serial = String(row, "SerialNumber");
            Capacity(slot.Device, Number(row, "Size"), WindowsInventory.Windows);
        });
        Query(StorageScope, "SELECT Number, FriendlyName, BusType, Size, SerialNumber FROM MSFT_Disk", row =>
        {
            var slot = FindSlot(slots, Number(row, "Number"), String(row, "FriendlyName"));
            if (slot == null) return;
            string serial = String(row, "SerialNumber");
            if (serial.Length > 0) slot.Serial = serial;
            slot.Bus = (int)(Number(row, "BusType") ?? 0);
            Capacity(slot.Device, Number(row, "Size"), WindowsInventory.Windows);
        });

        DiscoverSmart(slots, rescan, notes);
        var physicalSlots = slots.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToList();
        ReadPhysicalDisks(physicalSlots);

        foreach (var slot in physicalSlots)
        {
            bool nvme = slot.Bus == 17 || slot.SmartDevice?.IsNVMe == true;
            if (nvme) slot.Device.Type = "NVMe SSD";
            else if (slot.SmartDevice?.IsSSD == true) slot.Device.Type = "SSD";

            bool rawNvme = nvme && slot.Device.Number is int index && NativeNvme.TryRead(index, slot.Device);
            if (slot.SmartDevice != null)
                ReadSmart(slot.SmartDevice, slot.Device, rawNvme, notes);

            // The Windows provider can expose zero for drives with no endurance counter.
            if (slot.Device.Value("wear") == null && slot.Device.Value("windows-wear") is double wear)
                Health.Endurance(slot.Device, wear, Counters);

            string bus = BusName(slot.Bus);
            if (bus.Length > 0)
                slot.Device.Detail = "Bus: " + bus;
            var detail = slot.Device.Type is "SSD" or "NVMe SSD"
                ? "Rated write endurance is estimated by the drive or its storage provider."
                : "Health comes from reported errors, operating hours and failure indicators.";
            slot.Device.Detail = (slot.Device.Detail + Environment.NewLine + detail).Trim();
        }
        return physicalSlots.Select(slot => slot.Device);
    }

    private void DiscoverSmart(Dictionary<int, Slot> slots, bool rescan, List<string> notes)
    {
        try
        {
            if (!toolkitInitialized || rescan)
            {
                StorageManager.ReloadStorages();
                toolkitInitialized = true;
            }

            foreach (var storage in StorageManager.Storages.ToArray())
            {
                var slot = FindSlot(slots, Convert.ToDouble(storage.DriveNumber), storage.Model);
                if (slot == null) continue;
                string serial = storage.SerialNumber?.Trim() ?? "";
                if (slot.Serial.Length == 0) slot.Serial = serial;
                slot.SmartDevice = storage;
                if (slot.Bus == 0) slot.Bus = (int)storage.BusType;
                Capacity(slot.Device, Convert.ToDouble(storage.TotalSize), "DiskInfoToolkit");
            }
        }
        catch (Exception error) when (ProbeError.IsRecoverable(error))
        {
            notes.Add("The SMART toolkit could not enumerate drives. Windows storage counters and NVMe queries remain available.");
        }
    }

    private static Slot? FindSlot(Dictionary<int, Slot> slots, double? number, string name)
    {
        if (!(number >= 0 && number <= int.MaxValue)) return null;

        int index = (int)number!.Value;
        if (slots.TryGetValue(index, out var found)) return found;

        var device = new Device("disk-" + index, Component.Storage, name.Length > 0 ? name : "Physical disk " + index, WindowsInventory.Windows)
            { Number = index };
        return slots[index] = new Slot(device);
    }

    private static void ReadPhysicalDisks(List<Slot> slots)
    {
        int physicalIndex = 0;
        Query(StorageScope, "SELECT * FROM MSFT_PhysicalDisk", row =>
        {
            string name = String(row, "FriendlyName");
            if (name.Length == 0) name = "Physical drive";
            string serial = String(row, "SerialNumber");
            double? bytes = Number(row, "Size");
            int bus = (int)(Number(row, "BusType") ?? 0);
            var matched = slots.Where(slot => !slot.MatchedPhysicalDisk && slot.Device.Number.HasValue &&
                serial.Length > 0 && string.Equals(slot.Serial, serial, StringComparison.OrdinalIgnoreCase)).ToArray();
            // The provider's DeviceId can differ from the Win32 disk number, especially in storage pools.
            // Match only a uniquely reported serial with a compatible capacity.
            var slot = matched.Length == 1 && CompatibleSize(matched[0].Device, bytes) ? matched[0] : null;
            if (slot == null)
            {
                // A bridge may omit a serial in one provider. Use a unique model/capacity pair only
                // when at least one side has no serial and both providers identify the same bus.
                var byModel = slots.Where(candidate => !candidate.MatchedPhysicalDisk && candidate.Device.Number.HasValue &&
                    candidate.Bus == bus && (serial.Length == 0 || candidate.Serial.Length == 0) &&
                    bytes > 0 && candidate.Device.Value("capacity") > 0 && CompatibleSize(candidate.Device, bytes) &&
                    string.Equals(candidate.Device.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (byModel.Length == 1) slot = byModel[0];
            }
            if (slot == null)
            {
                slot = new Slot(new Device("physical-" + physicalIndex++, Component.Storage, name, WindowsInventory.Windows));
                slots.Add(slot);
            }

            slot.MatchedPhysicalDisk = true;
            if (slot.Bus == 0) slot.Bus = bus;
            var device = slot.Device;
            Capacity(device, bytes, WindowsInventory.Windows);
            device.Type = Number(row, "MediaType") switch { 3 => "HDD", 4 => "SSD", 5 => "Storage class memory", _ => "" };

            switch (Number(row, "HealthStatus"))
            {
                case 0: device.ReportedStatus = "Windows reports healthy"; break;
                case 1: device.Report(Level.Attention, "Windows storage health reports a warning."); break;
                case 2: device.Report(Level.Warning, "Windows storage health reports an unhealthy drive."); break;
            }

            if (row is ManagementObject disk)
                Query(StorageScope, "ASSOCIATORS OF {" + disk.Path.RelativePath +
                    "} WHERE AssocClass = MSFT_PhysicalDiskToStorageReliabilityCounter ResultClass = MSFT_StorageReliabilityCounter",
                    counters => ApplyCounters(counters, device));
        });
    }

    private static bool CompatibleSize(Device device, double? bytes)
    {
        double? size = device.Value("capacity") * 1e9;
        return !(size > 0 && bytes > 0) || Math.Abs(size!.Value - bytes!.Value) < 16 * 1024 * 1024;
    }

    private static void ApplyCounters(ManagementBaseObject row, Device device)
    {
        double? temperature = Number(row, "Temperature");
        if (temperature > 0 && temperature < 200)
            device.Measure("temperature", "Drive temperature", temperature, "°C", Counters);
        Counter(row, device, "PowerOnHours", "hours", "Power-on hours", "h");
        Counter(row, device, "StartStopCycleCount", "start-stop", "Start/stop cycles", "cycles");
        Counter(row, device, "LoadUnloadCycleCount", "load-cycles", "Load/unload cycles", "cycles");
        Counter(row, device, "ReadErrorsUncorrected", "read-errors", "Uncorrected read errors", "count");
        Counter(row, device, "WriteErrorsUncorrected", "write-errors", "Uncorrected write errors", "count");
        Counter(row, device, "ReadErrorsCorrected", "read-corrected", "Corrected read errors", "count", true);
        Counter(row, device, "WriteErrorsCorrected", "write-corrected", "Corrected write errors", "count", true);
        if (device.Value("read-errors") > 0 || device.Value("write-errors") > 0)
            device.Report(Level.Attention, "Windows has recorded uncorrected drive read or write errors.");

        var wear = Number(row, "Wear");
        if (wear > 0 && wear <= 100)
            device.Measure("windows-wear", "Windows wear counter", wear, "%", Counters, true);
    }

    private static void Counter(ManagementBaseObject row, Device device, string property, string key, string name,
        string unit, bool optional = false)
    {
        var value = Number(row, property);
        if (value >= 0 && value < uint.MaxValue)
            device.Measure(key, name, value, unit, Counters, optional);
    }

    private static void ReadSmart(Storage storage, Device device, bool rawNvme, List<string> notes)
    {
        try
        {
            storage.Update();
            var smart = storage.Smart;
            if (!rawNvme)
            {
                switch (smart.DiskStatus.ToString())
                {
                    case "Good": device.ReportedStatus = "SMART reports normal"; break;
                    case "Caution": device.Report(Level.Attention, "The SMART toolkit reports a caution for this drive."); break;
                    case "Bad": device.Report(Level.Warning, "The SMART toolkit reports a drive failure warning."); break;
                }

                if (smart.Temperature is int temp && temp >= -50 && temp <= 200)
                    device.Measure("temperature", "Drive temperature", temp, "°C", Smart);
                if (smart.Life is sbyte life && life >= 0 && life <= 100)
                    Health.Endurance(device, 100 - life, Smart);
                double hours = Math.Max(smart.MeasuredPowerOnHours, smart.DetectedPowerOnHours);
                if (hours > 0) device.Measure("hours", "Power-on hours", hours, "h", Smart);
                if (smart.PowerOnCount > 0) device.Measure("power-cycles", "Power cycles", smart.PowerOnCount, "cycles", Smart);
                if (smart.HostReads >= 0) device.Measure("read", "Host reads", smart.HostReads / 1000d, "TB", Smart);
                if (smart.HostWrites >= 0) device.Measure("written", "Host writes", smart.HostWrites / 1000d, "TB", Smart);
            }

            if (storage.IsNVMe) return;
            foreach (var attribute in smart.SmartAttributes)
            {
                int id = attribute.Info.ID;
                ulong raw = attribute.Attribute.RawValueULong;
                device.Attributes.Add(string.Format(CultureInfo.InvariantCulture,
                    "{0:X2}  {1}  |  raw 0x{2:X}  |  threshold {3}", id, attribute.Info.Name, raw,
                    attribute.Attribute.Threshold));
                if (device.Type == "HDD" && id is 5 or 197 or 198)
                {
                    string name = id == 5 ? "Reallocated sectors" : id == 197 ? "Pending sectors" : "Offline uncorrectable sectors";
                    device.Measure("ata-" + id, name + " (SMART raw)", raw, "count", Smart);
                    if (raw > 0) device.Report(Level.Attention, name + " reported by SMART.");
                }
            }
        }
        catch (Exception error) when (ProbeError.IsRecoverable(error))
        {
            notes.Add("A SMART read was unavailable for " + device.Name + ".");
        }
    }

    private static void Capacity(Device device, double? bytes, string source)
    {
        if (bytes > 0 && device.Value("capacity") == null)
            device.Measure("capacity", "Capacity", bytes / 1e9, "GB", source);
    }

    private static string BusName(int bus) => bus switch
    {
        1 => "SCSI", 2 => "ATAPI", 3 => "ATA", 4 => "IEEE 1394", 6 => "Fibre Channel", 7 => "USB",
        8 => "RAID", 9 => "iSCSI", 10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC",
        14 or 15 => "Virtual", 16 => "Storage Spaces", 17 => "NVMe", 18 => "SCM", 19 => "UFS", _ => ""
    };
}

internal static class NativeNvme
{
    private const uint QueryStorageProperty = 0x002D1400;
    private const int HeaderSize = 8;
    private const int ProtocolSize = 40;

    public static bool TryRead(int index, Device drive)
    {
        using var handle = CreateFile(@"\\.\PhysicalDrive" + index.ToString(CultureInfo.InvariantCulture),
            0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid) return false;

        // Prefer the namespace log and try the controller log if the driver only exposes that form.
        foreach (int property in new[] { 50, 49 })
        {
            var output = new byte[HeaderSize + ProtocolSize + NvmeLog.Length];
            var query = new int[output.Length / sizeof(int)];
            query[0] = property;
            query[2] = 3; // NVMe protocol.
            query[3] = 2; // Log page data.
            query[4] = 2; // SMART / health log page.
            query[6] = ProtocolSize;
            query[7] = NvmeLog.Length;
            if (!DeviceIoControl(handle, QueryStorageProperty, query, output.Length, output,
                    output.Length, out int count, IntPtr.Zero) || count < HeaderSize + ProtocolSize)
                continue;

            int offset = BitConverter.ToInt32(output, 24);
            int length = BitConverter.ToInt32(output, 28);
            if (offset >= ProtocolSize && offset <= count - HeaderSize - NvmeLog.Length &&
                length >= NvmeLog.Length && BitConverter.ToInt32(output, 8) == 3 &&
                BitConverter.ToInt32(output, 12) == 2 && NvmeLog.Apply(drive, output, HeaderSize + offset))
                return true;
        }
        return false;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint sharing,
        IntPtr securityAttributes, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, [In] int[] input,
        int inputSize, [Out] byte[] output, int outputSize, out int returned, IntPtr overlapped);
}
