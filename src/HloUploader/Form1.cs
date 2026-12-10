using Microsoft.Web.WebView2.WinForms;

namespace HloUploader;

public partial class Form1 : Form
{
    private readonly WebView2 browser = new() { Dock = DockStyle.Fill };
    private readonly TextBox root = new() { Dock = DockStyle.Fill };
    private readonly Button start = new() { Text = "Upload portfolios", AutoSize = true };
    private readonly Label status = new() { Text = "Sign in, open a Pathfinder 1 campaign, and navigate to Prepared Encounters.", Dock = DockStyle.Fill, AutoSize = true };

    public Form1()
    {
        InitializeComponent();
        Text = "Hero Lab Online Encounter Uploader";
        Width = 1200;
        Height = 850;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(6), ColumnCount = 3, RowCount = 3 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var browse = new Button { Text = "Choose extraction folder", AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog();
            if (dialog.ShowDialog(this) == DialogResult.OK) root.Text = dialog.SelectedPath;
        };
        layout.Controls.Add(browse, 0, 0);
        layout.Controls.Add(root, 1, 0);
        layout.Controls.Add(start, 2, 0);
        layout.Controls.Add(status, 0, 1);
        layout.SetColumnSpan(status, 3);
        layout.Controls.Add(browser, 0, 2);
        layout.SetColumnSpan(browser, 3);
        Controls.Add(layout);
        Shown += async (_, _) =>
        {
            try
            {
                string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HlcEncounterUploader", "browser");
                var environment = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, profile);
                await browser.EnsureCoreWebView2Async(environment);
                browser.CoreWebView2.Navigate("https://herolab.online/campaigns");
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        };
        start.Click += StartClick;
    }

    private async void StartClick(object? sender, EventArgs e)
    {
        start.Enabled = false;
        try
        {
            if (browser.CoreWebView2 == null) throw new InvalidOperationException("The browser is not ready.");
            if (!Directory.Exists(root.Text)) throw new DirectoryNotFoundException("Choose an existing extraction folder.");
            var uploader = new UploadRunner(browser.CoreWebView2, message => status.Text = message, ChooseName, ConfirmSkip);
            await uploader.RunAsync(Path.GetFullPath(root.Text));
            MessageBox.Show(this, "Finished. Check the status for any skipped encounters.", Text);
        }
        catch (Exception ex)
        {
            status.Text = "Stopped: " + ex.Message;
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { start.Enabled = true; }
    }

    private string? ChooseName(string original)
    {
        using var dialog = new Form { Text = "Shorten encounter name", Width = 560, Height = 160, StartPosition = FormStartPosition.CenterParent };
        var input = new TextBox { Dock = DockStyle.Top, Text = original, MaxLength = 49 };
        var label = new Label { Text = "HLO requires fewer than 50 characters. Enter a unique name:", Dock = DockStyle.Top, AutoSize = true };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Dock = DockStyle.Bottom };
        dialog.Controls.Add(input); dialog.Controls.Add(label); dialog.Controls.Add(ok); dialog.AcceptButton = ok;
        return dialog.ShowDialog(this) == DialogResult.OK ? input.Text.Trim() : null;
    }

    private bool ConfirmSkip(string name) =>
        MessageBox.Show(this, $"An encounter named '{name}' already exists. Skip it? Choose No to stop.",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
}
