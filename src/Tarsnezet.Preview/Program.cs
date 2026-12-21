using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace Tarsnezet.Preview;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--gstreamer-proba")
        {
            try { GStreamerDesktopProbe.Run(args[1], args[2]); }
            catch (Exception error)
            {
                File.WriteAllText(args[2], error.ToString());
                Environment.ExitCode = 1;
            }
            return;
        }

        if (args.Length == 2 && args[0] == "--h264-proba")
        {
            try { File.WriteAllText(args[1], H264WebRtcProbe.RunAsync().GetAwaiter().GetResult()); }
            catch (Exception error)
            {
                File.WriteAllText(args[1], error.ToString());
                Environment.ExitCode = 1;
            }
            return;
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        if (Array.IndexOf(args, "--monitorproba") >= 0)
        {
            Application.Run(new PreviewWindow());
            return;
        }

        var second = Array.IndexOf(args, "--teszt-tars") >= 0;
        var profile = second ? "B" : "A";
        using var instance = new Mutex(true, @"Local\Tarsnezet.HelyiProba." + profile, out var firstInstance);
        if (!firstInstance)
        {
            MessageBox.Show($"A(z) {profile} próbaablak már fut. A tálcaikonra duplán kattintva megnyitható.",
                "Társnézet", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Tarsnezet", "InternetesProba", profile);
        if (Array.IndexOf(args, "--helyi-proba") >= 0)
        {
            var localDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Tarsnezet", "HelyiProba");
            Application.Run(new LocalTestWindow(profile, second ? "A" : "B", localDir));
            return;
        }

        var startInTray = Array.IndexOf(args, "--talcan") >= 0;
        var wpfApp = new System.Windows.Application
        {
            ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose,
        };
        wpfApp.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/UI/Theme.xaml", UriKind.Absolute),
        });
        wpfApp.Run(new UI.MainWindow(dataDirectory, startInTray));
    }
}
