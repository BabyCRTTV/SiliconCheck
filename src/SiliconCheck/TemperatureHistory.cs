using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace SiliconCheck;

internal sealed class TemperatureHistory
{
    private const int SampleLimit = 120;
    private sealed class Series
    {
        public Queue<(DateTime Time, double Value)> Points { get; } = new(SampleLimit);
        public double Minimum { get; set; } = double.PositiveInfinity;
        public double Maximum { get; set; } = double.NegativeInfinity;
    }

    private readonly Dictionary<string, Series> series = new();

    public void Add(Snapshot snapshot)
    {
        foreach (var device in snapshot.Devices)
            foreach (var reading in device.Readings.Values.Where(item => item.IsTemperature))
            {
                var key = device.Id + "|" + reading.Key;
                if (!series.TryGetValue(key, out var values))
                    series[key] = values = new Series();
                while (values.Points.Count >= SampleLimit) values.Points.Dequeue();
                values.Points.Enqueue((snapshot.Time, reading.Value));
                values.Minimum = Math.Min(values.Minimum, reading.Value);
                values.Maximum = Math.Max(values.Maximum, reading.Value);
            }
    }

    public (DateTime Time, double Value)[] Get(string key) =>
        series.TryGetValue(key, out var values) ? values.Points.ToArray() : Array.Empty<(DateTime, double)>();

    public (double Minimum, double Maximum) Range(string key, double current) =>
        series.TryGetValue(key, out var values) ? (values.Minimum, values.Maximum) : (current, current);

    public void Clear() => series.Clear();
}

internal sealed class TemperaturePlot : Control
{
    private (DateTime Time, double Value)[] points = Array.Empty<(DateTime, double)>();
    private Reading? selected;
    private bool useFahrenheit;
    private string title = "";

    public TemperaturePlot()
    {
        DoubleBuffered = true;
        BackColor = Color.White;
        AccessibleName = "Session temperature history";
    }

    public void Set(string label, Reading? reading, (DateTime Time, double Value)[] values, bool fahrenheit)
    {
        points = values;
        selected = reading;
        useFahrenheit = fahrenheit;
        title = label;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var graphics = e.Graphics;
        int axis = Math.Max(LogicalToDeviceUnits(77), Font.Height * 5);
        int tickHeight = Font.Height + LogicalToDeviceUnits(2);
        var plot = new Rectangle(axis, LogicalToDeviceUnits(36),
            Width - axis - LogicalToDeviceUnits(23), Height - LogicalToDeviceUnits(64));
        using var frame = new Pen(Color.FromArgb(193, 204, 214));
        using var line = new Pen(Color.FromArgb(0, 113, 97), 2);
        using var font = new Font(Font, FontStyle.Bold);

        string header = selected == null ? "Select a temperature to view its session history." : title;
        TextRenderer.DrawText(graphics, header, font, new Rectangle(LogicalToDeviceUnits(10), LogicalToDeviceUnits(5),
            Width - LogicalToDeviceUnits(20), Font.Height + LogicalToDeviceUnits(6)), ForeColor,
            TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);
        if (selected == null || points.Length == 0 || plot.Width < 70 || plot.Height < 24)
            return;

        double low = Math.Min(points.Min(point => point.Value), points[0].Value - 1);
        double high = Math.Max(points.Max(point => point.Value), points[0].Value + 1);
        TimeSpan duration = points.Last().Time - points[0].Time;
        double seconds = Math.Max(1, duration.TotalSeconds);

        for (int step = 0; step <= 2; step++)
        {
            int y = plot.Top + step * plot.Height / 2;
            graphics.DrawLine(frame, plot.Left, y, plot.Right, y);
            TextRenderer.DrawText(graphics, selected.Format(high - (high - low) * step / 2, useFahrenheit),
                Font, new Rectangle(3, y - tickHeight / 2, axis - LogicalToDeviceUnits(10), tickHeight), ForeColor, TextFormatFlags.Right);
        }

        var locations = points.Select(point => new PointF(
            plot.Left + (float)((point.Time - points[0].Time).TotalSeconds / seconds) * plot.Width,
            plot.Bottom - (float)((point.Value - low) / (high - low)) * plot.Height)).ToArray();
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        if (locations.Length > 1) graphics.DrawLines(line, locations);
        using var marker = new SolidBrush(line.Color);
        graphics.FillEllipse(marker, locations.Last().X - 2, locations.Last().Y - 2, 4, 4);
        string time = points[0].Time.ToString("T");
        if (points.Length > 1) time += "   –   " + points.Last().Time.ToString("T");
        TextRenderer.DrawText(graphics, time, Font, new Point(plot.Left, plot.Bottom + LogicalToDeviceUnits(8)), ForeColor);
    }
}
