using System.Diagnostics;
using System.Text;
using HlcExtractor.Core;

namespace HlcExtractor;

public partial class Form1 : Form
{
    private readonly TextBox library = new() { Dock = DockStyle.Fill };
    private readonly TextBox output = new() { Dock = DockStyle.Fill };
    private readonly CheckBox convert = new() { Text = "Convert for Hero Lab Online (requires Classic)", Checked = true, AutoSize = true };
    private readonly Button start = new() { Text = "Extract", AutoSize = true };
    private readonly TextBox log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };

    public Form1()
    {
        InitializeComponent();
        Text = "Hero Lab Classic Encounter Extractor";
        Width = 850;
        Height = 560;
        MinimumSize = new Size(600, 400);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 3, RowCount = 5 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var browseLibrary = new Button { Text = "Browse...", AutoSize = true };
        browseLibrary.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "Hero Lab libraries (*.hl)|*.hl|All files (*.*)|*.*" };
            if (dialog.ShowDialog(this) == DialogResult.OK) library.Text = dialog.FileName;
        };
        var browseOutput = new Button { Text = "Choose parent...", AutoSize = true };
        browseOutput.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "Choose the parent folder for a new output folder" };
            if (dialog.ShowDialog(this) == DialogResult.OK) output.Text = Path.Combine(dialog.SelectedPath, "Extracted Encounters");
        };
        layout.Controls.Add(new Label { Text = "Library path or name:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        layout.Controls.Add(library, 1, 0);
        layout.Controls.Add(browseLibrary, 2, 0);
        layout.Controls.Add(new Label { Text = "New output folder:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        layout.Controls.Add(output, 1, 1);
        layout.Controls.Add(browseOutput, 2, 1);
        layout.Controls.Add(convert, 1, 2);
        layout.Controls.Add(start, 1, 3);
        layout.Controls.Add(log, 0, 4);
        layout.SetColumnSpan(log, 3);
        Controls.Add(layout);
        start.Click += StartClick;
    }

    private async void StartClick(object? sender, EventArgs e)
    {
        start.Enabled = false;
        try
        {
            string input = ResolveLibrary(library.Text.Trim());
            string target = Path.GetFullPath(output.Text.Trim());
            bool doConvert = convert.Checked;
            var progress = new Progress<string>(message => log.AppendText(message + Environment.NewLine));
            await Task.Run(() => ExtractLibrary(input, target, doConvert, progress));
            MessageBox.Show(this, "Finished. See the report in the output folder.", Text);
        }
        catch (Exception ex)
        {
            log.AppendText("ERROR: " + ex.Message + Environment.NewLine);
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { start.Enabled = true; }
    }

    private static string ResolveLibrary(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) throw new ArgumentException("Enter a library path or name.");
        if (File.Exists(input)) return Path.GetFullPath(input);
        if (input.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, ':']) >= 0)
            throw new FileNotFoundException("Library not found.", input);
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Hero Lab", "encounters");
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Hero Lab's encounters folder was not found: " + root);
        string name = input.EndsWith(".hl", StringComparison.OrdinalIgnoreCase) ? input : input + ".hl";
        string[] matches = Directory.EnumerateFiles(root, "*.hl", SearchOption.AllDirectories)
            .Where(p => string.Equals(Path.GetFileName(p), name, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new FileNotFoundException("No installed library matched: " + name),
            _ => throw new InvalidOperationException("More than one library matches; select its full path:\n" + string.Join("\n", matches))
        };
    }

    internal static void ExtractLibrary(string input, string target, bool doConvert, IProgress<string> progress)
    {
        if (Directory.Exists(target) || File.Exists(target)) throw new IOException("The output folder must not already exist.");
        string? parent = Path.GetDirectoryName(target);
        if (parent == null || !Directory.Exists(parent)) throw new DirectoryNotFoundException("The output folder's parent must exist.");
        string converter = Path.Combine(AppContext.BaseDirectory, "HlcConvert.exe");
        if (doConvert && (!File.Exists(converter) || !File.Exists(Path.Combine(AppContext.BaseDirectory, "Decoder32.exe"))))
            throw new FileNotFoundException("Converter helpers are missing. Build using build.cmd.");
        using var source = EncounterLibrary.Open(input);
        if (source.Entries.Count == 0) throw new InvalidDataException("This library contains no portfolios.");
        Directory.CreateDirectory(target);
        int success = 0;
        var failures = new List<string>();
        foreach (var entry in source.Entries)
        {
            try
            {
                string destination = Path.Combine(target, entry.RelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                byte[] bytes = source.Extract(entry);
                if (!doConvert)
                {
                    using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
                    file.Write(bytes);
                }
                else
                {
                    string temporary = Path.Combine(target, ".hlc-" + Guid.NewGuid().ToString("N") + ".por");
                    try
                    {
                        using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write)) file.Write(bytes);
                        var info = new ProcessStartInfo(converter) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                        info.ArgumentList.Add(temporary);
                        info.ArgumentList.Add(destination);
                        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start converter.");
                        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                        Task<string> stderr = process.StandardError.ReadToEndAsync();
                        process.WaitForExit();
                        Task.WaitAll(stdout, stderr);
                        if (process.ExitCode != 0) throw new InvalidDataException("Conversion failed: " + stderr.Result.Trim());
                        if (!File.Exists(destination)) throw new IOException("Converter did not create its output.");
                    }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                }
                success++;
                progress.Report($"OK {success + failures.Count}/{source.Entries.Count}: {entry.Name}");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
            {
                failures.Add(entry.Name + ": " + ex.Message);
                progress.Report("FAILED: " + failures[^1]);
            }
        }
        string report = $"Completed: {success}\r\nFailed: {failures.Count}\r\nMode: {(doConvert ? "convert" : "extract")}\r\n" + string.Join("\r\n", failures);
        File.WriteAllText(Path.Combine(target, "conversion-report.txt"), report, new UTF8Encoding(false));
        if (failures.Count != 0) throw new InvalidOperationException($"{failures.Count} portfolios failed. See conversion-report.txt in the output folder.");
        progress.Report($"Completed: {success}; failed: 0.");
    }
}
