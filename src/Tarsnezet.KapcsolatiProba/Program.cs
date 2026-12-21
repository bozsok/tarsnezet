using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Tarsnezet.Preview;

namespace Tarsnezet.KapcsolatiProba;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new ConnectionWindow());
    }
}

internal sealed class ConnectionWindow : Form
{
    private static readonly Uri endpoint = new("https://petofink.edu.hu/tarsnezet/index.php");
    private readonly TextBox result = new()
    {
        ReadOnly = true,
        Multiline = true,
        ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill,
        Margin = new Padding(4, 8, 4, 8),
        Text = "A kapcsolat ellenőrzése folyamatban van…",
    };
    private readonly Button copy = new() { Text = "Eredmény másolása", AutoSize = true, Enabled = false };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new Size(560, 0) };

    public ConnectionWindow()
    {
        Text = "Társnézet – Kapcsolati próba";
        ClientSize = new Size(600, 290);
        MinimumSize = new Size(480, 270);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 4 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label { Text = "Az iskolai jelzőszerver ellenőrzése", AutoSize = true }, 0, 0);
        layout.Controls.Add(result, 0, 1);
        layout.Controls.Add(copy, 0, 2);
        layout.Controls.Add(status, 0, 3);
        Controls.Add(layout);

        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(result.Text);
                status.Text = "Az eredményt beillesztheted egy üzenetbe.";
            }
            catch (ExternalException)
            {
                status.Text = "Jelöld ki az eredményt az ablakban, és másold ki Ctrl+C-vel.";
            }
        };
        Shown += async (_, _) => await RunAsync();
    }

    private async Task RunAsync()
    {
        var lines = await Task.WhenAll(
            ProbeAsync(endpoint, "Társnézet alapbeállítása", true, 8),
            ProbeAsync(endpoint, "Windows-beállítások, hosszabb várakozás", true, 25),
            ProbeAsync(endpoint, "Közvetlen HTTPS", false, 25));

        if (IsDisposed || Disposing)
            return;
        result.Text = "Társnézet – Kapcsolati próba" + Environment.NewLine + string.Join(Environment.NewLine, lines);
        copy.Enabled = true;
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrWhiteSpace(desktop))
            {
                status.Text = "A próba kész. Kattints az Eredmény másolása gombra.";
                return;
            }
            var fileName = "Tarsnezet-kapcsolati-proba-" +
                DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".txt";
            using var stream = new FileStream(Path.Combine(desktop, fileName), FileMode.CreateNew);
            using var writer = new StreamWriter(stream);
            writer.Write(result.Text);
            status.Text = $"Az eredmény az Asztalra is elmentve. {fileName}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            status.Text = "A próba kész. Kattints az Eredmény másolása gombra.";
        }
    }

    internal static async Task<string> ProbeAsync(Uri uri, string label, bool useProxy, int timeoutSeconds)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            using var client = new InternetSignaling(uri, new string('0', 64), useProxy, TimeSpan.FromSeconds(timeoutSeconds));
            var response = await client.SendAsync("poll").ConfigureAwait(false);
            return Summarize(response.ok == false && response.error == "identity"
                ? "HTTP 200, a szerver elérhető"
                : "HTTP 200, váratlan válasz");
        }
        catch (SignalingFailure error)
        {
            return Summarize(error.Message);
        }

        string Summarize(string message) =>
            $"{label} ({timeoutSeconds} mp határ) – {message} · {watch.Elapsed.TotalSeconds:0.00} mp";
    }
}
