#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HolySheet.Core.Config;
using HolySheet.Core.Csv;

namespace HolySheet.Core.Sources
{
    public sealed class PushOptions
    {
        public bool DryRun { get; set; }

        public bool Force { get; set; }

        public HttpMessageHandler? HttpHandler { get; set; }

        public GoogleEndpoints? GoogleEndpoints { get; set; }

        public IReadOnlyList<IGoogleCredentialProvider>? CredentialProviders { get; set; }
    }

    public enum PushTabStatus
    {
        InSync,

        Pushed,

        RemoteAhead,

        Conflict,

        Skipped
    }

    public sealed class PushedTab
    {
        public PushedTab(string workbook, string tab, string link, PushTabStatus status, int cellsWritten, bool created, string note = "")
        {
            Workbook = workbook;
            Tab = tab;
            Link = link;
            Status = status;
            CellsWritten = cellsWritten;
            Created = created;
            Note = note;
        }

        public string Workbook { get; }

        public string Tab { get; }

        public string Link { get; }

        public PushTabStatus Status { get; }

        public int CellsWritten { get; }

        public bool Created { get; }

        public string Note { get; }
    }

    public sealed class PushResult
    {
        internal PushResult(DiagnosticBag diagnostics, IReadOnlyList<PushedTab> tabs)
        {
            Diagnostics = diagnostics;
            Tabs = tabs;
        }

        public DiagnosticBag Diagnostics { get; }

        public IReadOnlyList<PushedTab> Tabs { get; }

        public bool Success => !Diagnostics.HasErrors;
    }

    public static class GooglePush
    {
        private const int DefaultRows = 1000;

        private const int DefaultColumns = 26;

        public static async Task<PushResult> RunAsync(HolySheetConfig runConfig, PushOptions options, CancellationToken cancellationToken)
        {
            Guard.NotNull(runConfig, nameof(runConfig));
            Guard.NotNull(options, nameof(options));
            var diagnostics = new DiagnosticBag();
            var tabs = new List<PushedTab>();
            var run = new Run(runConfig, options, diagnostics);
            using HttpClient client = options.HttpHandler == null ? new HttpClient() : new HttpClient(options.HttpHandler, disposeHandler: false);
            client.Timeout = TimeSpan.FromSeconds(100);

            var spreadsheets = new List<Spreadsheet>();
            foreach (SourceConfig source in runConfig.Sources.Where(source => source.IsRemote))
            {
                string location = source.Name ?? (source.Type == SourceType.GoogleFolder ? "Drive folder " + source.FolderId : source.SpreadsheetId ?? "");
                if (string.IsNullOrWhiteSpace(source.Snapshot))
                {
                    diagnostics.AddWarning(location, "The source has no snapshot folder, so there is nothing to push.", "Set \"snapshot\" on the source and build once online.");
                    continue;
                }

                try
                {
                    await run.PlanSourceAsync(client, source, location, spreadsheets, tabs, cancellationToken).ConfigureAwait(false);
                }
                catch (GoogleSourceException exception)
                {
                    diagnostics.AddError(location, exception.Message, exception.Hint);
                }
                catch (HttpRequestException exception)
                {
                    diagnostics.AddError(location, $"Google could not be reached: {exception.Message}", "Check the network connection and run push again.");
                }
                catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    diagnostics.AddError(location, "The request to Google timed out.", "Run push again.");
                }
            }

            foreach (Spreadsheet spreadsheet in spreadsheets)
            {
                foreach (TabPlan plan in spreadsheet.Plans.Where(plan => plan.Conflict))
                {
                    run.ReportConflict(plan);
                }
            }

            bool stopped = diagnostics.HasErrors;
            foreach (Spreadsheet spreadsheet in spreadsheets)
            {
                try
                {
                    await run.FinishAsync(client, spreadsheet, stopped, tabs, cancellationToken).ConfigureAwait(false);
                }
                catch (GoogleSourceException exception)
                {
                    diagnostics.AddError(spreadsheet.Workbook, exception.Message, exception.Hint);
                    stopped = true;
                }
                catch (HttpRequestException exception)
                {
                    diagnostics.AddError(spreadsheet.Workbook, $"Google could not be reached: {exception.Message}", "Check the network connection and run push again; tabs that were pushed already are in sync.");
                    stopped = true;
                }
                catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    diagnostics.AddError(spreadsheet.Workbook, "The request to Google timed out.", "Run push again; tabs that were pushed already are in sync.");
                    stopped = true;
                }
            }

            return new PushResult(diagnostics, tabs);
        }

        private sealed class Spreadsheet
        {
            public Spreadsheet(string workbook, string id, string link, string directory, GoogleSheetsSource helper, string bearer)
            {
                Workbook = workbook;
                Id = id;
                Link = link;
                Directory = directory;
                Helper = helper;
                Bearer = bearer;
            }

            public string Workbook { get; }

            public string Id { get; }

            public string Link { get; }

            public string Directory { get; }

            public GoogleSheetsSource Helper { get; }

            public string Bearer { get; }

            public List<TabPlan> Plans { get; } = new();
        }

        private sealed class Block
        {
            public Block(string range, List<List<string>> rows)
            {
                Range = range;
                Rows = rows;
            }

            public string Range { get; }

            public List<List<string>> Rows { get; }

            public int Cells => Rows.Sum(row => row.Count);
        }

        private sealed class TabPlan
        {
            public TabPlan(Spreadsheet spreadsheet, string tab, string fileName, bool isNew, string[][] local, string[][] remote, GridMergeResult? merge, bool conflict, bool hadBase, GoogleSheetRef? remoteTab = null)
            {
                RemoteTab = remoteTab;
                Spreadsheet = spreadsheet;
                Tab = tab;
                FileName = fileName;
                IsNew = isNew;
                Local = local;
                Remote = remote;
                Merge = merge;
                Conflict = conflict;
                HadBase = hadBase;
            }

            public GoogleSheetRef? RemoteTab { get; }

            public Spreadsheet Spreadsheet { get; }

            public string Tab { get; }

            public string FileName { get; }

            public bool IsNew { get; }

            public string[][] Local { get; }

            public string[][] Remote { get; }

            public GridMergeResult? Merge { get; }

            public bool Conflict { get; }

            public bool HadBase { get; }

            public string[][] Merged => Merge?.Merged ?? Local;

            public string Label => $"{Spreadsheet.Workbook} / {Tab}";
        }

        private sealed class Run
        {
            private readonly HolySheetConfig config;
            private readonly PushOptions options;
            private readonly DiagnosticBag diagnostics;
            private readonly GoogleEndpoints endpoints;

            public Run(HolySheetConfig config, PushOptions options, DiagnosticBag diagnostics)
            {
                this.config = config;
                this.options = options;
                this.diagnostics = diagnostics;
                endpoints = options.GoogleEndpoints ?? new GoogleEndpoints();
            }

            public async Task PlanSourceAsync(HttpClient client, SourceConfig source, string location, List<Spreadsheet> spreadsheets, List<PushedTab> tabs, CancellationToken cancellationToken)
            {
                string directory = config.Resolve(source.Snapshot!);
                string[] snapshotFolders = Array.Empty<string>();
                if (source.Type == SourceType.GoogleFolder)
                {
                    snapshotFolders = Directory.Exists(directory) ? Directory.GetDirectories(directory).Select(folder => Path.GetFileName(folder)).OrderBy(name => name, StringComparer.Ordinal).ToArray() : Array.Empty<string>();
                    if (snapshotFolders.Length == 0)
                    {
                        diagnostics.AddWarning(location, "The Drive folder has no saved snapshot yet, so there is nothing to push.", "Build once online; that build saves the snapshot.");
                        return;
                    }
                }

                var pushSource = new GoogleSheetsSource(source, config.BaseDirectory, BuiltinCsvParser.Instance, null, options.HttpHandler, endpoints, credentialProviders: options.CredentialProviders)
                {
                    Scopes = GoogleSheetsSource.PushScopes
                };
                GoogleSheetsSource.ResolvedAuth auth = await pushSource.ResolveAuthAsync(client, cancellationToken).ConfigureAwait(false);
                if (auth.Bearer == null)
                {
                    diagnostics.AddError(location, auth.ApiKey != null ? "An API key cannot write to a spreadsheet." : "A link-shared spreadsheet cannot be written without credentials.",
                        "Use a service account (auth.type serviceAccount) or an OAuth access token with the spreadsheets scope, and share the spreadsheet with that account as an editor.");
                    return;
                }

                var targets = new List<(string Workbook, string Id, string Link, string Directory)>();
                if (source.Type == SourceType.GoogleFolder)
                {
                    var folder = new GoogleFolderSource(source, config.BaseDirectory, BuiltinCsvParser.Instance, null, options.HttpHandler, endpoints, credentialProviders: options.CredentialProviders);
                    List<GoogleFolderSource.DriveFile> listed = await folder.ListFolderAsync(pushSource, client, auth, cancellationToken).ConfigureAwait(false);
                    var listedFolders = new HashSet<string>(StringComparer.Ordinal);
                    foreach (IGrouping<string, GoogleFolderSource.DriveFile> group in listed.GroupBy(file => GoogleSheetsSource.SafeFileName(file.Name), StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal))
                    {
                        listedFolders.Add(group.Key);
                        if (group.Count() > 1)
                        {
                            diagnostics.AddError($"{location} / {group.First().Name}", $"Files in the Drive folder share the snapshot folder name '{group.Key}': {string.Join(", ", group.Select(file => $"'{file.Name}' ({file.Id})"))}.",
                                "Rename all but one of them: the file name is the workbook name, and it must be unique.");
                            continue;
                        }

                        GoogleFolderSource.DriveFile file = group.Single();
                        string link = GoogleFolderSource.Link(file);
                        if (file.MimeType != GoogleFolderSource.SpreadsheetMimeType)
                        {
                            diagnostics.AddWarning($"{location} / {file.Name}", "The file is an .xlsx file, not a Google spreadsheet, so it is skipped.", "Convert it to a Google spreadsheet in Drive to push to it.");
                            tabs.Add(new PushedTab(file.Name, "", link, PushTabStatus.Skipped, 0, false, "an .xlsx file cannot be pushed"));
                            continue;
                        }

                        targets.Add((file.Name, file.Id, link, Path.Combine(directory, group.Key)));
                    }

                    foreach (string name in snapshotFolders.Where(name => !listedFolders.Contains(name)))
                    {
                        diagnostics.AddWarning($"{location} / {name}", "The Drive folder has no spreadsheet of this name, so the snapshot folder is skipped and nothing is created in Drive.", "Rename the file in Drive back, or delete the snapshot folder if the workbook was removed.");
                        tabs.Add(new PushedTab(name, "", GoogleFolderSource.FolderLink(source.FolderId ?? ""), PushTabStatus.Skipped, 0, false, "the Drive folder has no spreadsheet of this name"));
                    }
                }
                else
                {
                    string id = source.SpreadsheetId ?? "";
                    string workbook = source.Name ?? (Directory.Exists(directory) ? SnapshotIndex.Read(directory).Workbook : null) ?? id;
                    targets.Add((workbook, id, GoogleSheetsSource.SpreadsheetLink(id), directory));
                }

                foreach ((string workbook, string id, string link, string snapshot) in targets)
                {
                    if (!Directory.Exists(snapshot))
                    {
                        diagnostics.AddWarning($"{location} / {workbook}", "The workbook has no saved snapshot folder, so there is nothing to push.", "Build once online; that build saves the snapshot.");
                        continue;
                    }

                    var helper = new GoogleSheetsSource(new SourceConfig { Type = SourceType.Google, SpreadsheetId = id, Name = workbook, Auth = source.Auth }, config.BaseDirectory, BuiltinCsvParser.Instance, null, options.HttpHandler, endpoints, credentialProviders: options.CredentialProviders)
                    {
                        Scopes = GoogleSheetsSource.PushScopes,
                        PresetAuth = auth
                    };
                    var spreadsheet = new Spreadsheet(workbook, id, link, snapshot, helper, auth.Bearer);
                    await PlanSpreadsheetAsync(client, source, spreadsheet, tabs, cancellationToken).ConfigureAwait(false);
                    spreadsheets.Add(spreadsheet);
                }
            }

            private async Task PlanSpreadsheetAsync(HttpClient client, SourceConfig source, Spreadsheet spreadsheet, List<PushedTab> tabs, CancellationToken cancellationToken)
            {
                (_, List<GoogleSheetRef> remoteTabs) = await spreadsheet.Helper.ListTabsAsync(client, spreadsheet.Id, null, spreadsheet.Bearer, cancellationToken).ConfigureAwait(false);
                var byFile = new Dictionary<string, GoogleSheetRef>(StringComparer.OrdinalIgnoreCase);
                foreach (GoogleSheetRef tab in remoteTabs)
                {
                    string fileName = GoogleSheetsSource.SafeFileName(tab.Name) + ".csv";
                    if (byFile.TryGetValue(fileName, out GoogleSheetRef? other))
                    {
                        diagnostics.AddError(spreadsheet.Workbook, $"The tabs '{other.Name}' and '{tab.Name}' share the snapshot file name {fileName}, so they cannot be told apart.",
                            "Rename one of the tabs in Google so that their names differ by more than the characters / \\ : * ? \" < > |.");
                        return;
                    }

                    byFile[fileName] = tab;
                }

                string[] files = Directory.GetFiles(spreadsheet.Directory, "*.csv", SearchOption.TopDirectoryOnly);
                Array.Sort(files, StringComparer.Ordinal);
                var existing = new List<(string File, GoogleSheetRef Tab)>();
                var created = new List<string>();
                foreach (string file in files)
                {
                    string fileName = Path.GetFileName(file);
                    if (byFile.TryGetValue(fileName, out GoogleSheetRef? tab))
                    {
                        existing.Add((file, tab));
                    }
                    else
                    {
                        created.Add(file);
                    }
                }

                var remoteTexts = new Dictionary<string, string>(StringComparer.Ordinal);
                if (existing.Count > 0)
                {
                    foreach ((string name, string text) in await spreadsheet.Helper.FetchBatchAsync(client, spreadsheet.Id, existing.Select(item => item.Tab.Name).ToList(), null, spreadsheet.Bearer, cancellationToken).ConfigureAwait(false))
                    {
                        remoteTexts[name] = text;
                    }
                }

                foreach ((string file, GoogleSheetRef tab) in existing)
                {
                    string fileName = Path.GetFileName(file);
                    string label = $"{spreadsheet.Workbook} / {tab.Name}";
                    string[][] local;
                    string[][] remote;
                    try
                    {
                        local = BuiltinCsvParser.Instance.Parse(SourceFiles.ReadAllText(file)).ToArray();
                        remote = BuiltinCsvParser.Instance.Parse(remoteTexts[tab.Name]).ToArray();
                    }
                    catch (CsvFormatException exception)
                    {
                        diagnostics.AddError(label, $"The CSV could not be read: {exception.Message}", "Check the quotes around that line in the snapshot file; a cell that contains a quote must double it.");
                        continue;
                    }

                    string[][]? origin = null;
                    string? baseText = SnapshotBases.Read(config.BaseDirectory, spreadsheet.Id, fileName);
                    if (baseText != null)
                    {
                        try
                        {
                            origin = BuiltinCsvParser.Instance.Parse(baseText).ToArray();
                        }
                        catch (CsvFormatException)
                        {
                        }
                    }

                    GridMergeResult merge = GridMerge.Merge(origin, local, remote);
                    spreadsheet.Plans.Add(new TabPlan(spreadsheet, tab.Name, fileName, false, GridMerge.Normalize(local), GridMerge.Normalize(remote), merge, merge.HasConflict, origin != null, tab));
                }

                foreach (string file in created)
                {
                    string title = Path.GetFileNameWithoutExtension(file);
                    string[][] local;
                    try
                    {
                        local = GridMerge.Normalize(BuiltinCsvParser.Instance.Parse(SourceFiles.ReadAllText(file)).ToArray());
                    }
                    catch (CsvFormatException exception)
                    {
                        diagnostics.AddError($"{spreadsheet.Workbook} / {title}", $"The CSV could not be read: {exception.Message}", "Check the quotes around that line in the snapshot file; a cell that contains a quote must double it.");
                        continue;
                    }

                    var merge = new GridMergeResult(local, Array.Empty<CellConflict>(), false, local.Length > 0, false);
                    spreadsheet.Plans.Add(new TabPlan(spreadsheet, title, Path.GetFileName(file), true, local, Array.Empty<string[]>(), merge, false, true));
                }

                foreach (GoogleSheetRef tab in remoteTabs)
                {
                    bool wanted = source.Type != SourceType.Google || source.Sheets.Count == 0 || source.Sheets.Any(sheet => sheet.Name == tab.Name);
                    if (wanted && !files.Any(file => string.Equals(Path.GetFileName(file), GoogleSheetsSource.SafeFileName(tab.Name) + ".csv", StringComparison.OrdinalIgnoreCase)))
                    {
                        tabs.Add(new PushedTab(spreadsheet.Workbook, tab.Name, spreadsheet.Link, PushTabStatus.Skipped, 0, false, "Google has this tab, the snapshot does not; it is left alone"));
                    }
                }
            }

            public void ReportConflict(TabPlan plan)
            {
                GridMergeResult merge = plan.Merge!;
                if (options.Force)
                {
                    diagnostics.AddWarning(plan.Label, merge.ShapeConflict ? "--force: the snapshot replaces the whole tab in Google." : $"--force: the snapshot wins {merge.Conflicts.Count} cell(s) that changed on both sides.");
                    return;
                }

                var lines = new List<string>();
                string hint;
                if (merge.ShapeConflict && !plan.HadBase)
                {
                    IReadOnlyList<CellDifference> differences = GridMerge.Differences(plan.Local, plan.Remote);
                    lines.Add($"No earlier sync of this tab is recorded in this checkout, and the snapshot differs from Google in {differences.Count} cell(s).");
                    lines.AddRange(CellReport.Lines(differences, "snapshot", "Google"));
                    hint = "Run build --discard-local to take Google's content first, or pass --force to let the snapshot win.";
                }
                else if (merge.ShapeConflict)
                {
                    IReadOnlyList<CellDifference> differences = GridMerge.Differences(plan.Local, plan.Remote);
                    lines.Add($"Both the snapshot and Google changed since the last sync, and the tab's size differs, so cells cannot be matched ({differences.Count} cell(s) differ).");
                    lines.AddRange(CellReport.Lines(differences, "snapshot", "Google"));
                    hint = "Make the two sizes agree, or pass --force to let the snapshot win.";
                }
                else
                {
                    lines.Add($"{merge.Conflicts.Count} cell(s) changed in both the snapshot and Google since the last sync.");
                    lines.AddRange(CellReport.Lines(merge.Conflicts, "snapshot", "Google"));
                    hint = "Make the cells agree in the snapshot or in Google and push again, or pass --force to let the snapshot win.";
                }

                diagnostics.AddError(plan.Label, string.Join("\n", lines), hint);
            }

            public async Task FinishAsync(HttpClient client, Spreadsheet spreadsheet, bool stopped, List<PushedTab> tabs, CancellationToken cancellationToken)
            {
                var writes = new List<(TabPlan Plan, List<Block> Blocks)>();
                foreach (TabPlan plan in spreadsheet.Plans)
                {
                    if (plan.Conflict && !options.Force)
                    {
                        tabs.Add(new PushedTab(spreadsheet.Workbook, plan.Tab, spreadsheet.Link, PushTabStatus.Conflict, 0, false));
                        continue;
                    }

                    List<Block> blocks = plan.IsNew ? NewTabBlocks(plan) : ChangedBlocks(plan);
                    bool changed = plan.IsNew || blocks.Count > 0;
                    bool pulled = !GridMerge.AreEqual(plan.Merged, plan.Local);
                    if (!changed && !pulled)
                    {
                        tabs.Add(new PushedTab(spreadsheet.Workbook, plan.Tab, spreadsheet.Link, PushTabStatus.InSync, 0, false));
                        if (!stopped && !options.DryRun)
                        {
                            Record(spreadsheet, plan);
                        }

                        continue;
                    }

                    if (stopped)
                    {
                        tabs.Add(new PushedTab(spreadsheet.Workbook, plan.Tab, spreadsheet.Link, PushTabStatus.Skipped, 0, false, "not pushed because another tab stopped the push"));
                        continue;
                    }

                    writes.Add((plan, blocks));
                }

                if (stopped)
                {
                    return;
                }

                if (!options.DryRun)
                {
                    var grid = new List<JsonValue>();
                    foreach ((TabPlan plan, List<Block> blocks) in writes)
                    {
                        int rows = plan.Merged.Length;
                        int columns = plan.Merged.Length == 0 ? 0 : plan.Merged.Max(row => row.Length);
                        if (plan.IsNew)
                        {
                            JsonObject size = JsonValue.Object().Set("rowCount", Math.Max(rows, DefaultRows)).Set("columnCount", Math.Max(columns, DefaultColumns));
                            grid.Add(JsonValue.Object().Set("addSheet", JsonValue.Object().Set("properties", JsonValue.Object().Set("title", plan.Tab).Set("gridProperties", size))).ToValue());
                        }
                        else if (blocks.Count > 0 && plan.RemoteTab is { Rows: > 0, Columns: > 0 } remoteTab)
                        {
                            AppendDimension(grid, remoteTab.Gid, "ROWS", rows - remoteTab.Rows);
                            AppendDimension(grid, remoteTab.Gid, "COLUMNS", columns - remoteTab.Columns);
                        }
                    }

                    if (grid.Count > 0)
                    {
                        JsonObject request = JsonValue.Object().Set("requests", JsonValue.Array(grid));
                        string url = $"{endpoints.SheetsApi}/v4/spreadsheets/{Uri.EscapeDataString(spreadsheet.Id)}:batchUpdate";
                        await spreadsheet.Helper.SendAsync(client, HttpMethod.Post, url, request.ToValue().ToJson(indented: false), spreadsheet.Bearer, expectHtml: false, cancellationToken).ConfigureAwait(false);
                    }
                }

                foreach ((TabPlan plan, List<Block> blocks) in writes)
                {
                    bool changed = plan.IsNew || blocks.Count > 0;
                    int cells = blocks.Sum(block => block.Cells);
                    if (!options.DryRun)
                    {
                        if (blocks.Count > 0)
                        {
                            JsonObject body = JsonValue.Object().Set("valueInputOption", "RAW").Set("data", JsonValue.Array(blocks.Select(block =>
                                JsonValue.Object().Set("range", block.Range).Set("majorDimension", "ROWS").Set("values", JsonValue.Array(block.Rows.Select(row => JsonValue.Array(row)))).ToValue())));
                            string url = $"{endpoints.SheetsApi}/v4/spreadsheets/{Uri.EscapeDataString(spreadsheet.Id)}/values:batchUpdate";
                            await spreadsheet.Helper.SendAsync(client, HttpMethod.Post, url, body.ToValue().ToJson(indented: false), spreadsheet.Bearer, expectHtml: false, cancellationToken).ConfigureAwait(false);
                        }

                        Record(spreadsheet, plan);
                    }

                    tabs.Add(new PushedTab(spreadsheet.Workbook, plan.Tab, spreadsheet.Link, changed ? PushTabStatus.Pushed : PushTabStatus.RemoteAhead, changed ? cells : 0, plan.IsNew,
                        changed && !GridMerge.AreEqual(plan.Merged, plan.Local) ? "kept Google's changes to other cells" : ""));
                }
            }

            private static void AppendDimension(List<JsonValue> requests, long sheetId, string dimension, int length)
            {
                if (length > 0)
                {
                    requests.Add(JsonValue.Object().Set("appendDimension", JsonValue.Object().Set("sheetId", sheetId).Set("dimension", dimension).Set("length", length)).ToValue());
                }
            }

            private void Record(Spreadsheet spreadsheet, TabPlan plan)
            {
                string[][] merged = plan.Merged;
                string text = CsvWriter.Write(merged);
                if (!GridMerge.AreEqual(merged, plan.Local))
                {
                    File.WriteAllBytes(Path.Combine(spreadsheet.Directory, plan.FileName), new UTF8Encoding(false).GetBytes(text));
                }

                SnapshotBases.Write(config.BaseDirectory, spreadsheet.Id, plan.FileName, text);
            }

            private static List<Block> NewTabBlocks(TabPlan plan)
            {
                var blocks = new List<Block>();
                int width = plan.Merged.Length == 0 ? 0 : plan.Merged.Max(row => row.Length);
                if (width > 0)
                {
                    string range = $"{Quote(plan.Tab)}!A1:{CellOrigin.ColumnName(width - 1)}{plan.Merged.Length.ToString(CultureInfo.InvariantCulture)}";
                    blocks.Add(new Block(range, plan.Merged.Select(row => row.Concat(Enumerable.Repeat("", width - row.Length)).ToList()).ToList()));
                }

                return blocks;
            }

            private static List<Block> ChangedBlocks(TabPlan plan)
            {
                var blocks = new List<Block>();
                IReadOnlyList<CellDifference> differences = GridMerge.Differences(plan.Merged, plan.Remote);
                int index = 0;
                while (index < differences.Count)
                {
                    CellDifference first = differences[index];
                    var values = new List<string> { first.Left };
                    int last = first.Column;
                    index++;
                    while (index < differences.Count && differences[index].Row == first.Row && differences[index].Column == last + 1)
                    {
                        values.Add(differences[index].Left);
                        last++;
                        index++;
                    }

                    string range = first.Column == last
                        ? $"{Quote(plan.Tab)}!{first.A1}"
                        : $"{Quote(plan.Tab)}!{first.A1}:{CellOrigin.ColumnName(last)}{(first.Row + 1).ToString(CultureInfo.InvariantCulture)}";
                    blocks.Add(new Block(range, new List<List<string>> { values }));
                }

                return blocks;
            }

            private static string Quote(string tab) => "'" + tab.Replace("'", "''") + "'";
        }
    }
}
