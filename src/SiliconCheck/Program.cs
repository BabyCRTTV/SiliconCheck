using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace SiliconCheck;

internal static class Program
{
    internal static Version Version => typeof(Program).Assembly.GetName().Version!;
    internal static string VersionText => Version.ToString(3);
    internal const string Repository = "https://github.com/BabyCRTTV/SiliconCheck";
    internal const string Site = "https://babycrttv.github.io/SiliconCheck/";
    internal const string PawnIo = "https://pawnio.eu/";

    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool demo = args.Contains("--demo");
        int smokeIndex = Array.IndexOf(args, "--smoke-test");
        string? resultFile = smokeIndex >= 0 && smokeIndex + 1 < args.Length ? args[smokeIndex + 1] : null;
        if (smokeIndex >= 0 && resultFile == null)
            return 2;
        try
        {
            using var window = new MainForm(demo, resultFile, args.Contains("--updated"));
            Application.Run(window);
            return window.SmokeFailed ? 1 : 0;
        }
        catch (Exception error)
        {
            if (resultFile != null)
                File.WriteAllText(resultFile, error.ToString());
            else
                MessageBox.Show("SiliconCheck could not start." + Environment.NewLine + error.Message,
                    "SiliconCheck", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
