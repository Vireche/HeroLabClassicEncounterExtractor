using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using Microsoft.Web.WebView2.Core;

namespace HloUploader;

internal sealed class UploadRunner
{
    private readonly CoreWebView2 browser;
    private readonly Action<string> progress;
    private readonly Func<string, string?> chooseName;
    private readonly Func<string, bool> confirmSkip;
    private string campaign = "";

    public UploadRunner(CoreWebView2 browser, Action<string> progress, Func<string, string?> chooseName, Func<string, bool> confirmSkip)
    {
        this.browser = browser;
        this.progress = progress;
        this.chooseName = chooseName;
        this.confirmSkip = confirmSkip;
    }

    public async Task RunAsync(string root)
    {
        Uri location = new(browser.Source);
        string[] parts = location.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (location.Scheme != "https" || location.Host != "herolab.online" || parts.Length < 3 || parts[0] != "campaign" || parts[2] != "encounters")
            throw new InvalidOperationException("Open the destination campaign's Prepared Encounters folder before starting.");
        campaign = parts[1];
        if (!await Eval<bool>("!!document.querySelector('a[href=\"/select-character/PF\"]')"))
            throw new InvalidOperationException("The selected campaign is not Pathfinder 1, or its page has not finished loading.");
        string startUrl = browser.Source;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        string[] files = Directory.EnumerateFiles(root, "*.por", options).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0) throw new InvalidOperationException("No .por files were found in the extraction folder.");
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(startUrl + "\n" + root.ToUpperInvariant())));
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HlcEncounterUploader", "jobs");
        Directory.CreateDirectory(dir);
        string journalPath = Path.Combine(dir, key + ".json");
        var journal = File.Exists(journalPath)
            ? JsonSerializer.Deserialize<Dictionary<string, Job>>(File.ReadAllText(journalPath)) ?? throw new InvalidDataException("Invalid upload journal.")
            : new Dictionary<string, Job>();
        if (journal.Any(x => x.Value.State == "started"))
            throw new InvalidOperationException("A previous upload did not finish. Inspect the encounter before retrying. Journal: " + journalPath);

        int skipped = 0;
        for (int i = 0; i < files.Length; i++)
        {
            string file = files[i];
            string relative = Path.GetRelativePath(root, file);
            string fingerprint = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
            progress($"{i + 1}/{files.Length}: {relative}");
            string[] names = CastNames(file);
            string encounter = Path.GetFileNameWithoutExtension(file);
            if (encounter.Length >= 50)
            {
                encounter = chooseName(encounter) ?? throw new OperationCanceledException("A shorter encounter name is required.");
                if (string.IsNullOrWhiteSpace(encounter) || encounter.Length >= 50)
                    throw new InvalidOperationException("The encounter name must contain 1–49 characters.");
            }
            await Navigate(startUrl);
            await WaitForFolderContents();
            string? parent = Path.GetDirectoryName(relative);
            if (!string.IsNullOrEmpty(parent))
                foreach (string folder in parent.Split(Path.DirectorySeparatorChar))
                    await EnterFolder(folder);
            string[] existing = await Links("/scene-script/", encounter);
            if (existing.Length > 0)
            {
                if (existing.Length == 1 && journal.TryGetValue(relative, out Job? previous) &&
                    previous.State == "done" && previous.Fingerprint == fingerprint && previous.Url == existing[0])
                {
                    await Navigate(existing[0]);
                    await VerifyCast(names);
                    continue;
                }
                if (!confirmSkip(encounter)) throw new OperationCanceledException("Stopped at an existing encounter: " + encounter);
                skipped++;
                continue;
            }
            journal[relative] = new Job { State = "started", Fingerprint = fingerprint, Name = encounter, FolderUrl = browser.Source };
            SaveJournal(journalPath, journal);
            await Click("Add Encounter");
            await Click("Create New Encounter");
            await SetDialogText(encounter);
            await Click("Confirm create", true);
            await WaitFor("location.pathname.includes('/scene-script/') && !![...document.querySelectorAll('button')].find(e=>e.innerText.trim()==='Add NPC')");
            journal[relative].Url = browser.Source;
            SaveJournal(journalPath, journal);
            await Click("Add NPC");
            await Click("Upload Classic Portfolio");
            await WaitFor("!!document.querySelector('input[type=file][name=portfolioUpload]')");
            string filename = Path.GetFileName(file);
            int previousCount = (await StatusRows(filename)).Length;
            string doc = await browser.CallDevToolsProtocolMethodAsync("DOM.getDocument", "{}");
            using var document = JsonDocument.Parse(doc);
            int rootNode = document.RootElement.GetProperty("root").GetProperty("nodeId").GetInt32();
            string nodeJson = await browser.CallDevToolsProtocolMethodAsync("DOM.querySelector",
                JsonSerializer.Serialize(new { nodeId = rootNode, selector = "input[type=file][name=portfolioUpload]" }));
            using var node = JsonDocument.Parse(nodeJson);
            int nodeId = node.RootElement.GetProperty("nodeId").GetInt32();
            if (nodeId == 0) throw new InvalidOperationException("The portfolio upload input is missing.");
            await browser.CallDevToolsProtocolMethodAsync("DOM.setFileInputFiles", JsonSerializer.Serialize(new { nodeId, files = new[] { file } }));
            await WaitFor("document.body.innerText.includes('Upload Complete')", 120);
            bool succeeded = false;
            for (int attempt = 0; attempt < 120; attempt++)
            {
                await Click("Refresh", true);
                await Task.Delay(1500);
                string[] rows = await StatusRows(filename);
                if (rows.Length <= previousCount) continue;
                string newest = rows[0];
                if (newest.Contains("Import Succeeded", StringComparison.Ordinal)) { succeeded = true; break; }
                if (newest.Contains("Failed", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("HLO reported an import failure: " + newest);
            }
            if (!succeeded) throw new TimeoutException("HLO did not report a successful import. Check the encounter before retrying.");
            await Navigate(journal[relative].Url);
            await VerifyCast(names);
            journal[relative].State = "done";
            SaveJournal(journalPath, journal);
        }
        progress($"Finished. {files.Length - skipped} verified; {skipped} skipped.");
    }

    private async Task EnterFolder(string name)
    {
        string current = browser.Source;
        ValidateFolderPath(current);
        string[] links = (await Links("/encounters/", name)).Where(link => IsDirectFolder(current, link)).ToArray();
        if (links.Length > 1) throw new InvalidOperationException("Multiple matching folders: " + name);
        if (links.Length == 0)
        {
            await Click("Create Folder");
            await SetDialogText(name);
            await Click("Create Folder", true);
            for (int n = 0; n < 30 && links.Length == 0; n++)
            {
                await Task.Delay(500);
                links = (await Links("/encounters/", name)).Where(link => IsDirectFolder(current, link)).ToArray();
            }
            if (links.Length != 1) throw new InvalidOperationException("Could not uniquely locate created folder: " + name);
        }
        await Navigate(links[0]);
        await WaitForFolderContents();
    }

    private static void ValidateFolderPath(string url)
    {
        string[] parts = new Uri(url).AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3 || parts[2] != "encounters" || parts.Length == 4)
            throw new InvalidOperationException("Open the destination folder using its named link before uploading.");
    }

    internal static bool IsDirectFolder(string currentUrl, string candidateUrl)
    {
        var current = new Uri(currentUrl);
        var candidate = new Uri(candidateUrl);
        if (candidate.Scheme != current.Scheme || candidate.Host != current.Host) return false;
        string[] parent = current.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string[] child = candidate.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parent.Length < 3 || parent[2] != "encounters" || parent.Length == 4 ||
            child.Length < 5 || child[0] != parent[0] || child[1] != parent[1] || child[2] != "encounters")
            return false;
        string[] parentNames = parent.Skip(4).Select(Uri.UnescapeDataString).ToArray();
        string[] childNames = child.Skip(4).Select(Uri.UnescapeDataString).ToArray();
        return childNames.Length == parentNames.Length + 1 &&
            childNames.Take(parentNames.Length).SequenceEqual(parentNames, StringComparer.Ordinal);
    }

    private Task WaitForFolderContents() =>
        WaitFor("[...document.querySelectorAll('button')].some(e=>e.getClientRects().length && e.innerText.trim()==='Create Folder') && ![...document.querySelectorAll('body *')].some(e=>e.getClientRects().length && e.children.length===0 && e.innerText?.trim()==='Loading...')");

    private async Task<string[]> Links(string path, string name)
    {
        string script = $"[...document.querySelectorAll('a[href]')].filter(e=>e.getClientRects().length && e.getAttribute('href').includes({JsonSerializer.Serialize(path)}) && e.innerText.trim()==={JsonSerializer.Serialize(name)}).map(e=>e.href)";
        return (await Eval<string[]>(script) ?? []).Distinct(StringComparer.Ordinal).ToArray();
    }

    private async Task<string[]> StatusRows(string filename)
    {
        string prefix = JsonSerializer.Serialize(filename + " - ");
        return await Eval<string[]>($"[...document.querySelectorAll('[role=dialog] div')].filter(e=>(e.innerText||'').trim().startsWith({prefix}) && ![...e.children].some(c=>(c.innerText||'').trim().startsWith({prefix}))).map(e=>e.innerText.trim())") ?? [];
    }

    private async Task VerifyCast(string[] expected)
    {
        for (int n = 0; n < 60; n++)
        {
            string[] actual = await Eval<string[]>("[...document.querySelectorAll('a[href*=\"preview=script-cast\"]')].map(e=>e.innerText.trim().split('\\n')[0].trim())") ?? [];
            if (actual.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(expected.OrderBy(x => x, StringComparer.Ordinal))) return;
            await Task.Delay(1000);
        }
        throw new InvalidOperationException("Import succeeded, but the encounter cast does not match the portfolio. Inspect it before retrying.");
    }

    private async Task Navigate(string url)
    {
        EnsureOrigin();
        var target = new Uri(url);
        string[] parts = target.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (target.Scheme != "https" || target.Host != "herolab.online" || parts.Length < 2 || parts[0] != "campaign" || parts[1] != campaign)
            throw new InvalidOperationException("The destination is outside the selected campaign.");
        var completion = new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        ulong? navigationId = null;
        void Starting(object? sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (navigationId == null) navigationId = e.NavigationId;
        }
        void Completed(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (e.NavigationId == navigationId) completion.TrySetResult(e);
        }
        browser.NavigationStarting += Starting;
        browser.NavigationCompleted += Completed;
        try
        {
            browser.Navigate(url);
            CoreWebView2NavigationCompletedEventArgs result = await completion.Task.WaitAsync(TimeSpan.FromSeconds(60));
            if (!result.IsSuccess) throw new InvalidOperationException("HLO navigation failed: " + result.WebErrorStatus);
        }
        finally
        {
            browser.NavigationStarting -= Starting;
            browser.NavigationCompleted -= Completed;
        }
        string path = target.AbsolutePath;
        await WaitFor($"location.pathname==={JsonSerializer.Serialize(path)} && document.readyState==='complete' && !!document.querySelector('a[href=\"/select-character/PF\"]')", 60);
    }

    private void EnsureOrigin()
    {
        var uri = new Uri(browser.Source);
        string[] parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (uri.Scheme != "https" || uri.Host != "herolab.online" || parts.Length < 2 || parts[0] != "campaign" || parts[1] != campaign)
            throw new InvalidOperationException("Browser left the selected campaign. Upload stopped.");
    }

    private async Task Click(string label, bool dialog = false)
    {
        string scope = dialog ? "document.querySelector('[role=dialog]')" : "document";
        string expression = $"(()=>{{const s={scope}; if(!s)return false; const a=[...s.querySelectorAll('button')].filter(e=>e.getClientRects().length && e.innerText.trim()==={JsonSerializer.Serialize(label)} && !e.disabled); if(a.length!==1)return false; a[0].click(); return true;}})()";
        for (int i = 0; i < 20; i++)
        {
            if (await Eval<bool>(expression)) return;
            await Task.Delay(250);
        }
        throw new InvalidOperationException("Could not find a unique enabled button: " + label);
    }

    private async Task SetDialogText(string value)
    {
        await WaitFor("!!document.querySelector('[role=dialog] input:not([type=file])')");
        string expression = $"(()=>{{const d=document.querySelector('[role=dialog]');const a=[...d.querySelectorAll('input:not([type=file])')].filter(e=>e.getClientRects().length);if(a.length!==1)return false;Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(a[0],{JsonSerializer.Serialize(value)});a[0].dispatchEvent(new Event('input',{{bubbles:true}}));return true;}})()";
        if (!await Eval<bool>(expression)) throw new InvalidOperationException("Could not set the dialog name.");
        await Task.Delay(300);
    }

    private async Task WaitFor(string expression, int seconds = 30)
    {
        for (int i = 0; i < seconds * 2; i++)
        {
            if (await Eval<bool>(expression)) return;
            await Task.Delay(500);
        }
        throw new TimeoutException("HLO did not finish the expected step. Check the browser before retrying.");
    }

    private async Task<T?> Eval<T>(string expression)
    {
        EnsureOrigin();
        string json = await browser.ExecuteScriptAsync(expression);
        return JsonSerializer.Deserialize<T>(json);
    }

    private static string[] CastNames(string file)
    {
        using var zip = ZipFile.OpenRead(file);
        var entry = zip.GetEntry("index.xml") ?? throw new InvalidDataException("Portfolio has no index.xml: " + file);
        if (entry.Length > 64 * 1024 * 1024) throw new InvalidDataException("Portfolio index is too large.");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var xml = new XmlDocument { XmlResolver = null };
        xml.Load(reader);
        string[] names = xml.SelectNodes("//character")!.Cast<XmlElement>().Select(x => x.GetAttribute("name")).ToArray();
        if (names.Length == 0 || names.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException("Portfolio has no usable character names: " + file);
        return names;
    }

    private static void SaveJournal(string path, Dictionary<string, Job> jobs)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(jobs));
        File.Move(temp, path, true);
    }

    private sealed class Job
    {
        public string State { get; set; } = "";
        public string Fingerprint { get; set; } = "";
        public string Name { get; set; } = "";
        public string FolderUrl { get; set; } = "";
        public string Url { get; set; } = "";
    }
}
