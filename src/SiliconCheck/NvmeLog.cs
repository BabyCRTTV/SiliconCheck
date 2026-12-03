using System;
using System.Numerics;

namespace SiliconCheck;

internal static class NvmeLog
{
    internal const string Source = "NVMe SMART log";
    internal const int Length = 512;

    public static bool Apply(Device drive, byte[] log, int offset)
    {
        if (offset < 0 || offset > log.Length - Length)
            return false;

        int kelvin = Word(log, offset + 1);
        int critical = log[offset];
        int spare = log[offset + 3];
        int threshold = log[offset + 4];
        int used = log[offset + 5];
        double readBytes = Counter(log, offset + 32) * 512_000;
        double writeBytes = Counter(log, offset + 48) * 512_000;
        double hours = Counter(log, offset + 128);
        double mediaErrors = Counter(log, offset + 160);

        // Empty responses from a bridge or virtual device don't establish a healthy, unused SSD.
        if (kelvin == 0 && critical == 0 && spare == 0 && threshold == 0 && used == 0 &&
            hours == 0 && readBytes == 0 && writeBytes == 0 && mediaErrors == 0)
            return false;

        drive.Type = "NVMe SSD";
        drive.Source = Source;
        drive.ReportedStatus = critical == 0 ? "SMART reports normal" : "SMART warning";
        drive.Measure("temperature", "Composite temperature", Celsius(kelvin), "°C", Source);
        for (int index = 0; index < 8; index++)
            drive.Measure("nvme-temp-" + index, "Temperature sensor " + (index + 1),
                Celsius(Word(log, offset + 200 + 2 * index)), "°C", Source);

        drive.Measure("spare", "Available spare", spare <= 100 ? spare : null, "%", Source);
        drive.Measure("spare-threshold", "Available spare threshold", threshold <= 100 ? threshold : null, "%", Source);
        Health.Endurance(drive, used, Source);
        drive.Measure("read", "Host reads", readBytes / 1e12, "TB", Source);
        drive.Measure("written", "Host writes", writeBytes / 1e12, "TB", Source);
        drive.Measure("hours", "Power-on hours", hours, "h", Source);
        drive.Measure("power-cycles", "Power cycles", Counter(log, offset + 112), "cycles", Source);
        drive.Measure("unsafe-shutdowns", "Unsafe shutdowns", Counter(log, offset + 144), "count", Source);
        drive.Measure("media-errors", "Media and data integrity errors", mediaErrors, "count", Source);
        drive.Measure("error-log", "Error-information log entries", Counter(log, offset + 176), "count", Source, true);
        drive.Measure("warning-temp-minutes", "Time above warning temperature", Dword(log, offset + 192), "min", Source, true);
        drive.Measure("critical-temp-minutes", "Time above critical temperature", Dword(log, offset + 196), "min", Source, true);
        drive.Attributes.Add("NVMe critical warning bits: 0x" + critical.ToString("X2"));

        if (mediaErrors > 0)
            drive.Report(Level.Attention, "The drive has logged media or data integrity errors.");
        if (spare <= 100 && threshold <= 100 && spare < threshold)
            drive.Report(Level.Warning, "Available spare is below the drive's stated threshold.");
        if (critical != 0)
            drive.Report(Level.Warning, "NVMe critical warning: " + WarningText(critical));
        return true;
    }

    private static string WarningText(int bits)
    {
        string[] meanings = { "low spare", "temperature threshold", "degraded reliability",
            "media in read-only mode", "volatile-memory backup failure", "persistent-memory region warning" };
        var reported = new System.Collections.Generic.List<string>();
        for (int index = 0; index < meanings.Length; index++)
            if ((bits & (1 << index)) != 0)
                reported.Add(meanings[index]);
        if ((bits & 0xC0) != 0)
            reported.Add("additional controller warning");
        return string.Join(", ", reported);
    }

    private static int Word(byte[] bytes, int offset) => bytes[offset] | (bytes[offset + 1] << 8);
    private static uint Dword(byte[] bytes, int offset) => BitConverter.ToUInt32(bytes, offset);
    private static double? Celsius(int kelvin) => kelvin >= 173 && kelvin <= 473 ? kelvin - 273.15 : null;

    private static double Counter(byte[] bytes, int offset)
    {
        // BigInteger expects little-endian signed input. The extra zero preserves the unsigned 128-bit counter.
        var unsigned = new byte[17];
        Array.Copy(bytes, offset, unsigned, 0, 16);
        return (double)new BigInteger(unsigned);
    }
}
