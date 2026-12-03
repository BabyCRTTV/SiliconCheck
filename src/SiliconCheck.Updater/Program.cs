using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SiliconCheck;

internal static class UpdateRunner
{
    [STAThread]
    private static int Main(string[] args)
    {
        string work = UpdatePackage.NormalizeDirectory(AppDomain.CurrentDomain.BaseDirectory);
        if (!Guid.TryParseExact(Path.GetFileName(work), "N", out _) ||
            !UpdatePackage.SameDirectory(Path.GetDirectoryName(work)!, UpdatePackage.WorkRoot))
            return 2;

        UpdateJob? job = null;
        string? executable = null;
        bool applied = false;
        try
        {
            job = UpdateJob.Load(work);
            string target = UpdatePackage.NormalizeDirectory(job.Target);
            executable = Path.Combine(target, UpdatePackage.App);
            var current = Version.Parse(job.CurrentVersion);
            var version = Version.Parse(job.NewVersion);
            if (version <= current || UpdatePackage.ReadVersion(executable) != current)
                throw new InvalidDataException("The installed version changed while the update was downloading.");

            bool installed = UpdatePackage.IsInstalled(target);
            if (job.AssetName != UpdatePackage.AssetName(executable, installed))
                throw new InvalidDataException("The package does not match this installation.");

            WaitForApp(job, executable);
            string package = Path.Combine(work, job.AssetName);
            using (var stream = File.OpenRead(package))
            {
                UpdatePackage.Verify(stream, job.Size, job.Digest);
                string payload = Path.Combine(work, "payload");
                Directory.CreateDirectory(payload);
                if (installed) ExtractInstaller(package, payload);
                else UpdatePackage.ExtractZip(stream, payload);

                using var updateLock = new Mutex(false, UpdatePackage.MutexName(target));
                bool locked;
                try { locked = updateLock.WaitOne(0); }
                catch (AbandonedMutexException) { locked = true; }
                if (!locked) throw new IOException("Another update is already running.");
                try
                {
                    CheckOtherWindows(executable);
                    if (UpdatePackage.ReadVersion(executable) != current)
                        throw new IOException("Another update has already changed this installation.");
                    UpdatePackage.Apply(target, payload, installed, version, () =>
                    {
                        if (!installed) return;
                        using var key = Registry.CurrentUser.OpenSubKey(UpdatePackage.UninstallKey, writable: true)
                            ?? throw new IOException("The installation entry is unavailable.");
                        key.SetValue("DisplayVersion", version.ToString(3));
                    });
                    applied = true;
                }
                finally { updateLock.ReleaseMutex(); }
            }

            StartApp(executable, job, true);
            return 0;
        }
        catch (Exception error)
        {
            string message = applied ? "The update was installed. Open SiliconCheck to start the new version." : error.Message;
            try { File.WriteAllText(Path.Combine(work, "error.txt"), error.ToString()); } catch (IOException) { }
            if (!args.Contains("--quiet"))
                MessageBox.Show(message, "SiliconCheck update", MessageBoxButtons.OK, MessageBoxIcon.Information);
            if (!applied && job != null && executable != null && File.Exists(executable))
            {
                try { CheckOtherWindows(executable); StartApp(executable, job, false); }
                catch (Exception restart) when (restart is IOException || restart is Win32Exception) { }
            }
            return 1;
        }
        finally
        {
            UpdatePackage.DeleteWork(Path.Combine(work, "payload"));
            if (job != null && Path.GetFileName(job.AssetName) == job.AssetName)
            {
                try { File.Delete(Path.Combine(work, job.AssetName)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static void ExtractInstaller(string package, string target)
    {
        using var setup = Process.Start(new ProcessStartInfo(package, "/S /StageUpdate /D=" + target) { UseShellExecute = false })
            ?? throw new IOException("Setup could not start.");
        if (!setup.WaitForExit(90000))
            throw new IOException("Setup did not finish preparing the update.");
        if (setup.ExitCode != 0)
            throw new IOException("Setup could not prepare the new files.");
    }

    private static void WaitForApp(UpdateJob job, string executable)
    {
        Process? parent;
        try { parent = Process.GetProcessById(job.ParentId); }
        catch (ArgumentException) { return; }
        using (parent)
        {
            try
            {
                if (parent.StartTime.ToUniversalTime().Ticks != job.ParentStartedUtc)
                    return;
                if (!string.Equals(parent.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The original app process does not match this installation.");
                if (!parent.WaitForExit(45000))
                    throw new IOException("Close the original SiliconCheck window and try the update again.");
            }
            catch (InvalidOperationException) when (parent.HasExited) { }
        }
    }

    private static void CheckOtherWindows(string executable)
    {
        bool matching = false;
        foreach (var process in Process.GetProcessesByName("SiliconCheck"))
        {
            using (process)
            {
                try { matching |= string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase); }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
            }
        }
        if (matching) throw new IOException("Close the other SiliconCheck windows and try the update again.");
    }

    private static void StartApp(string executable, UpdateJob job, bool updated)
    {
        string argument = job.Demo ? "--demo" : "";
        if (updated) argument += " --updated";
        Process.Start(new ProcessStartInfo(executable, argument.Trim())
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false
        })?.Dispose();
    }
}
