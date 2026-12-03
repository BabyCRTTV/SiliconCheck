using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SiliconCheck;

internal sealed class UpdateDownloadDialog : Form
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee, MinimumSize = new Size(300, 20) };
    private readonly Button cancel = new() { Text = "Cancel", AutoSize = true, Anchor = AnchorStyles.Right, FlatStyle = FlatStyle.System };
    private readonly Label status = new() { Text = "Connecting to GitHub…", AutoSize = true, Dock = DockStyle.Fill };
    private bool finished;

    public UpdateDownloadDialog(Version version, Func<IProgress<int>, CancellationToken, Task> download)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Text = "SiliconCheck update";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;
        Font = SystemFonts.MessageBoxFont;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16),
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = 4 };
        layout.Controls.Add(new Label { Text = "Downloading SiliconCheck " + version, AutoSize = true, Margin = new Padding(3, 1, 3, 7) });
        layout.Controls.Add(progress);
        layout.Controls.Add(status);
        layout.Controls.Add(cancel);
        Controls.Add(layout);
        cancel.Click += (_, _) => CancelDownload();
        Shown += async (_, _) =>
        {
            try
            {
                await download(new Progress<int>(percent =>
                {
                    if (IsDisposed || finished) return;
                    progress.Style = ProgressBarStyle.Continuous;
                    progress.Value = percent;
                    if (!cancellation.IsCancellationRequested)
                        status.Text = percent == 100 ? "Verifying the download…" : "Downloaded " + percent + "%";
                }), cancellation.Token);
                finished = true;
                DialogResult = cancellation.IsCancellationRequested ? DialogResult.Cancel : DialogResult.OK;
            }
            catch (Exception error) when (ProbeError.IsRecoverable(error))
            {
                if (!cancellation.IsCancellationRequested) Error = error;
                finished = true;
                DialogResult = DialogResult.Cancel;
            }
            Close();
        };
        ResumeLayout();
    }

    public Exception? Error { get; private set; }

    private void CancelDownload()
    {
        cancellation.Cancel();
        cancel.Enabled = false;
        status.Text = "Canceling…";
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!finished)
        {
            e.Cancel = true;
            CancelDownload();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) cancellation.Dispose();
        base.Dispose(disposing);
    }
}
