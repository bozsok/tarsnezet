using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Tarsnezet.Preview;

internal sealed class DiagnosticsPanel : UserControl
{
    private readonly Action showCurrentLog;

    public DiagnosticsPanel(DiagnosticLog log, Func<InternetSignaling?> server, Action clearView)
    {
        Dock = DockStyle.Fill;
        var local = new CheckBox { Text = "Helyi naplózás", AutoSize = true, Checked = log.Enabled };
        var upload = new CheckBox
        {
            Text = "Feltöltés a saját szerverre és megosztás a társított géppel",
            AutoSize = true, Checked = log.ServerEnabled, Enabled = log.Enabled,
        };
        var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        var localRead = new Button { Text = "Helyi napló", AutoSize = true };
        var serverRead = new Button { Text = "Szervernapló", AutoSize = true };
        var save = new Button { Text = "Mentés .log fájlba…", AutoSize = true };
        var clear = new Button { Text = "Naplónézet ürítése", AutoSize = true };
        var archive = new Button { Text = "Naplóarchívum", AutoSize = true };
        var status = new Label { AutoSize = true, Dock = DockStyle.Fill };
        var contents = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
            WordWrap = false, Dock = DockStyle.Fill, MaxLength = 0,
        };
        controls.Controls.AddRange(new Control[] { localRead, serverRead, archive, save, clear });
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(10) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(local, 0, 0);
        layout.Controls.Add(upload, 0, 1);
        layout.Controls.Add(controls, 0, 2);
        layout.Controls.Add(status, 0, 3);
        layout.Controls.Add(contents, 0, 4);
        Controls.Add(layout);

        var archived = false;
        var viewRevision = 0;

        void ReadLocal()
        {
            viewRevision++;
            contents.Text = log.ReadEntries(archived);
            if (!archived && log.LatestSessionFailure is { } failure)
                contents.Text = "Legutóbbi képátviteli hiba" + Environment.NewLine + failure
                    + Environment.NewLine + Environment.NewLine + contents.Text;
            if (archived)
            {
                status.Text = log.LocalError ?? (contents.TextLength == 0
                    ? "A helyi archívum üres." : "Helyi naplóarchívum");
                return;
            }
            if (!log.Enabled && log.LocalError is null)
            {
                status.Text = "A folyamatos helyi naplózás ki van kapcsolva.";
                return;
            }
            status.Text = log.LocalError ?? log.ServerStatus ?? (contents.TextLength == 0 ? "A helyi napló üres." : "Helyi napló");
        }
        void Configure()
        {
            upload.Enabled = local.Checked;
            log.Configure(local.Checked, local.Checked && upload.Checked);
            if (!local.Checked)
                upload.Checked = false;
            ReadLocal();
        }
        local.CheckedChanged += (_, _) => Configure();
        upload.CheckedChanged += (_, _) => Configure();
        localRead.Click += (_, _) => ReadLocal();
        void ShowArchive(bool show)
        {
            archived = show;
            archive.Text = archived ? "Aktuális napló" : "Naplóarchívum";
            clear.Enabled = !archived;
            ReadLocal();
        }
        showCurrentLog = () => ShowArchive(false);
        archive.Click += (_, _) => ShowArchive(!archived);
        clear.Click += (_, _) =>
        {
            clearView();
            ReadLocal();
            status.Text = "A nézet kiürült. A következő bejegyzések már megjelennek.";
        };
        serverRead.Click += async (_, _) =>
        {
            if (server() is not { } client)
            {
                status.Text = "A szervernaplóhoz csatlakozz a központhoz.";
                return;
            }
            var revision = ++viewRevision;
            serverRead.Enabled = false;
            try
            {
                var result = await client.SendAsync("diagnostics_read");
                if (IsDisposed || revision != viewRevision || server() != client)
                    return;
                if (!result.ok)
                {
                    status.Text = "A szerveren a naplózás nem érhető el.";
                    return;
                }
                var own = log.SelectEntries(result.diagnostic_log ?? Array.Empty<string>(), archived);
                var peer = log.SelectEntries(result.peer_diagnostic_log ?? Array.Empty<string>(), archived);
                contents.Text = "Saját gép" + Environment.NewLine + string.Join(Environment.NewLine, own)
                    + Environment.NewLine + Environment.NewLine
                    + "Társított gép" + Environment.NewLine + string.Join(Environment.NewLine, peer);
                status.Text = own.Length + peer.Length == 0 ? "A szerveren nincs megjeleníthető bejegyzés."
                    : archived ? "Szervernapló-archívum" : "Szervernapló";
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException or System.Net.Http.HttpRequestException)
            {
                if (!IsDisposed && revision == viewRevision)
                    status.Text = "A szervernapló olvasása nem sikerült.";
            }
            finally
            {
                if (!IsDisposed)
                    serverRead.Enabled = true;
            }
        };
        save.Click += (_, _) =>
        {
            using var dialog = new SaveFileDialog { FileName = "Tarsnezet-diagnosztika.log", Filter = "Naplófájl (*.log)|*.log" };
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;
            try { File.WriteAllText(dialog.FileName, contents.Text); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                status.Text = "A napló mentése nem sikerült.";
            }
        };
        ShowCurrentLog();
    }

    public void ShowCurrentLog() => showCurrentLog();
}
