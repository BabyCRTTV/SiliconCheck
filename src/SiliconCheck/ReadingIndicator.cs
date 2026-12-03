using System;
using System.Drawing;

namespace SiliconCheck;

internal enum IndicatorTone { Neutral, Green, Amber, Red }

internal readonly struct ReadingIndicator
{
    public ReadingIndicator(IndicatorTone tone, string value, string caption, string hint = "")
    {
        Tone = tone;
        Value = value;
        Caption = caption;
        Hint = hint.Length == 0 ? caption : hint;
    }

    public IndicatorTone Tone { get; }
    public string Value { get; }
    public string Caption { get; }
    public string Hint { get; }

    public static ReadingIndicator Unavailable { get; } = new(IndicatorTone.Neutral, "—", "Unavailable");

    public static ReadingIndicator ForTemperature(Device device, Reading? reading, bool fahrenheit)
    {
        if (reading == null) return Unavailable;

        string value = reading.Format(reading.Value, fahrenheit);
        if (!IsMeasuredTemperature(reading))
            return new ReadingIndicator(IndicatorTone.Neutral, value, "Reference reading", reading.Name);

        bool junction = reading.Name.IndexOf("hot spot", StringComparison.OrdinalIgnoreCase) >= 0 ||
            reading.Name.IndexOf("hotspot", StringComparison.OrdinalIgnoreCase) >= 0 ||
            reading.Name.IndexOf("junction", StringComparison.OrdinalIgnoreCase) >= 0;
        var (warm, high) = device.Component switch
        {
            Component.Processor => (80, 95),
            Component.Graphics when junction => (90, 105),
            Component.Graphics => (75, 90),
            Component.Storage when device.Type == "HDD" => (45, 55),
            Component.Storage => (55, 70),
            Component.Battery => (38, 45),
            _ => (65, 80)
        };

        var (tone, caption) = reading.Value >= high ? (IndicatorTone.Red, "High range") :
            reading.Value >= warm ? (IndicatorTone.Amber, "Warm range") : (IndicatorTone.Green, "Lower range");
        string hint = reading.Name + Environment.NewLine +
            $"Display bands: warm from {reading.Format(warm, fahrenheit)}, high from {reading.Format(high, fahrenheit)}.";
        return new ReadingIndicator(tone, value, caption, hint);
    }

    public static bool IsMeasuredTemperature(Reading reading) => reading.IsTemperature &&
        reading.Name.IndexOf("distance to", StringComparison.OrdinalIgnoreCase) < 0 &&
        reading.Name.IndexOf("threshold", StringComparison.OrdinalIgnoreCase) < 0 &&
        !reading.Name.StartsWith("Warning Temperature", StringComparison.OrdinalIgnoreCase) &&
        !reading.Name.StartsWith("Critical Temperature", StringComparison.OrdinalIgnoreCase);

    public static ReadingIndicator ForHealth(Device device)
    {
        string status = Health.Status(device);
        device.Readings.TryGetValue("endurance", out var endurance);
        device.Readings.TryGetValue("retained", out var retained);
        var metric = endurance ?? retained;
        string metricCaption = endurance != null ? "endurance left" : "capacity retained";
        string? percentage = metric?.Format(metric.Value, false);
        string? summary = percentage == null ? null : percentage + " " + metricCaption;

        return status switch
        {
            "Warning" or "SMART warning" => new ReadingIndicator(IndicatorTone.Red, "Warning",
                summary ?? "See device details", status),
            "Attention" => new ReadingIndicator(IndicatorTone.Amber, "Attention",
                summary ?? "See device details", status),
            "SMART reports normal" or "Windows reports healthy" => new ReadingIndicator(IndicatorTone.Green, "Healthy",
                summary ?? status, summary == null ? status : status + Environment.NewLine + summary),
            _ when percentage != null => new ReadingIndicator(IndicatorTone.Neutral, percentage,
                endurance != null ? "Endurance left" : "Capacity retained", metric!.Name),
            _ => Unavailable
        };
    }

    public static (Color Background, Color Text, Color Accent) Colors(IndicatorTone tone) => tone switch
    {
        IndicatorTone.Green => (Color.FromArgb(225, 243, 232), Color.FromArgb(24, 74, 50), Color.FromArgb(86, 148, 109)),
        IndicatorTone.Amber => (Color.FromArgb(255, 240, 207), Color.FromArgb(110, 65, 13), Color.FromArgb(184, 129, 45)),
        IndicatorTone.Red => (Color.FromArgb(250, 226, 226), Color.FromArgb(123, 38, 43), Color.FromArgb(183, 90, 94)),
        _ => (Color.FromArgb(233, 239, 243), Color.FromArgb(54, 78, 96), Color.FromArgb(147, 165, 181))
    };
}
