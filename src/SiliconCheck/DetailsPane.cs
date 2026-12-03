using System;
using System.Drawing;
using System.Windows.Forms;

namespace SiliconCheck;

internal sealed class DetailsPane : TableLayoutPanel
{
    private readonly Label title = TextLabel(new Font("Tahoma", 11, FontStyle.Bold));
    private readonly Label subtitle = TextLabel();
    private readonly IndicatorBox temperature = new("Temperature");
    private readonly IndicatorBox health = new("Health");
    private readonly TemperaturePlot plot = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 2) };
    private readonly TextBox description = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = true,
        ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = Color.White,
        Margin = Padding.Empty, AccessibleName = "Selected item readings and source notes"
    };
    private readonly ToolTip toolTip = new();
    private string? selectedKey;
    private bool sizingRows;

    private static int LineHeight(Label label) => Math.Max(label.Font.Height,
        TextRenderer.MeasureText("Ag", label.Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Height);

    private static int WrappedHeight(Label label, int width) => Math.Min(2 * LineHeight(label),
        Math.Max(LineHeight(label), TextRenderer.MeasureText(label.Text, label.Font,
            new Size(Math.Max(1, width), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height));

    public string ItemTitle => title.Text;
    public Color TemperatureColor => temperature.BackColor;
    public Color HealthColor => health.BackColor;
    public bool ShowsHistory => plot.Visible;
    public bool IndicatorCaptionsFit => temperature.CaptionFits && health.CaptionFits;

    public DetailsPane()
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        Padding = new Padding(10, 8, 10, 8);
        BorderStyle = BorderStyle.FixedSingle;
        BackColor = Color.White;
        ForeColor = Color.FromArgb(15, 38, 63);
        AccessibleName = "Selected item details";
        ColumnCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        RowCount = 4;
        RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
        RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var heading = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 1, RowCount = 2 };
        heading.RowStyles.Add(new RowStyle(SizeType.Percent, 57));
        heading.RowStyles.Add(new RowStyle(SizeType.Percent, 43));
        subtitle.ForeColor = Color.FromArgb(76, 98, 114);
        heading.Controls.Add(title, 0, 0);
        heading.Controls.Add(subtitle, 0, 1);

        var indicators = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
        indicators.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        indicators.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        indicators.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        temperature.Margin = new Padding(0, 2, 4, 1);
        health.Margin = new Padding(4, 2, 0, 1);
        indicators.Controls.Add(temperature, 0, 0);
        indicators.Controls.Add(health, 1, 0);

        var readingArea = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 0),
            Padding = new Padding(0, 8, 0, 0), BackColor = Color.White };
        readingArea.Paint += (_, e) =>
        {
            using var line = new Pen(Color.FromArgb(211, 221, 227));
            e.Graphics.DrawLine(line, 0, 0, readingArea.Width, 0);
        };
        readingArea.Controls.Add(description);

        Controls.Add(heading, 0, 0);
        Controls.Add(indicators, 0, 1);
        Controls.Add(plot, 0, 2);
        Controls.Add(readingArea, 0, 3);
        ShowEmpty("Waiting for the first scan…");
    }

    public void ShowItem(string key, string name, string context, ReadingIndicator temperatureValue,
        ReadingIndicator healthValue, string detailText)
    {
        bool sameItem = selectedKey == key;
        selectedKey = key;
        title.Text = name;
        subtitle.Text = context;
        SetHint(toolTip, title, name);
        SetHint(toolTip, subtitle, context);
        temperature.Set(temperatureValue, toolTip);
        health.Set(healthValue, toolTip);

        if (!sameItem || description.Text != detailText)
        {
            int caret = sameItem ? description.SelectionStart : 0;
            description.Text = detailText;
            description.SelectionStart = Math.Min(caret, detailText.Length);
            if (!sameItem) description.ScrollToCaret();
        }
        PerformLayout();
    }

    public void ShowEmpty(string message)
    {
        ShowItem("", "Device details", "", ReadingIndicator.Unavailable, ReadingIndicator.Unavailable, message);
        SetHistory(null, Array.Empty<(DateTime, double)>(), false);
    }

    public void SetHistory(Reading? reading, (DateTime Time, double Value)[] points, bool fahrenheit)
    {
        plot.Visible = reading != null;
        if (reading != null) plot.Set("Session history", reading, points, fahrenheit);
        PerformLayout();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (sizingRows) return;
        if (RowStyles.Count == 4)
        {
            sizingRows = true;
            try
            {
                int width = ClientSize.Width - Padding.Horizontal;
                int headingHeight = WrappedHeight(title, width) + LineHeight(subtitle) + LogicalToDeviceUnits(14);
                int tileWidth = width / 2 - Math.Max(temperature.Margin.Horizontal, health.Margin.Horizontal);
                int boxHeight = Math.Max(temperature.RequiredHeight(tileWidth), health.RequiredHeight(tileWidth));
                SetRowHeight(0, headingHeight);
                SetRowHeight(1, boxHeight + temperature.Margin.Vertical);
                SetRowHeight(2, plot.Visible ? LogicalToDeviceUnits(136) : 0);
            }
            finally { sizingRows = false; }
        }
        base.OnLayout(e);
    }

    private void SetRowHeight(int row, int height)
    {
        if (RowStyles[row].Height != height) RowStyles[row].Height = height;
    }

    private static void SetHint(ToolTip toolTip, Control control, string hint)
    {
        if (toolTip.GetToolTip(control) != hint) toolTip.SetToolTip(control, hint);
    }

    private static Label TextLabel(Font? font = null) => new()
    {
        Dock = DockStyle.Fill, AutoEllipsis = true, UseMnemonic = false, Font = font,
        Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing) toolTip.Dispose();
        base.Dispose(disposing);
    }

    private sealed class IndicatorBox : Panel
    {
        private readonly Label label = TextLabel();
        private readonly Label value = TextLabel(new Font("Tahoma", 13, FontStyle.Bold));
        private readonly Label caption = TextLabel();
        private Color edge;

        public IndicatorBox(string name)
        {
            AccessibleName = name;
            Dock = DockStyle.Fill;
            Padding = new Padding(10, 4, 6, 4);
            label.Text = name;
            caption.AutoEllipsis = false;
            foreach (var item in new[] { label, value, caption })
            {
                item.Dock = DockStyle.None;
                Controls.Add(item);
            }
        }

        public bool CaptionFits => DisplayRectangle.Contains(caption.Bounds) && caption.Height >= WrappedHeight(caption, caption.Width);

        public int RequiredHeight(int width) => Padding.Vertical + LineHeight(label) + LineHeight(value) +
            WrappedHeight(caption, width - Padding.Horizontal) + LogicalToDeviceUnits(16);

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            var inside = DisplayRectangle;
            int labelHeight = LineHeight(label) + LogicalToDeviceUnits(2);
            int captionHeight = WrappedHeight(caption, inside.Width) + LogicalToDeviceUnits(2);
            label.SetBounds(inside.Left, inside.Top, inside.Width, labelHeight);
            value.SetBounds(inside.Left, label.Bottom, inside.Width, Math.Max(LineHeight(value), inside.Height - labelHeight - captionHeight));
            caption.SetBounds(inside.Left, value.Bottom, inside.Width, captionHeight);
        }

        public void Set(ReadingIndicator indicator, ToolTip toolTip)
        {
            var colors = ReadingIndicator.Colors(indicator.Tone);
            BackColor = colors.Background;
            ForeColor = colors.Text;
            edge = colors.Accent;
            value.Text = indicator.Value;
            caption.Text = indicator.Caption;
            foreach (Control child in Controls) SetHint(toolTip, child, indicator.Hint);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Width < 2 || Height < 2) return;
            using var outline = new Pen(edge);
            using var accent = new SolidBrush(edge);
            e.Graphics.DrawRectangle(outline, 0, 0, Width - 1, Height - 1);
            e.Graphics.FillRectangle(accent, 0, 0, Math.Max(3, DeviceDpi / 32), Height);
        }
    }
}
