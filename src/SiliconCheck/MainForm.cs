using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SiliconCheck;

internal sealed class MainForm : Form
{
    private static readonly Color Ink = Color.FromArgb(15, 38, 63);
    private static readonly Color PanelGray = Color.FromArgb(235, 238, 239);
    private static readonly Color Navy = Color.FromArgb(15, 47, 79);
    private const string Missing = "—";
    private readonly bool demo;
    private readonly string? smokeFile;
    private readonly Preferences preferences;
    private readonly LiveSensors sensors = new();
    private readonly WindowsInventory windows = new();
    private readonly TemperatureHistory history = new();
    private readonly Timer clock = new() { Interval = 500 };
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    private readonly TextBox search = new() { Width = 158, AccessibleName = "Filter current tab" };
    private readonly Label headline = new();
    private readonly Label counts = new();
    private readonly ToolStripStatusLabel state = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel time = new();
    private readonly Button pauseButton = ButtonFor("Pause");
    private readonly MonitorTable[] grids =
    {
        new(("Component", 86), ("Device", 205), ("Reading", 104), ("Status", 94)),
        new(("Device", 158), ("Sensor", 139), ("Current", 64), ("Min", 64), ("Max", 64), ("Source", 116)),
        new(("Graphics adapter", 172), ("Peak sensor", 73), ("Core load", 65), ("Source", 112)),
        new(("Drive", 161), ("Type", 67), ("Endurance", 75), ("Temp.", 58), ("Hours", 57), ("Status", 99)),
        new(("Component", 81), ("Device", 164), ("Reading", 105), ("Source", 110))
    };
    private readonly DetailsPane details = new();
    private Snapshot live = new(Array.Empty<Device>(), Array.Empty<string>());
    private Snapshot inventory = new(Array.Empty<Device>(), Array.Empty<string>());
    private Snapshot? current;
    private Task<Snapshot>? liveTask;
    private Task<Snapshot>? inventoryTask;
    private DateTime nextLive;
    private DateTime nextInventory;
    private bool refreshLive = true;
    private bool refreshInventory = true;
    private bool rescanLive;
    private bool rescanInventory;
    private bool paused;
    private bool paintingRows;
    private bool checkingUpdates;
    private bool finishingSmoke;
    private bool closing;
    private readonly DateTime showUpdatedUntil;

    public MainForm(bool demo, string? smokeFile, bool updated)
    {
        SuspendLayout();
        this.demo = demo;
        this.smokeFile = smokeFile;
        showUpdatedUntil = updated ? DateTime.UtcNow.AddSeconds(20) : DateTime.MinValue;
        preferences = demo || smokeFile != null ? new Preferences() : Preferences.Read();
        Text = "SiliconCheck";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        ClientSize = new Size(1024, 600);
        MinimumSize = new Size(716, 490);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        Font = SystemFonts.MessageBoxFont;
        ForeColor = Ink;
        BackColor = PanelGray;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        root.Controls.Add(MakeHeader(), 0, 0);
        root.Controls.Add(MakeToolbar(), 0, 1);
        BuildTabs();
        root.Controls.Add(MakeWorkspace(), 0, 2);

        var status = new StatusStrip { Dock = DockStyle.Fill, SizingGrip = true, Margin = Padding.Empty, BackColor = PanelGray };
        status.Items.AddRange(new ToolStripItem[] { state, time });
        root.Controls.Add(status, 0, 3);
        Controls.Add(root);
        MainMenuStrip = MakeMenu();
        Controls.Add(MainMenuStrip);

        clock.Tick += (_, _) => Pump();
        search.TextChanged += (_, _) => Render();
        tabs.SelectedIndexChanged += (_, _) => Render();
        Shown += (_, _) =>
        {
            var area = Screen.FromControl(this).WorkingArea;
            MinimumSize = new Size(Math.Min(MinimumSize.Width, area.Width), Math.Min(MinimumSize.Height, area.Height));
            if (Width > area.Width || Height > area.Height)
            {
                Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
                Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
            }
            clock.Start();
            Pump();
        };
        SetStatus();
        ResumeLayout();
    }

    public bool SmokeFailed { get; private set; }

    private Control MakeHeader()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Navy, Margin = Padding.Empty,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 2,
            Padding = new Padding(14, 7, 10, 7) };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var icon = new PictureBox { Anchor = AnchorStyles.Left, Size = new Size(36, 36), Margin = new Padding(0, 0, 12, 0),
            SizeMode = PictureBoxSizeMode.Zoom, Image = Icon?.ToBitmap(), AccessibleName = "SiliconCheck" };
        headline.Text = demo ? "Hardware health  /  Demo" : "Hardware health";
        headline.AutoSize = true;
        headline.Margin = Padding.Empty;
        headline.Font = new Font("Tahoma", 15, FontStyle.Bold);
        headline.ForeColor = Color.White;
        counts.Text = "Reading system information…";
        counts.AutoSize = true;
        counts.Margin = new Padding(1, 1, 0, 0);
        counts.ForeColor = Color.FromArgb(184, 215, 230);
        panel.Controls.Add(icon, 0, 0);
        panel.SetRowSpan(icon, 2);
        panel.Controls.Add(headline, 1, 0);
        panel.Controls.Add(counts, 1, 1);
        return panel;
    }

    private Control MakeToolbar()
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(9, 5, 8, 3),
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
            Margin = Padding.Empty, BackColor = PanelGray };
        var refreshButton = ButtonFor("Refresh");
        refreshButton.Click += (_, _) => RequestRefresh(false);
        pauseButton.Click += (_, _) => TogglePause();
        var exportButton = ButtonFor("Export…");
        exportButton.Click += (_, _) => Export();
        var updateButton = ButtonFor("Updates");
        updateButton.Click += async (_, _) => await CheckUpdates();
        var filterLabel = new Label { Text = "Filter", AutoSize = true, Margin = new Padding(13, 8, 2, 0) };
        search.Margin = new Padding(4, 4, 0, 0);
        bar.Controls.AddRange(new Control[] { refreshButton, pauseButton, exportButton, updateButton, filterLabel, search });
        return bar;
    }

    private void BuildTabs()
    {
        string[] names = { "Overview", "Temperatures", "Graphics", "Storage", "Other Hardware" };
        for (int index = 0; index < names.Length; index++)
        {
            var page = new TabPage(names[index]) { BackColor = PanelGray, Padding = new Padding(7) };
            grids[index].AccessibleName = names[index] + " readings";
            grids[index].CurrentCellChanged += (_, _) => ShowSelection();
            page.Controls.Add(grids[index]);
            tabs.TabPages.Add(page);
        }
    }

    private Control MakeWorkspace()
    {
        var split = new SplitContainer
        {
            Size = new Size(1006, 440), Dock = DockStyle.Fill, Margin = new Padding(9, 0, 9, 6),
            SplitterWidth = 8, SplitterDistance = 610, Panel1MinSize = 352, Panel2MinSize = 278,
            FixedPanel = FixedPanel.None, AccessibleName = "Hardware list and selected item details"
        };
        tabs.Multiline = true;
        split.Panel1.Controls.Add(tabs);
        split.Panel2.Padding = new Padding(0, 24, 0, 4);
        split.Panel2.Controls.Add(details);
        tabs.Layout += (_, _) =>
        {
            var padding = new Padding(0, tabs.DisplayRectangle.Top, 0, LogicalToDeviceUnits(3));
            if (split.Panel2.Padding != padding) split.Panel2.Padding = padding;
        };
        return split;
    }

    private MenuStrip MakeMenu()
    {
        var menu = new MenuStrip { RenderMode = ToolStripRenderMode.System, BackColor = PanelGray, ForeColor = Ink };
        var file = new ToolStripMenuItem("&File");
        file.DropDownItems.Add(Item("&Export report…", Export, Keys.Control | Keys.S));
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add(Item("E&xit", Close, Keys.Alt | Keys.F4));

        var view = new ToolStripMenuItem("&View");
        view.DropDownItems.Add(Item("&Refresh", () => RequestRefresh(false), Keys.F5));
        view.DropDownItems.Add(Item("Re&scan hardware", () => RequestRefresh(true), Keys.Control | Keys.R));
        view.DropDownItems.Add(Item("&Pause / resume", TogglePause, Keys.Control | Keys.P));
        view.DropDownItems.Add(Item("Reset temperature &history", () =>
        {
            history.Clear();
            if (current != null) history.Add(current);
            Render();
        }));

        var options = new ToolStripMenuItem("&Options");
        var interval = new ToolStripMenuItem("Refresh &interval");
        foreach (int seconds in new[] { 2, 5, 15, 30 })
        {
            var item = new ToolStripMenuItem(seconds + " seconds") { Checked = preferences.Seconds == seconds };
            item.Click += (_, _) =>
            {
                foreach (ToolStripMenuItem other in interval.DropDownItems) other.Checked = other == item;
                preferences.Seconds = seconds;
                nextLive = DateTime.UtcNow.AddSeconds(seconds);
                SavePreferences();
                SetStatus();
            };
            interval.DropDownItems.Add(item);
        }
        options.DropDownItems.Add(interval);
        options.DropDownItems.Add(Toggle("Show temperatures in °&F", preferences.Fahrenheit, value =>
        {
            preferences.Fahrenheit = value;
            SavePreferences();
            Render();
        }));
        options.DropDownItems.Add(Toggle("Show &advanced readings and raw SMART", preferences.ShowExtra, value =>
        {
            preferences.ShowExtra = value;
            SavePreferences();
            Render();
        }));
        options.DropDownItems.Add(Toggle("Read external &cooling and power sensors", preferences.ExternalSensors, value =>
        {
            preferences.ExternalSensors = value;
            SavePreferences();
            RequestRefresh(true);
        }));
        options.DropDownItems.Add(new ToolStripSeparator());
        var elevated = Item("Restart as &administrator…", RestartElevated);
        elevated.Enabled = !demo && !IsElevated();
        options.DropDownItems.Add(elevated);

        var help = new ToolStripMenuItem("&Help");
        var updates = new ToolStripMenuItem("Check for &updates…");
        updates.Click += async (_, _) => await CheckUpdates();
        help.DropDownItems.Add(updates);
        help.DropDownItems.Add(Item("&Sensor access…", SensorAccess));
        help.DropDownItems.Add(Item("Project &website", () => OpenLink(Program.Site)));
        help.DropDownItems.Add(Item("&About SiliconCheck", () => Inform(
            "SiliconCheck " + Program.VersionText + Environment.NewLine + "Hardware temperatures, storage health, and battery wear.")));
        menu.Items.AddRange(new ToolStripItem[] { file, view, options, help });
        return menu;
    }

    private static Button ButtonFor(string label) => new() { Text = label, FlatStyle = FlatStyle.System,
        AutoSize = true, MinimumSize = new Size(68, 27), Margin = new Padding(3, 1, 4, 0) };

    private static ToolStripMenuItem Item(string label, Action action, Keys shortcut = Keys.None)
    {
        var item = new ToolStripMenuItem(label) { ShortcutKeys = shortcut };
        item.Click += (_, _) => action();
        return item;
    }

    private static ToolStripMenuItem Toggle(string label, bool selected, Action<bool> onChange)
    {
        var item = new ToolStripMenuItem(label) { CheckOnClick = true, Checked = selected };
        item.CheckedChanged += (_, _) => onChange(item.Checked);
        return item;
    }

    private void RequestRefresh(bool rescan)
    {
        if (rescan) history.Clear();
        refreshLive = true;
        refreshInventory = true;
        rescanLive |= rescan;
        rescanInventory |= rescan;
        Pump();
    }

    private void TogglePause()
    {
        paused = !paused;
        pauseButton.Text = paused ? "Resume" : "Pause";
        if (!paused) Pump();
        SetStatus();
    }

    private void Pump()
    {
        if (closing) return;
        DateTime now = DateTime.UtcNow;
        if (demo)
        {
            if (refreshLive || (!paused && now >= nextLive))
            {
                refreshLive = false;
                refreshInventory = false;
                nextLive = now.AddSeconds(preferences.Seconds);
                live = DemoData.Make();
                history.Add(live);
                Apply();
            }
            return;
        }

        if (liveTask == null && (refreshLive || (!paused && now >= nextLive)))
        {
            bool rescan = rescanLive;
            bool external = preferences.ExternalSensors;
            refreshLive = rescanLive = false;
            liveTask = Task.Run(() => sensors.Read(rescan, external));
            _ = Receive(liveTask, true);
        }

        if (inventoryTask == null && (refreshInventory || (!paused && now >= nextInventory)))
        {
            bool rescan = rescanInventory;
            refreshInventory = rescanInventory = false;
            inventoryTask = Task.Run(() => windows.Read(rescan));
            _ = Receive(inventoryTask, false);
        }
        SetStatus();
    }

    private async Task Receive(Task<Snapshot> task, bool fast)
    {
        Snapshot fresh;
        try { fresh = await task; }
        catch (Exception error) when (ProbeError.IsRecoverable(error))
        {
            fresh = new Snapshot(Array.Empty<Device>(), new[] { fast ? "Live sensor scan failed." : "Windows inventory scan failed." });
        }
        if (closing) return;

        history.Add(fresh);
        if (fast)
        {
            live = fresh;
            liveTask = null;
            nextLive = DateTime.UtcNow.AddSeconds(preferences.Seconds);
        }
        else
        {
            inventory = fresh;
            inventoryTask = null;
            nextInventory = DateTime.UtcNow.AddMinutes(1);
        }
        Apply();
    }

    private void Apply()
    {
        current = MergeSnapshots();
        int temperatures = current.Devices.Sum(device => device.Readings.Values.Count(reading => reading.IsTemperature));
        int alerts = current.Devices.Count(device => device.Notices.Any(notice => notice.Level != Level.Info));
        counts.Text = $"{current.Devices.Count} devices     |     {temperatures} temperature sensors     |     {alerts} require attention";
        Render();
        SetStatus();
        if (smokeFile != null && !finishingSmoke && liveTask == null && (demo || nextInventory != default))
        {
            finishingSmoke = true;
            BeginInvoke((Action)FinishSmoke);
        }
    }

    private Snapshot MergeSnapshots()
    {
        if (demo) return live;
        var combined = new List<Device>();
        var matched = new HashSet<string>();
        foreach (var device in live.Devices)
        {
            Device[] candidates = inventory.Devices.Where(other => other.Component == device.Component &&
                string.Equals(other.Name, device.Name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (candidates.Length == 1 && live.Devices.Count(other => other.Component == device.Component &&
                string.Equals(other.Name, device.Name, StringComparison.OrdinalIgnoreCase)) == 1)
            {
                var supplement = candidates[0];
                matched.Add(supplement.Id);
                var merged = new Device(device.Id, device.Component, device.Name, device.Source, supplement.Detail);
                foreach (var reading in supplement.Readings.Values.Concat(device.Readings.Values))
                    merged.Readings[reading.Key] = reading;
                merged.Notices.AddRange(device.Notices);
                combined.Add(merged);
            }
            else combined.Add(device);
        }
        combined.AddRange(inventory.Devices.Where(device => !matched.Contains(device.Id)));
        return new Snapshot(combined.OrderBy(device => device.Component).ThenBy(device => device.Number)
            .ThenBy(device => device.Name), live.Notes.Concat(inventory.Notes));
    }

    private void Render()
    {
        if (tabs.SelectedIndex < 0 || current == null) return;
        var grid = grids[tabs.SelectedIndex];
        string filter = search.Text.Trim();
        paintingRows = true;
        try
        {
            grid.ShowRows(RowsForTab(tabs.SelectedIndex).Where(row => filter.Length == 0 ||
                row.Cells.Any(value => value.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)));
        }
        finally { paintingRows = false; }
        ShowSelection();
    }

    private IEnumerable<TableRow> RowsForTab(int tab)
    {
        foreach (var device in current!.Devices)
        {
            string label = LabelFor(device);
            var visible = device.Readings.Values.Where(item => preferences.ShowExtra || !item.Optional).ToArray();
            var hottest = visible.Where(ReadingIndicator.IsMeasuredTemperature).OrderByDescending(item => item.Value).FirstOrDefault();
            var peak = ReadingIndicator.ForTemperature(device, hottest, preferences.Fahrenheit);
            var health = ReadingIndicator.ForHealth(device);
            string status = health.Tone == IndicatorTone.Green ? health.Value : Health.Status(device) switch
            {
                "Readings available" => "Readings",
                "Inventory only" => "Inventory",
                var reported => reported
            };
            if (tab == 1)
            {
                foreach (var reading in visible.Where(item => item.IsTemperature))
                {
                    var (min, max) = history.Range(device.Id + "|" + reading.Key, reading.Value);
                    var temperature = ReadingIndicator.ForTemperature(device, reading, preferences.Fahrenheit);
                    var row = new TableRow(device.Id + "|" + reading.Key, device, label, reading.Name, temperature.Value,
                        reading.Format(min, preferences.Fahrenheit), reading.Format(max, preferences.Fahrenheit), reading.Source)
                    {
                        Temperature = reading, Numbers = { [2] = reading.Value, [3] = min, [4] = max },
                        Indicators = { [2] = temperature }
                    };
                    yield return row;
                }
                continue;
            }

            if (tab == 2 && device.Component == Component.Graphics)
            {
                var load = visible.FirstOrDefault(reading => reading.Unit == "%" && reading.Name == "GPU Core");
                var row = new TableRow(device.Id, device, label, peak.Value, load == null ? Missing : Format(load), device.Source)
                    { Temperature = hottest, Indicators = { [1] = peak } };
                SetNumber(row, 1, hottest?.Value);
                SetNumber(row, 2, load?.Value);
                yield return row;
            }
            else if (tab == 3 && device.Component == Component.Storage)
            {
                string type = device.Type == "NVMe SSD" ? "NVMe" : device.Type;
                var row = new TableRow(device.Id, device, label, type.Length == 0 ? Missing : type,
                    Cell(device, "endurance"), peak.Value, Cell(device, "hours"), status)
                    { Temperature = hottest, Indicators = { [3] = peak, [5] = health } };
                SetNumber(row, 2, device.Value("endurance"));
                SetNumber(row, 3, hottest?.Value);
                SetNumber(row, 4, device.Value("hours"));
                yield return row;
            }
            else if (tab == 0 || (tab == 4 && device.Component is not (Component.Storage or Component.Graphics)))
            {
                bool hasWear = device.Value("endurance") != null || device.Value("retained") != null;
                string primary = device.Value("endurance") != null ? Cell(device, "endurance") + " remaining" :
                    device.Value("retained") != null ? Cell(device, "retained") + " retained" : peak.Value;
                string group = device.Component == Component.Processor ? "CPU" : device.Component.ToString();
                var row = new TableRow(device.Id, device, group, label, primary, tab == 0 ? status : device.Source)
                    { Temperature = hottest, Indicators = { [2] = hasWear ? health : peak } };
                if (tab == 0) row.Indicators[3] = health;
                yield return row;
            }
        }
    }

    private void ShowSelection()
    {
        if (closing || paintingRows || tabs.SelectedIndex < 0) return;
        int tab = tabs.SelectedIndex;
        var selected = grids[tab].Selected;
        if (selected == null)
        {
            details.ShowEmpty(current == null ? "Waiting for the first scan…" :
                search.Text.Trim().Length > 0 ? "The current filter has no matches on this tab." :
                "No readings are available on this tab. See Help > Sensor access for supported sources.");
            return;
        }

        var device = selected.Device;
        bool showHistory = tab == 1 && selected.Temperature != null;
        string component = device.Type.Length > 0 ? device.Type :
            device.Component == Component.Processor ? "CPU" : device.Component.ToString();
        string context = showHistory ? selected.Temperature!.Name + "  ·  " + selected.Temperature.Source :
            component + "  ·  " + device.Source;
        details.ShowItem(tab + "|" + selected.Key, LabelFor(device), context,
            ReadingIndicator.ForTemperature(device, selected.Temperature, preferences.Fahrenheit),
            ReadingIndicator.ForHealth(device), Describe(selected, tab));
        details.SetHistory(showHistory ? selected.Temperature : null,
            showHistory ? history.Get(selected.Key) : Array.Empty<(DateTime, double)>(), preferences.Fahrenheit);
    }

    private string Describe(TableRow selected, int tab)
    {
        var device = selected.Device;
        var content = new StringBuilder();
        foreach (var notice in device.Notices.OrderByDescending(notice => notice.Level))
            content.AppendLine(notice.Message);
        if (tab == 1 && selected.Temperature is Reading temperature)
        {
            var (min, max) = history.Range(selected.Key, temperature.Value);
            content.AppendLine("Session minimum   " + temperature.Format(min, preferences.Fahrenheit));
            content.AppendLine("Session maximum   " + temperature.Format(max, preferences.Fahrenheit));
            return content.ToString();
        }

        if (device.Detail.Length > 0) content.AppendLine(device.Detail);
        if (device.Component == Component.Graphics)
        {
            content.AppendLine("Remaining GPU lifespan: Unavailable. Live temperatures, load and clocks depend on the graphics driver.");
            double? resets = current?.Devices.FirstOrDefault(item => item.Id == "events")?.Value("display-resets");
            if (resets.HasValue)
                content.AppendLine($"Windows display driver recoveries in the last 7 days (system-wide): {resets:N0}.");
        }
        if (device.Component == Component.Storage && device.Value("endurance") == null)
            content.AppendLine("Rated endurance remaining: Unavailable for this device or interface.");
        if (device.Readings.Count > 0 && content.Length > 0) content.AppendLine();
        foreach (var reading in device.Readings.Values.Where(item => preferences.ShowExtra || !item.Optional))
        {
            content.Append(reading.Name).Append("   ").Append(Format(reading));
            if (reading.Source != device.Source) content.Append("   [").Append(reading.Source).Append(']');
            content.AppendLine();
        }
        if (preferences.ShowExtra && device.Attributes.Count > 0)
        {
            content.AppendLine();
            foreach (var attribute in device.Attributes) content.AppendLine(attribute);
        }
        if (tab == 0 && current!.Notes.Count > 0)
        {
            content.AppendLine();
            foreach (string note in current.Notes) content.AppendLine(note);
        }
        return content.ToString();
    }

    private static void SetNumber(TableRow row, int column, double? value)
    {
        if (value.HasValue) row.Numbers[column] = value.Value;
    }

    private string Cell(Device device, string key) => device.Readings.TryGetValue(key, out var value) ? Format(value) : Missing;
    private string Format(Reading reading) => reading.Format(reading.Value, preferences.Fahrenheit);
    private static string LabelFor(Device device) => device.Number.HasValue ? device.Name + "  (Disk " + device.Number + ")" : device.Name;

    private void SetStatus()
    {
        string prefix = checkingUpdates ? "Checking for updates…" :
            DateTime.UtcNow < showUpdatedUntil ? "Updated to SiliconCheck " + Program.VersionText :
            demo ? "Demo data" : paused ? "Paused" :
            current == null ? "Scanning hardware…" : "Live every " + preferences.Seconds + " s";
        if (inventoryTask != null && current != null) prefix += "   |   Reading drive and system data…";
        state.Text = prefix;
        time.Text = current == null ? "" : "Updated " + current.Time.ToString("T");
    }

    private void Export()
    {
        if (current == null) { Inform("Start a scan before exporting a report."); return; }
        using var dialog = new SaveFileDialog { Title = "Export hardware report", FileName = "SiliconCheck-" + DateTime.Now.ToString("yyyy-MM-dd"),
            Filter = "CSV spreadsheet (*.csv)|*.csv|JSON report (*.json)|*.json", AddExtension = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { Reports.Save(current, dialog.FileName, dialog.FilterIndex == 2); }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { Inform(error.Message); }
    }

    private async Task CheckUpdates()
    {
        if (checkingUpdates) return;
        checkingUpdates = true;
        SetStatus();
        string? work = null;
        try
        {
            var release = await Updates.Check();
            if (closing) return;
            if (release == null)
            {
                Inform("A published release could not be found on GitHub.");
                return;
            }
            var version = Updates.ParseTag(release.Tag)!;
            if (version <= Program.Version)
            {
                Inform("SiliconCheck " + Program.VersionText + " is up to date.");
                return;
            }

            string target = UpdatePackage.NormalizeDirectory(AppDomain.CurrentDomain.BaseDirectory);
            string assetName = UpdatePackage.AssetName(Application.ExecutablePath, UpdatePackage.IsInstalled(target));
            var asset = Updates.FindAsset(release, assetName);
            if (MessageBox.Show(this, "SiliconCheck " + version + " is available. Download it, install it, and restart the app?",
                "SiliconCheck update", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes)
                return;

            work = Updates.CreateWork();
            string package = Path.Combine(work, assetName);
            var url = Updates.DownloadUri(release.Tag, assetName);
            using var dialog = new UpdateDownloadDialog(version, (progress, token) => Updates.Download(url, asset, package, progress, token));
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                if (dialog.Error != null) Inform("The update download could not be verified. " + dialog.Error.Message);
                return;
            }

            using var self = Process.GetCurrentProcess();
            Updates.StartRunner(work, new UpdateJob
            {
                Target = target, CurrentVersion = Program.VersionText, NewVersion = version.ToString(3),
                AssetName = assetName, Digest = asset.Digest!, Size = asset.Size, ParentId = self.Id,
                ParentStartedUtc = self.StartTime.ToUniversalTime().Ticks, Demo = demo
            });
            work = null;
            Close();
        }
        catch (Exception error) when (ProbeError.IsRecoverable(error))
        {
            if (!closing) Inform("SiliconCheck could not start the update. " + error.Message);
        }
        finally
        {
            if (work != null) UpdatePackage.DeleteWork(work);
            checkingUpdates = false;
            if (!closing) SetStatus();
        }
    }

    private void SensorAccess()
    {
        var result = MessageBox.Show(this,
            "Sensor availability depends on the device, its driver, and Windows permissions." + Environment.NewLine + Environment.NewLine +
            "CPU core and motherboard readings may require the optional signed PawnIO driver. Some drives need administrator access to expose SMART data." +
            Environment.NewLine + Environment.NewLine + "Open the official PawnIO website?",
            "Sensor access", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (result == DialogResult.Yes) OpenLink(Program.PawnIo);
    }

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private void RestartElevated()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = true, Verb = "runas" });
            Close();
        }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223) { }
        catch (System.ComponentModel.Win32Exception error) { Inform(error.Message); }
    }

    private void OpenLink(string url)
    {
        try { Updates.OpenLink(url); }
        catch (System.ComponentModel.Win32Exception error) { Inform(error.Message); }
    }

    private void SavePreferences() { if (!demo && smokeFile == null) preferences.Save(); }
    private void Inform(string text) => MessageBox.Show(this, text, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);

    private void FinishSmoke()
    {
        try
        {
            if (current == null || (demo && (current.Devices.Count < 5 || !current.Demo)))
                throw new InvalidOperationException("The app did not complete its sample.");
            if (!demo && !current.Devices.Any(device => device.Component is Component.Processor or Component.Memory))
                throw new InvalidOperationException("The Windows scan did not detect a CPU or installed memory.");

            for (int index = 0; index < grids.Length; index++)
            {
                tabs.SelectedIndex = index;
                var grid = grids[index];
                if (demo && grid.Rows.Count == 0)
                    throw new InvalidOperationException("A demo tab was empty.");
                if (details.PointToScreen(Point.Empty).X <= grid.PointToScreen(new Point(grid.Width, 0)).X)
                    throw new InvalidOperationException("Selected item details must be to the right of every device list.");
                VerifyDetailsFitWindow();
            }
            if (demo) VerifyDemoSelection();
            Reports.Save(current, Path.ChangeExtension(smokeFile!, ".json"), true);
            Reports.Save(current, Path.ChangeExtension(smokeFile!, ".csv"), false);
            File.WriteAllText(smokeFile!, "PASS");
        }
        catch (Exception error) when (ProbeError.IsRecoverable(error))
        {
            SmokeFailed = true;
            File.WriteAllText(smokeFile!, error.ToString());
        }
        finally { Close(); }
    }

    private void VerifyDemoSelection()
    {
        tabs.SelectedIndex = 3;
        var storage = grids[3];
        var healthy = ReadingIndicator.Colors(IndicatorTone.Green).Background;
        var attention = ReadingIndicator.Colors(IndicatorTone.Amber).Background;
        storage.CurrentCell = storage.Rows[0].Cells[0];
        if (details.ItemTitle != LabelFor(storage.Selected!.Device) || details.HealthColor != healthy)
            throw new InvalidOperationException("The selected SSD did not display its healthy status.");

        storage.CurrentCell = storage.Rows[1].Cells[0];
        if (details.ItemTitle != LabelFor(storage.Selected!.Device) || details.HealthColor != attention)
            throw new InvalidOperationException("Choosing the second drive did not update the health box.");
        Render();
        if (storage.Selected?.Device.Id != "demo-hdd" || details.HealthColor != attention)
            throw new InvalidOperationException("Refreshing the list lost its selected drive.");

        search.Text = "no matching demo hardware";
        if (storage.Rows.Count != 0 || details.ItemTitle != "Device details")
            throw new InvalidOperationException("Filtering out the selection left stale device details.");
        search.Clear();
        CaptureDemo(".png");

        int normalWidth = details.Width;
        Width += LogicalToDeviceUnits(240);
        PerformLayout();
        if (details.Width <= normalWidth)
            throw new InvalidOperationException("The right-hand pane did not grow with the window.");
        Width -= LogicalToDeviceUnits(240);

        var originalFont = Font;
        using (var largeFont = new Font(originalFont.FontFamily, originalFont.SizeInPoints * 1.5f))
        {
            Font = largeFont;
            PerformLayout();
            if (!details.IndicatorCaptionsFit || grids[3].Rows[0].Height <= largeFont.Height)
                throw new InvalidOperationException("The readings or indicator captions were clipped with large text.");
            VerifyDetailsFitWindow();
            CaptureDemo(".large-text.png");
            Font = originalFont;
        }

        tabs.SelectedIndex = 1;
        var temperatures = grids[1];
        var warm = temperatures.Rows.Cast<DataGridViewRow>()
            .First(row => (row.Tag as TableRow)?.Temperature?.Key == "gpu-hotspot");
        temperatures.CurrentCell = warm.Cells[0];
        if (!details.ShowsHistory || details.TemperatureColor != attention)
            throw new InvalidOperationException("The selected temperature did not update the box and graph.");
        CaptureDemo(".temperatures.png");

        Size = MinimumSize;
        PerformLayout();
        if (details.Width <= 0 || details.PointToScreen(Point.Empty).X <= temperatures.PointToScreen(new Point(temperatures.Width, 0)).X)
            throw new InvalidOperationException("The details pane became unavailable at minimum window size.");
        if (!details.IndicatorCaptionsFit)
            throw new InvalidOperationException("The indicator captions must fit inside their boxes.");
        VerifyDetailsFitWindow();
    }

    private void VerifyDetailsFitWindow()
    {
        int paneRight = details.PointToScreen(new Point(details.Width, 0)).X;
        int windowRight = PointToScreen(new Point(ClientSize.Width, 0)).X;
        if (paneRight > windowRight)
            throw new InvalidOperationException("The details pane extends beyond the window.");
    }

    private void CaptureDemo(string extension)
    {
        using var bitmap = new Bitmap(Width, Height);
        DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
        bitmap.Save(Path.ChangeExtension(smokeFile!, extension));
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        closing = true;
        clock.Dispose();
        if (liveTask == null)
            sensors.Dispose();
        else
            _ = liveTask.ContinueWith(_ => sensors.Dispose(), TaskScheduler.Default);
        base.OnFormClosed(e);
    }
}
