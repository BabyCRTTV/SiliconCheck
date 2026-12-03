using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace SiliconCheck;

internal static class Reports
{
    public static void Save(Snapshot snapshot, string path, bool asJson)
    {
        using var stream = File.Create(path);
        if (asJson)
        {
            var data = new
            {
                Timestamp = snapshot.Time.ToString("O", CultureInfo.InvariantCulture),
                snapshot.Demo,
                snapshot.Notes,
                Devices = snapshot.Devices.Select(device => new
                {
                    Component = device.Component.ToString(),
                    device.Name,
                    device.Type,
                    device.Number,
                    device.Detail,
                    Status = Health.Status(device),
                    device.Source,
                    Notices = device.Notices.Select(notice => new { Level = notice.Level.ToString(), notice.Message }).ToArray(),
                    Readings = device.Readings.Values.Select(reading => new
                    {
                        reading.Name, reading.Value, reading.Unit, reading.Source
                    }).ToArray(),
                    SmartAttributes = device.Attributes.ToArray()
                }).ToArray()
            };
            // A typed dictionary is unnecessary here. The exported shape is local and contains only projected fields.
            WriteJson(stream, data);
            return;
        }

        using var writer = new StreamWriter(stream, new UTF8Encoding(true));
        writer.WriteLine("Timestamp,Demo,Component,Device,Disk number,Status,Reading,Value,Unit,Source");
        string time = snapshot.Time.ToString("O", CultureInfo.InvariantCulture);
        string demo = snapshot.Demo ? "yes" : "no";
        foreach (var device in snapshot.Devices)
        {
            var disk = device.Number?.ToString(CultureInfo.InvariantCulture) ?? "";
            var prefix = new[] { time, demo, device.Component.ToString(), device.Name, disk, Health.Status(device) };
            if (device.Readings.Count == 0)
                WriteRow(writer, prefix, "", "", "", device.Source);
            foreach (var reading in device.Readings.Values)
                WriteRow(writer, prefix, reading.Name, reading.Value.ToString("R", CultureInfo.InvariantCulture),
                    reading.Unit, reading.Source);
            foreach (var notice in device.Notices)
                WriteRow(writer, prefix, notice.Level.ToString(), notice.Message, "", device.Source);
            foreach (var attribute in device.Attributes)
                WriteRow(writer, prefix, "SMART detail", attribute, "", device.Source);
        }
        foreach (string note in snapshot.Notes)
            WriteRow(writer, new[] { time, demo, "System", "", "", "" }, "Source note", note, "", "");
    }

    private static void WriteRow(TextWriter writer, string[] prefix, params string[] cells) =>
        writer.WriteLine(string.Join(",", prefix.Concat(cells).Select(Quote)));

    private static string Quote(string text)
    {
        string trimmed = text.TrimStart();
        bool number = double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
        if (!number && trimmed.Length > 0 && "=+-@".Contains(trimmed[0]))
            text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    private static void WriteJson(Stream stream, object value)
    {
        var serializer = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        using var text = new StreamWriter(stream, new UTF8Encoding(false), 4096, true);
        text.Write(serializer.Serialize(value));
    }
}
