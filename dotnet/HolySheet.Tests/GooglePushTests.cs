using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using HolySheet.Core;
using HolySheet.Core.Config;
using HolySheet.Core.Sources;

namespace HolySheet.Tests;

public sealed class FakeGoogle : HttpMessageHandler
{
    public const string Token = "push-token";

    public sealed class Tab(string name, long gid, List<List<string>> grid)
    {
        public string Name { get; } = name;

        public long Gid { get; } = gid;

        public List<List<string>> Grid { get; } = grid;

        public int Rows { get; set; } = Math.Max(1000, grid.Count);

        public int Columns { get; set; } = Math.Max(26, grid.Count == 0 ? 0 : grid.Max(row => row.Count));
    }

    public sealed class Spreadsheet(string id, string title)
    {
        public string Id { get; } = id;

        public string Title { get; set; } = title;

        public long Version { get; set; } = 1;

        public List<Tab> Tabs { get; } = [];
    }

    public sealed record Write(string SpreadsheetId, string Range, string[][] Values, string InputOption, bool AllStrings);

    public sealed record Folder(string Id, string Name, string MimeType);

    private readonly object gate = new();

    public Dictionary<string, Spreadsheet> Spreadsheets { get; } = new(StringComparer.Ordinal);

    public List<Folder> FolderFiles { get; } = [];

    public List<Write> Writes { get; } = [];

    public List<string> AddedTabs { get; } = [];

    public List<string> Requests { get; } = [];

    public List<string> GridChanges { get; } = [];

    public bool RefuseEverything { get; set; }

    public bool IgnoreAppendDimension { get; set; }

    public bool RequireWriteToken { get; set; } = true;

    public Spreadsheet Add(string id, string title, params (string Tab, string[][] Grid)[] tabs)
    {
        var spreadsheet = new Spreadsheet(id, title);
        foreach ((string tab, string[][] grid) in tabs)
        {
            AddTab(spreadsheet, tab, grid);
        }

        Spreadsheets[id] = spreadsheet;
        return spreadsheet;
    }

    public void Edit(string id, string tab, int row, int column, string value)
    {
        lock (gate)
        {
            Spreadsheet spreadsheet = Spreadsheets[id];
            SetCell(spreadsheet.Tabs.Single(item => item.Name == tab).Grid, row, column, value);
            spreadsheet.Version++;
        }
    }

    public string[][] Grid(string id, string tab) =>
        Spreadsheets[id].Tabs.Single(item => item.Name == tab).Grid.Select(row => row.ToArray()).ToArray();

    public bool HasTab(string id, string tab) => Spreadsheets[id].Tabs.Any(item => item.Name == tab);

    private static void AddTab(Spreadsheet spreadsheet, string name, string[][] grid) =>
        spreadsheet.Tabs.Add(new Tab(name, spreadsheet.Tabs.Count * 5L, grid.Select(row => row.ToList()).ToList()));

    private static void SetCell(List<List<string>> grid, int row, int column, string value)
    {
        while (grid.Count <= row)
        {
            grid.Add([]);
        }

        while (grid[row].Count <= column)
        {
            grid[row].Add("");
        }

        grid[row][column] = value;
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string Quote(string text) => JsonValue.From(text).ToJson(indented: false);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        string url = Uri.UnescapeDataString(request.RequestUri!.ToString());
        lock (gate)
        {
            Requests.Add($"{request.Method} {url}");
            if (RefuseEverything)
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }

            if (request.Method == HttpMethod.Post && RequireWriteToken && request.Headers.Authorization?.ToString() != "Bearer " + Token)
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            return Handle(request, url, body);
        }
    }

    private HttpResponseMessage Handle(HttpRequestMessage request, string url, string body)
    {
        if (url.StartsWith("https://drive.test/drive/v3/files/folder-id?", StringComparison.Ordinal))
        {
            return Json("""{ "id": "folder-id", "name": "Game Data", "mimeType": "application/vnd.google-apps.folder" }""");
        }

        if (url.StartsWith("https://drive.test/drive/v3/files?", StringComparison.Ordinal))
        {
            IEnumerable<string> files = FolderFiles.Select(file =>
                $$"""{ "id": "{{file.Id}}", "name": "{{file.Name}}", "mimeType": "{{file.MimeType}}", "version": "{{(Spreadsheets.TryGetValue(file.Id, out Spreadsheet? known) ? known.Version : 1)}}" }""");
            return Json("{ \"files\": [" + string.Join(",", files) + "] }");
        }

        Match version = Regex.Match(url, @"^https://drive\.test/drive/v3/files/([^/?]+)\?fields=version");
        if (version.Success)
        {
            return Spreadsheets.TryGetValue(version.Groups[1].Value, out Spreadsheet? file)
                ? Json($$"""{ "version": "{{file.Version}}" }""")
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (url.StartsWith("https://drive.test/drive/v3/files/xlsx-1?alt=media", StringComparison.Ordinal))
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(Repo.Fixture("Game.libreoffice.xlsx"))) };
        }

        Match route = Regex.Match(url, @"^https://sheets\.test/v4/spreadsheets/([^/?:]+)(/values:batchGet|/values:batchUpdate|:batchUpdate)?(\?.*)?$");
        if (!route.Success || !Spreadsheets.TryGetValue(route.Groups[1].Value, out Spreadsheet? spreadsheet))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        switch (route.Groups[2].Value)
        {
            case "":
            {
                IEnumerable<string> tabs = spreadsheet.Tabs.Select(tab => $$"""{ "properties": { "sheetId": {{tab.Gid}}, "title": {{Quote(tab.Name)}}, "gridProperties": { "rowCount": {{tab.Rows}}, "columnCount": {{tab.Columns}} } } }""");
                return Json($$"""{ "properties": { "title": {{Quote(spreadsheet.Title)}} }, "sheets": [{{string.Join(",", tabs)}}] }""");
            }
            case "/values:batchGet":
            {
                var ranges = new List<string>();
                foreach (string pair in route.Groups[3].Value.TrimStart('?').Split('&'))
                {
                    if (!pair.StartsWith("ranges=", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    string name = pair["ranges=".Length..];
                    name = name.Substring(1, name.Length - 2).Replace("''", "'");
                    Tab? tab = spreadsheet.Tabs.SingleOrDefault(item => item.Name == name);
                    if (tab == null)
                    {
                        return new HttpResponseMessage(HttpStatusCode.BadRequest);
                    }

                    List<List<string>> rows = tab.Grid.Select(row => row.ToList()).ToList();
                    foreach (List<string> row in rows)
                    {
                        while (row.Count > 0 && row[^1].Length == 0)
                        {
                            row.RemoveAt(row.Count - 1);
                        }
                    }

                    while (rows.Count > 0 && rows[^1].Count == 0)
                    {
                        rows.RemoveAt(rows.Count - 1);
                    }

                    string values = string.Join(",", rows.Select(row => "[" + string.Join(",", row.Select(Quote)) + "]"));
                    ranges.Add($$"""{ "range": {{Quote(name)}}, "values": [{{values}}] }""");
                }

                return Json("{ \"valueRanges\": [" + string.Join(",", ranges) + "] }");
            }
            case ":batchUpdate":
            {
                foreach (JsonValue item in JsonValue.Parse(body).AsObject!.GetArray("requests")!)
                {
                    JsonObject? append = item.AsObject!.GetObject("appendDimension");
                    if (append != null)
                    {
                        long sheetId = (long)append.GetNumber("sheetId")!.Value;
                        int length = (int)append.GetNumber("length")!.Value;
                        string dimension = append.GetString("dimension")!;
                        Tab target = spreadsheet.Tabs.Single(tab => tab.Gid == sheetId);
                        if (IgnoreAppendDimension)
                        {
                            continue;
                        }

                        if (dimension == "ROWS")
                        {
                            target.Rows += length;
                        }
                        else
                        {
                            target.Columns += length;
                        }

                        GridChanges.Add($"append {dimension} {length} {target.Name}");
                        continue;
                    }

                    JsonObject properties = item.AsObject!.GetObject("addSheet")!.GetObject("properties")!;
                    string title = properties.GetString("title")!;
                    if (HasTabNamed(spreadsheet, title))
                    {
                        return new HttpResponseMessage(HttpStatusCode.BadRequest);
                    }

                    AddTab(spreadsheet, title, []);
                    Tab added = spreadsheet.Tabs[^1];
                    JsonObject? size = properties.GetObject("gridProperties");
                    if (size != null)
                    {
                        added.Rows = (int)size.GetNumber("rowCount")!.Value;
                        added.Columns = (int)size.GetNumber("columnCount")!.Value;
                    }

                    GridChanges.Add($"add {title} {added.Rows}x{added.Columns}");
                    AddedTabs.Add($"{spreadsheet.Id}/{title}");
                }

                spreadsheet.Version++;
                return Json("{}");
            }
            case "/values:batchUpdate":
            {
                JsonObject root = JsonValue.Parse(body).AsObject!;
                string option = root.GetString("valueInputOption") ?? "";
                foreach (JsonValue entry in root.GetArray("data")!)
                {
                    JsonObject data = entry.AsObject!;
                    string range = data.GetString("range")!;
                    IReadOnlyList<JsonValue> rows = data.GetArray("values")!;
                    bool allStrings = rows.All(row => row.AsArray!.All(cell => cell.AsString != null));
                    string[][] values = rows.Select(row => row.AsArray!.Select(cell => cell.AsString ?? "").ToArray()).ToArray();
                    Writes.Add(new Write(spreadsheet.Id, range, values, option, allStrings));

                    Match address = Regex.Match(range, @"^'((?:[^']|'')*)'!([A-Z]+)(\d+)(?::([A-Z]+)(\d+))?$");
                    Assert.True(address.Success, range);
                    Tab tab = spreadsheet.Tabs.Single(item => item.Name == address.Groups[1].Value.Replace("''", "'"));
                    string endColumn = address.Groups[4].Success ? address.Groups[4].Value : address.Groups[2].Value;
                    int endRow = address.Groups[5].Success ? int.Parse(address.Groups[5].Value) : int.Parse(address.Groups[3].Value);
                    if (endRow > tab.Rows || ColumnIndex(endColumn) + 1 > tab.Columns)
                    {
                        return new HttpResponseMessage(HttpStatusCode.BadRequest)
                        {
                            Content = new StringContent($$"""{ "error": { "code": 400, "message": "Range ({{range}}) exceeds grid limits. Max rows: {{tab.Rows}}, max columns: {{tab.Columns}}", "status": "INVALID_ARGUMENT" } }""", Encoding.UTF8, "application/json")
                        };
                    }

                    int row0 = int.Parse(address.Groups[3].Value) - 1;
                    int column0 = ColumnIndex(address.Groups[2].Value);
                    for (int r = 0; r < values.Length; r++)
                    {
                        for (int c = 0; c < values[r].Length; c++)
                        {
                            SetCell(tab.Grid, row0 + r, column0 + c, values[r][c]);
                        }
                    }
                }

                spreadsheet.Version++;
                return Json("{}");
            }
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private static bool HasTabNamed(Spreadsheet spreadsheet, string title) => spreadsheet.Tabs.Any(tab => tab.Name == title);

    private static int ColumnIndex(string letters) => letters.Aggregate(0, (total, letter) => total * 26 + (letter - 'A' + 1)) - 1;
}

public sealed class PushTokenProvider : IGoogleCredentialProvider
{
    public List<string> Scopes { get; } = [];

    public Task<GoogleCredential> GetCredentialAsync(GoogleCredentialRequest request, CancellationToken cancellationToken)
    {
        Scopes.Add(request.Scopes);
        return Task.FromResult(GoogleCredential.FromAccessToken(FakeGoogle.Token));
    }
}

public class GooglePushTests
{
    private static readonly GoogleEndpoints Endpoints = new() { SheetsApi = "https://sheets.test", Docs = "https://docs.test", DriveApi = "https://drive.test", Wait = (_, _) => Task.CompletedTask };

    private static string[][] G(params string[] rows) => rows.Select(row => row.Length == 0 ? new string[0] : row.Split(',')).ToArray();

    private static string[][] Quest() => G("Key<int>,string,int", "Id,Name,Level", "", "1,First steps,1", "2,Goblins,3");

    private static string[][] Reward() => G("Key<int>,string", "Id,Title", "", "1,Gold");

    private sealed class Project : IDisposable
    {
        private readonly TempDir temp = new();

        public Project(SourceConfig source)
        {
            Google = new FakeGoogle();
            Provider = new PushTokenProvider();
            Config = new HolySheetConfig { BaseDirectory = temp.Path, Sources = { source }, CsvBackend = "builtin" };
        }

        public FakeGoogle Google { get; }

        public PushTokenProvider Provider { get; }

        public HolySheetConfig Config { get; }

        public string Path => temp.Path;

        public string Snapshot(params string[] parts) => temp.Combine(["snapshot", .. parts]);

        public string BaseFolder() => System.IO.Path.Combine(temp.Path, ".holysheet", "local", "base");

        public string BaseFile(string spreadsheetId, string file)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            string hex = Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(spreadsheetId))).ToLowerInvariant();
            return System.IO.Path.Combine(BaseFolder(), hex, file);
        }

        public BuildResult Build(bool discardLocal = false) =>
            TableBuild.Run(Config, new TableBuildOptions { HttpHandler = Google, GoogleEndpoints = Endpoints, CredentialProviders = [Provider], DiscardLocal = discardLocal });

        public PushResult Push(bool dryRun = false, bool force = false) =>
            GooglePush.RunAsync(Config, new PushOptions { HttpHandler = Google, GoogleEndpoints = Endpoints, CredentialProviders = [Provider], DryRun = dryRun, Force = force }, CancellationToken.None).GetAwaiter().GetResult();

        public void Dispose() => temp.Dispose();
    }

    private static SourceConfig Spreadsheet(string id = "sheet-1") => new()
    {
        Type = SourceType.Google, SpreadsheetId = id, Snapshot = "snapshot", Auth = { Type = GoogleAuthType.Custom, Provider = nameof(PushTokenProvider) }
    };

    private static SourceConfig DriveFolder() => new()
    {
        Type = SourceType.GoogleFolder, FolderId = "folder-id", Snapshot = "snapshot", Auth = { Type = GoogleAuthType.Custom, Provider = nameof(PushTokenProvider) }
    };

    private static Project Synced(params (string Tab, string[][] Grid)[] tabs)
    {
        var project = new Project(Spreadsheet());
        project.Google.Add("sheet-1", "Quests", tabs.Length == 0 ? [("Quest", Quest())] : tabs);
        BuildResult result = project.Build();
        Assert.True(result.Success, Sheets.Errors(result));
        return project;
    }

    private static void EditSnapshot(Project project, string tab, string oldText, string newText)
    {
        string path = project.Snapshot(tab + ".csv");
        string text = File.ReadAllText(path);
        Assert.Contains(oldText, text);
        File.WriteAllText(path, text.Replace(oldText, newText));
    }

    private static string Errors(PushResult result) => string.Join("\n", result.Diagnostics.Items.Select(item => item.ToString()));

    [Fact]
    public void A_local_edit_puts_exactly_the_changed_cells_into_Google_and_a_second_push_writes_nothing()
    {
        using Project project = Synced();
        string untouchedBefore = File.ReadAllText(project.Snapshot("Quest.csv"));
        EditSnapshot(project, "Quest", "1,First steps,1", "1,Hello,7");
        EditSnapshot(project, "Quest", "2,Goblins,3", "2,Goblins,9");

        PushResult result = project.Push();

        Assert.True(result.Success, Errors(result));
        Assert.Equal(["'Quest'!B4:C4", "'Quest'!C5"], project.Google.Writes.Select(write => write.Range));
        Assert.Equal(["Hello", "7"], project.Google.Writes[0].Values.Single());
        Assert.Equal(["9"], project.Google.Writes[1].Values.Single());
        Assert.All(project.Google.Writes, write =>
        {
            Assert.Equal("sheet-1", write.SpreadsheetId);
            Assert.Equal("RAW", write.InputOption);
            Assert.True(write.AllStrings);
        });
        Assert.Equal(G("Key<int>,string,int", "Id,Name,Level", "", "1,Hello,7", "2,Goblins,9"), project.Google.Grid("sheet-1", "Quest"));

        PushedTab tab = Assert.Single(result.Tabs);
        Assert.Equal((PushTabStatus.Pushed, 3, false, "Quests", "Quest"), (tab.Status, tab.CellsWritten, tab.Created, tab.Workbook, tab.Tab));
        Assert.NotEqual(untouchedBefore, File.ReadAllText(project.Snapshot("Quest.csv")));

        project.Google.Writes.Clear();
        PushResult again = project.Push();
        Assert.True(again.Success, Errors(again));
        Assert.Empty(project.Google.Writes);
        Assert.Equal(PushTabStatus.InSync, Assert.Single(again.Tabs).Status);

        BuildResult build = project.Build();
        Assert.True(build.Success, Sheets.Errors(build));
    }

    [Fact]
    public void Push_asks_for_the_write_scope_and_a_read_asks_for_the_read_scopes()
    {
        using Project project = Synced();
        EditSnapshot(project, "Quest", "2,Goblins,3", "2,Goblins,4");
        Assert.True(project.Push().Success);

        Assert.Equal(GoogleSheetsSource.ReadScopes, project.Provider.Scopes[0]);
        string pushScopes = project.Provider.Scopes[^1];
        Assert.Contains("auth/drive.readonly", pushScopes);
        Assert.Contains("auth/spreadsheets", pushScopes);
        Assert.DoesNotContain("spreadsheets.readonly", pushScopes);
    }

    [Fact]
    public void Google_changing_another_cell_keeps_both_changes_and_the_snapshot_gains_Googles_change()
    {
        using Project project = Synced();
        EditSnapshot(project, "Quest", "1,First steps,1", "1,Hello,1");
        project.Google.Edit("sheet-1", "Quest", 4, 1, "Orcs");

        PushResult result = project.Push();

        Assert.True(result.Success, Errors(result));
        Assert.Equal(["'Quest'!B4"], project.Google.Writes.Select(write => write.Range));
        Assert.Equal(G("Key<int>,string,int", "Id,Name,Level", "", "1,Hello,1", "2,Orcs,3"), project.Google.Grid("sheet-1", "Quest"));
        Assert.Equal("Key<int>,string,int\nId,Name,Level\n\n1,Hello,1\n2,Orcs,3\n", File.ReadAllText(project.Snapshot("Quest.csv")));
        Assert.Equal(File.ReadAllText(project.Snapshot("Quest.csv")), File.ReadAllText(project.BaseFile("sheet-1", "Quest.csv")));
    }

    [Fact]
    public void Google_changing_only_another_cell_pulls_it_into_the_snapshot_and_writes_nothing()
    {
        using Project project = Synced();
        project.Google.Edit("sheet-1", "Quest", 4, 1, "Orcs");

        PushResult result = project.Push();

        Assert.True(result.Success, Errors(result));
        Assert.Empty(project.Google.Writes);
        Assert.Equal(PushTabStatus.RemoteAhead, Assert.Single(result.Tabs).Status);
        Assert.Contains("2,Orcs,3", File.ReadAllText(project.Snapshot("Quest.csv")));
    }

    [Fact]
    public void Both_sides_changing_one_cell_stops_the_whole_push_before_any_write_and_names_the_cell()
    {
        using Project project = Synced(("Quest", Quest()), ("Reward", Reward()));
        EditSnapshot(project, "Quest", "1,First steps,1", "1,Hello,1");
        EditSnapshot(project, "Reward", "1,Gold", "1,Silver");
        project.Google.Edit("sheet-1", "Quest", 3, 1, "Elsewhere");

        PushResult result = project.Push();

        Assert.False(result.Success);
        Assert.Empty(project.Google.Writes);
        string errors = Errors(result);
        Assert.Contains("Quests / Quest", errors);
        Assert.Contains("B4", errors);
        Assert.Contains("\"First steps\"", errors);
        Assert.Contains("\"Hello\"", errors);
        Assert.Contains("\"Elsewhere\"", errors);
        Assert.Equal(PushTabStatus.Conflict, result.Tabs.Single(tab => tab.Tab == "Quest").Status);
        Assert.Equal(PushTabStatus.Skipped, result.Tabs.Single(tab => tab.Tab == "Reward").Status);
        Assert.Equal(G("Key<int>,string", "Id,Title", "", "1,Gold"), project.Google.Grid("sheet-1", "Reward"));
        Assert.Contains("1,Silver", File.ReadAllText(project.Snapshot("Reward.csv")));
    }

    [Fact]
    public void Force_writes_the_local_value_over_a_conflict()
    {
        using Project project = Synced();
        EditSnapshot(project, "Quest", "1,First steps,1", "1,Hello,1");
        project.Google.Edit("sheet-1", "Quest", 3, 1, "Elsewhere");

        PushResult result = project.Push(force: true);

        Assert.True(result.Success, Errors(result));
        Assert.Equal(["'Quest'!B4"], project.Google.Writes.Select(write => write.Range));
        Assert.Equal("Hello", project.Google.Grid("sheet-1", "Quest")[3][1]);
        Assert.Contains(result.Diagnostics.Items, item => item.Severity == Severity.Warning && item.Message.Contains("--force"));
        Assert.Equal(PushTabStatus.InSync, Assert.Single(project.Push().Tabs).Status);
    }

    [Fact]
    public void Dry_run_writes_nothing_to_Google_and_leaves_snapshot_and_base_byte_identical()
    {
        using Project project = Synced();
        EditSnapshot(project, "Quest", "1,First steps,1", "1,Hello,7");
        project.Google.Edit("sheet-1", "Quest", 4, 1, "Orcs");
        byte[] snapshot = File.ReadAllBytes(project.Snapshot("Quest.csv"));
        byte[] baseFile = File.ReadAllBytes(project.BaseFile("sheet-1", "Quest.csv"));

        PushResult result = project.Push(dryRun: true);

        Assert.True(result.Success, Errors(result));
        Assert.Empty(project.Google.Writes);
        Assert.Empty(project.Google.AddedTabs);
        Assert.DoesNotContain(project.Google.Requests, request => request.StartsWith("POST", StringComparison.Ordinal));
        PushedTab tab = Assert.Single(result.Tabs);
        Assert.Equal((PushTabStatus.Pushed, 2), (tab.Status, tab.CellsWritten));
        Assert.Equal(snapshot, File.ReadAllBytes(project.Snapshot("Quest.csv")));
        Assert.Equal(baseFile, File.ReadAllBytes(project.BaseFile("sheet-1", "Quest.csv")));
    }

    private static void AppendSnapshotRows(Project project, string tab, int fromId, int toId)
    {
        string path = project.Snapshot(tab + ".csv");
        var text = new StringBuilder(File.ReadAllText(path));
        for (int id = fromId; id <= toId; id++)
        {
            text.Append(id).Append(",Name ").Append(id).Append(",1\n");
        }

        File.WriteAllText(path, text.ToString());
    }

    [Fact]
    public void A_push_that_adds_rows_beyond_the_grid_grows_the_tab_first_and_writes_every_row()
    {
        using Project project = Synced();
        AppendSnapshotRows(project, "Quest", 3, 1200);

        PushResult result = project.Push();

        Assert.True(result.Success, Errors(result));
        string[][] grid = project.Google.Grid("sheet-1", "Quest");
        Assert.Equal(1200 + 3, grid.Length);
        Assert.Equal(["1200", "Name 1200", "1"], grid[^1]);
        FakeGoogle.Tab tab = project.Google.Spreadsheets["sheet-1"].Tabs.Single();
        Assert.True(tab.Rows >= grid.Length);
        Assert.Equal(["append ROWS 203 Quest"], project.Google.GridChanges);
        Assert.Equal(PushTabStatus.InSync, project.Push().Tabs.Single().Status);
    }

    [Fact]
    public void A_push_that_adds_a_27th_column_grows_the_columns()
    {
        using Project project = Synced();
        File.WriteAllText(project.Snapshot("Quest.csv"), "Key<int>,string,int" + new string(',', 24) + "\nId,Name,Level" + new string(',', 24) + "\n\n1,First steps,1" + new string(',', 23) + ",wide\n2,Goblins,3" + new string(',', 24) + "\n");

        PushResult result = project.Push();

        Assert.True(result.Success, Errors(result));
        Assert.Equal(["append COLUMNS 1 Quest"], project.Google.GridChanges);
        Assert.Equal("wide", project.Google.Grid("sheet-1", "Quest")[3][26]);
        Assert.Equal(27, project.Google.Spreadsheets["sheet-1"].Tabs.Single().Columns);
    }

    [Fact]
    public void A_new_tab_with_more_than_a_thousand_rows_is_created_at_that_size_with_its_content()
    {
        using Project project = Synced();
        var text = new StringBuilder("Key<int>,string\nId,Name\n\n");
        for (int id = 1; id <= 1100; id++)
        {
            text.Append(id).Append(",Item ").Append(id).Append('\n');
        }

        File.WriteAllText(project.Snapshot("Loot.csv"), text.ToString());

        PushResult result = project.Push();

        Assert.True(result.Success, Errors(result));
        Assert.Equal(["add Loot 1103x26"], project.Google.GridChanges);
        string[][] grid = project.Google.Grid("sheet-1", "Loot");
        Assert.Equal(1103, grid.Length);
        Assert.Equal(["1100", "Item 1100"], grid[^1]);
    }

    [Fact]
    public void A_tab_that_already_fits_sends_no_grid_request()
    {
        using Project project = Synced();
        EditSnapshot(project, "Quest", "1,First steps,1", "1,Hello,7");
        AppendSnapshotRows(project, "Quest", 3, 20);

        PushResult result = project.Push();

        Assert.True(result.Success, Errors(result));
        Assert.Empty(project.Google.GridChanges);
        Assert.DoesNotContain(project.Google.Requests, request => request.EndsWith("sheet-1:batchUpdate", StringComparison.Ordinal));
        Assert.Equal(20 + 3, project.Google.Grid("sheet-1", "Quest").Length);
    }

    [Fact]
    public void Dry_run_with_a_tab_that_needs_growth_sends_no_write_and_no_grid_request()
    {
        using Project project = Synced();
        AppendSnapshotRows(project, "Quest", 3, 1200);

        PushResult result = project.Push(dryRun: true);

        Assert.True(result.Success, Errors(result));
        Assert.DoesNotContain(project.Google.Requests, request => request.StartsWith("POST", StringComparison.Ordinal));
        Assert.Empty(project.Google.GridChanges);
        Assert.Empty(project.Google.Writes);
        Assert.Equal(1000, project.Google.Spreadsheets["sheet-1"].Tabs.Single().Rows);
    }

    [Fact]
    public void A_write_Google_rejects_shows_Googles_message_and_a_hint_that_fits_a_write()
    {
        using Project project = Synced();
        project.Google.IgnoreAppendDimension = true;
        AppendSnapshotRows(project, "Quest", 3, 1200);

        PushResult result = project.Push();

        Assert.False(result.Success);
        string errors = Errors(result);
        Assert.Contains("exceeds grid limits. Max rows: 1000, max columns: 26", errors);
        Assert.Contains("400", errors);
        Assert.DoesNotContain("--offline", errors);
        Assert.DoesNotContain("Try again later", errors);
    }

    [Fact]
    public void A_new_local_csv_becomes_a_new_tab_with_its_content()
    {
        using Project project = Synced();
        File.WriteAllText(project.Snapshot("Loot.csv"), "Key<int>,string\nId,Name\n\n1,\"Gold, shiny\"\n2,Silver\n");

        PushResult result = project.Push();

        Assert.True(result.Success, Errors(result));
        Assert.Equal(["sheet-1/Loot"], project.Google.AddedTabs);
        Assert.True(GridMerge.AreEqual([["Key<int>", "string"], ["Id", "Name"], [], ["1", "Gold, shiny"], ["2", "Silver"]], project.Google.Grid("sheet-1", "Loot")));
        PushedTab tab = result.Tabs.Single(item => item.Tab == "Loot");
        Assert.True(tab.Created);
        Assert.Equal(PushTabStatus.Pushed, tab.Status);

        Assert.Equal(PushTabStatus.InSync, project.Push().Tabs.Single(item => item.Tab == "Loot").Status);
        Assert.True(File.Exists(project.BaseFile("sheet-1", "Loot.csv")));
    }

    [Fact]
    public void A_tab_that_Google_has_and_the_snapshot_lacks_is_reported_and_left_alone()
    {
        using Project project = Synced(("Quest", Quest()), ("Reward", Reward()));
        File.Delete(project.Snapshot("Reward.csv"));

        PushResult result = project.Push();

        Assert.True(result.Success, Errors(result));
        Assert.Empty(project.Google.Writes);
        PushedTab skipped = result.Tabs.Single(tab => tab.Tab == "Reward");
        Assert.Equal(PushTabStatus.Skipped, skipped.Status);
        Assert.Contains("snapshot", skipped.Note);
        Assert.Equal(Reward(), project.Google.Grid("sheet-1", "Reward"));
    }

    [Fact]
    public void Without_a_base_a_differing_snapshot_is_refused_unless_forced()
    {
        using Project project = Synced();
        Directory.Delete(project.BaseFolder(), recursive: true);
        EditSnapshot(project, "Quest", "1,First steps,1", "1,Hello,1");

        PushResult refused = project.Push();

        Assert.False(refused.Success);
        Assert.Empty(project.Google.Writes);
        Assert.Contains("No earlier sync", Errors(refused));
        Assert.Contains("B4", Errors(refused));

        PushResult forced = project.Push(force: true);
        Assert.True(forced.Success, Errors(forced));
        Assert.Equal(["'Quest'!B4"], project.Google.Writes.Select(write => write.Range));
    }

    [Fact]
    public void Without_a_base_an_identical_snapshot_is_in_sync_and_records_the_base()
    {
        using Project project = Synced();
        Directory.Delete(project.BaseFolder(), recursive: true);

        PushResult result = project.Push();

        Assert.True(result.Success, Errors(result));
        Assert.Empty(project.Google.Writes);
        Assert.True(File.Exists(project.BaseFile("sheet-1", "Quest.csv")));
        Assert.Equal("*\n", File.ReadAllText(Path.Combine(project.Path, ".holysheet", "local", ".gitignore")));
    }

    [Fact]
    public void A_folder_pushes_each_spreadsheet_to_its_own_id_and_skips_an_xlsx_file_with_a_warning()
    {
        using var project = new Project(DriveFolder());
        project.Google.Add("sheet-a", "Quests", ("Quest", Quest()));
        project.Google.Add("sheet-b", "Rewards", ("Reward", Reward()));
        project.Google.FolderFiles.Add(new FakeGoogle.Folder("sheet-a", "Quests", "application/vnd.google-apps.spreadsheet"));
        project.Google.FolderFiles.Add(new FakeGoogle.Folder("sheet-b", "Rewards", "application/vnd.google-apps.spreadsheet"));
        project.Google.FolderFiles.Add(new FakeGoogle.Folder("xlsx-1", "Game.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"));
        BuildResult build = project.Build();
        Assert.True(build.Success, Sheets.Errors(build));

        EditSnapshot(project.Snapshot("Quests", "Quest.csv"), "1,First steps,1", "1,Hello,1");
        EditSnapshot(project.Snapshot("Rewards", "Reward.csv"), "1,Gold", "1,Silver");

        PushResult result = project.Push();

        Assert.True(result.Success, Errors(result));
        Assert.Equal([("sheet-a", "'Quest'!B4"), ("sheet-b", "'Reward'!B4")], project.Google.Writes.Select(write => (write.SpreadsheetId, write.Range)).OrderBy(write => write.SpreadsheetId));
        Assert.Equal("Hello", project.Google.Grid("sheet-a", "Quest")[3][1]);
        Assert.Equal("Silver", project.Google.Grid("sheet-b", "Reward")[3][1]);
        Assert.Contains(result.Diagnostics.Items, item => item.Severity == Severity.Warning && item.Location.Contains("Game.xlsx") && item.Message.Contains(".xlsx"));
        PushedTab xlsx = result.Tabs.Single(tab => tab.Workbook == "Game.xlsx");
        Assert.Equal(PushTabStatus.Skipped, xlsx.Status);
        Assert.Equal(["Quests", "Rewards"], result.Tabs.Where(tab => tab.Status == PushTabStatus.Pushed).Select(tab => tab.Workbook).OrderBy(name => name));
    }

    [Fact]
    public void A_folder_push_writes_to_the_spreadsheets_in_the_folder_even_when_workbooks_index_names_other_ones()
    {
        using var project = new Project(DriveFolder());
        project.Google.Add("sheet-a", "Quests", ("Quest", Quest()));
        project.Google.Add("sheet-copy", "Quests", ("Quest", Quest()));
        project.Google.FolderFiles.Add(new FakeGoogle.Folder("sheet-a", "Quests", "application/vnd.google-apps.spreadsheet"));
        Assert.True(project.Build().Success);
        Directory.CreateDirectory(Path.GetDirectoryName(project.BaseFile("sheet-copy", "Quest.csv"))!);
        File.Copy(project.BaseFile("sheet-a", "Quest.csv"), project.BaseFile("sheet-copy", "Quest.csv"));
        File.WriteAllText(project.Snapshot("workbooks.index"), "Quests\tQuests\thttps://docs.google.com/spreadsheets/d/sheet-copy/edit\n");
        EditSnapshot(project.Snapshot("Quests", "Quest.csv"), "1,First steps,1", "1,Hello,1");

        PushResult result = project.Push();

        Assert.True(result.Success, Errors(result));
        Assert.Equal([("sheet-a", "'Quest'!B4")], project.Google.Writes.Select(write => (write.SpreadsheetId, write.Range)));
        Assert.Equal("Hello", project.Google.Grid("sheet-a", "Quest")[3][1]);
        Assert.Equal("First steps", project.Google.Grid("sheet-copy", "Quest")[3][1]);
        Assert.Equal(["sheet-a"], result.Tabs.Where(tab => tab.Status == PushTabStatus.Pushed).Select(tab => tab.Link.Split('/')[5]));
    }

    [Fact]
    public void A_snapshot_folder_without_a_spreadsheet_of_that_name_in_the_Drive_folder_is_skipped_and_nothing_is_created()
    {
        using var project = new Project(DriveFolder());
        project.Google.Add("sheet-a", "Quests", ("Quest", Quest()));
        project.Google.Add("sheet-b", "Rewards", ("Reward", Reward()));
        project.Google.FolderFiles.Add(new FakeGoogle.Folder("sheet-a", "Quests", "application/vnd.google-apps.spreadsheet"));
        project.Google.FolderFiles.Add(new FakeGoogle.Folder("sheet-b", "Rewards", "application/vnd.google-apps.spreadsheet"));
        Assert.True(project.Build().Success);
        project.Google.FolderFiles.RemoveAll(file => file.Id == "sheet-b");
        EditSnapshot(project.Snapshot("Quests", "Quest.csv"), "1,First steps,1", "1,Hello,1");
        EditSnapshot(project.Snapshot("Rewards", "Reward.csv"), "1,Gold", "1,Silver");

        PushResult result = project.Push();

        Assert.True(result.Success, Errors(result));
        Assert.Equal([("sheet-a", "'Quest'!B4")], project.Google.Writes.Select(write => (write.SpreadsheetId, write.Range)));
        Assert.Equal("Gold", project.Google.Grid("sheet-b", "Reward")[3][1]);
        Assert.Empty(project.Google.AddedTabs);
        Assert.DoesNotContain(project.Google.Requests, request => request.Contains("sheet-b", StringComparison.Ordinal) && request.StartsWith("POST", StringComparison.Ordinal));
        PushedTab skipped = Assert.Single(result.Tabs, tab => tab.Workbook == "Rewards");
        Assert.Equal(PushTabStatus.Skipped, skipped.Status);
        Assert.Contains("no spreadsheet", skipped.Note);
    }

    private static void EditSnapshot(string path, string oldText, string newText)
    {
        string text = File.ReadAllText(path);
        Assert.Contains(oldText, text);
        File.WriteAllText(path, text.Replace(oldText, newText));
    }

    [Fact]
    public void A_local_edit_blocks_an_online_build_and_names_the_cell()
    {
        using Project project = Synced();
        EditSnapshot(project, "Quest", "1,First steps,1", "1,Hello,1");

        BuildResult result = project.Build();

        Assert.False(result.Success);
        string errors = Sheets.Errors(result);
        Assert.Contains("Quests / Quest", errors);
        Assert.Contains("B4", errors);
        Assert.Contains("\"Hello\"", errors);
        Assert.Contains("\"First steps\"", errors);
        Assert.Contains("holysheet push", errors);
        Assert.Contains("--discard-local", errors);
        Assert.Contains("1,Hello,1", File.ReadAllText(project.Snapshot("Quest.csv")));
    }

    [Fact]
    public void The_guard_lists_at_most_twenty_cells()
    {
        using Project project = Synced();
        File.WriteAllText(project.Snapshot("Quest.csv"), "Key<int>,string,int\nId,Name,Level\n\n" + string.Join("\n", Enumerable.Range(1, 30).Select(row => $"{row},n{row},{row}")) + "\n");

        string errors = Sheets.Errors(project.Build());

        Assert.Equal(20, Regex.Matches(errors, @"^\s+[A-Z]+\d+: snapshot", RegexOptions.Multiline).Count);
        Assert.Contains("and ", errors);
        Assert.Contains("more cells", errors);
    }

    [Fact]
    public void Discard_local_takes_Googles_content_back_into_the_snapshot()
    {
        using Project project = Synced();
        EditSnapshot(project, "Quest", "1,First steps,1", "1,Hello,1");

        BuildResult result = project.Build(discardLocal: true);

        Assert.True(result.Success, Sheets.Errors(result));
        Assert.Equal("Key<int>,string,int\nId,Name,Level\n\n1,First steps,1\n2,Goblins,3\n", File.ReadAllText(project.Snapshot("Quest.csv")));
        Assert.True(project.Build().Success);
    }

    [Fact]
    public void Without_a_base_an_online_build_overwrites_the_snapshot_as_before_and_records_the_base()
    {
        using var project = new Project(Spreadsheet());
        project.Google.Add("sheet-1", "Quests", ("Quest", Quest()));
        Directory.CreateDirectory(project.Snapshot());
        File.WriteAllText(project.Snapshot("Quest.csv"), "Key<int>,string,int\nId,Name,Level\n\n9,Local only,9\n");

        BuildResult result = project.Build();

        Assert.True(result.Success, Sheets.Errors(result));
        Assert.Equal("Key<int>,string,int\nId,Name,Level\n\n1,First steps,1\n2,Goblins,3\n", File.ReadAllText(project.Snapshot("Quest.csv")));
        Assert.Equal(File.ReadAllText(project.Snapshot("Quest.csv")), File.ReadAllText(project.BaseFile("sheet-1", "Quest.csv")));
    }

    [Fact]
    public void A_snapshot_that_only_lags_Google_builds_without_error_and_catches_up()
    {
        using Project project = Synced();
        project.Google.Edit("sheet-1", "Quest", 4, 1, "Orcs");

        BuildResult result = project.Build();

        Assert.True(result.Success, Sheets.Errors(result));
        Assert.Contains("2,Orcs,3", File.ReadAllText(project.Snapshot("Quest.csv")));
    }

    [Fact]
    public void The_guard_also_protects_the_snapshot_of_a_Drive_folder_workbook()
    {
        using var project = new Project(DriveFolder());
        project.Google.Add("sheet-a", "Quests", ("Quest", Quest()));
        project.Google.FolderFiles.Add(new FakeGoogle.Folder("sheet-a", "Quests", "application/vnd.google-apps.spreadsheet"));
        Assert.True(project.Build().Success);
        EditSnapshot(project.Snapshot("Quests", "Quest.csv"), "1,First steps,1", "1,Hello,1");

        BuildResult blocked = project.Build();

        Assert.False(blocked.Success);
        Assert.Contains("Quests / Quest", Sheets.Errors(blocked));
        Assert.Contains("B4", Sheets.Errors(blocked));
        Assert.True(project.Build(discardLocal: true).Success);
    }

    [Fact]
    public void A_push_with_an_API_key_says_that_a_key_cannot_write()
    {
        var source = Spreadsheet();
        source.Auth = new GoogleAuthConfig { Type = GoogleAuthType.ApiKey, ApiKey = "KEY" };
        using var project = new Project(source);
        project.Google.Add("sheet-1", "Quests", ("Quest", Quest()));
        Assert.True(project.Build().Success);
        EditSnapshot(project, "Quest", "1,First steps,1", "1,Hello,1");

        PushResult result = project.Push();

        Assert.False(result.Success);
        Assert.Contains("An API key cannot write", Errors(result));
        Assert.DoesNotContain(project.Google.Requests, request => request.StartsWith("POST", StringComparison.Ordinal));
    }

    [Fact]
    public void A_refused_push_names_the_scopes_that_were_requested()
    {
        const string variable = "HOLYSHEET_PUSH_TEST_TOKEN";
        Environment.SetEnvironmentVariable(variable, "token");
        try
        {
            var source = Spreadsheet();
            source.Auth = new GoogleAuthConfig { Type = GoogleAuthType.AccessToken, AccessTokenEnv = variable };
            using var project = new Project(source);
            project.Google.Add("sheet-1", "Quests", ("Quest", Quest()));
            Directory.CreateDirectory(project.Snapshot());
            project.Google.RefuseEverything = true;

            PushResult push = project.Push();
            Assert.False(push.Success);
            Assert.Contains("lacks the scopes drive.readonly and spreadsheets.", Errors(push));
            Assert.DoesNotContain("spreadsheets.readonly", Errors(push));

            string read = Sheets.Errors(project.Build());
            Assert.Contains("lacks the scopes drive.readonly and spreadsheets.readonly.", read);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }
}

[Collection("console")]
public class PushCommandTests
{
    private const string TokenVariable = "HOLYSHEET_PUSH_CLI_TOKEN";

    private static (int ExitCode, string Output, string Error) Run(string directory, params string[] args)
    {
        TextWriter previousOut = Console.Out;
        TextWriter previousError = Console.Error;
        string previousDirectory = Directory.GetCurrentDirectory();
        var output = new StringWriter();
        var error = new StringWriter();
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            Directory.SetCurrentDirectory(directory);
            int exitCode = HolySheet.Cli.Program.Main(args).GetAwaiter().GetResult();
            return (exitCode, output.ToString(), error.ToString());
        }
        finally
        {
            Directory.SetCurrentDirectory(previousDirectory);
            Console.SetOut(previousOut);
            Console.SetError(previousError);
        }
    }

    private sealed class Cli : IDisposable
    {
        private readonly TempDir temp = new();

        public Cli()
        {
            Google = new FakeGoogle();
            Google.Add("sheet-1", "Quests", ("Quest", [["Key<int>", "string", "int"], ["Id", "Name", "Level"], [], ["1", "First steps", "1"], ["2", "Goblins", "3"]]));
            Environment.SetEnvironmentVariable(TokenVariable, FakeGoogle.Token);
            var config = new HolySheetConfig
            {
                BaseDirectory = temp.Path, CsvBackend = "builtin",
                Sources = { new SourceConfig { Type = SourceType.Google, SpreadsheetId = "sheet-1", Snapshot = "snapshot", Auth = { Type = GoogleAuthType.AccessToken, AccessTokenEnv = TokenVariable } } }
            };
            config.Save(Path.Combine(temp.Path, "holysheet.json"));
            HolySheet.Cli.Program.GoogleHandler = Google;
            HolySheet.Cli.Program.GoogleEndpoints = new GoogleEndpoints { SheetsApi = "https://sheets.test", Docs = "https://docs.test", DriveApi = "https://drive.test", Wait = (_, _) => Task.CompletedTask };
        }

        public FakeGoogle Google { get; }

        public string SnapshotFile => temp.Combine("snapshot", "Quest.csv");

        public (int ExitCode, string Output, string Error) Run(params string[] args) => PushCommandTests.Run(temp.Path, args);

        public void Dispose()
        {
            HolySheet.Cli.Program.GoogleHandler = null;
            HolySheet.Cli.Program.GoogleEndpoints = null;
            Environment.SetEnvironmentVariable(TokenVariable, null);
            temp.Dispose();
        }
    }

    [Fact]
    public void Push_end_to_end_reports_pushes_conflicts_and_honours_dry_run_and_force()
    {
        using var cli = new Cli();
        Assert.Equal(0, cli.Run("check").ExitCode);
        File.WriteAllText(cli.SnapshotFile, File.ReadAllText(cli.SnapshotFile).Replace("1,First steps,1", "1,Hello,1"));

        (int exitCode, string output, _) = cli.Run("build");
        Assert.Equal(1, exitCode);
        Assert.Contains("--discard-local", output);

        (exitCode, output, _) = cli.Run("push", "--dry-run");
        Assert.Equal(0, exitCode);
        Assert.Contains("dry run: would push 1 cells", output);
        Assert.Contains("pushed", output);
        Assert.Empty(cli.Google.Writes);

        cli.Google.Edit("sheet-1", "Quest", 3, 1, "Elsewhere");
        (exitCode, output, string error) = cli.Run("push");
        Assert.Equal(1, exitCode);
        Assert.Contains("Quests / Quest", output + error);
        Assert.Contains("B4", output + error);
        Assert.Contains("conflict", output);
        Assert.Empty(cli.Google.Writes);

        (exitCode, output, _) = cli.Run("push", "--json");
        Assert.Equal(1, exitCode);
        JsonObject document = JsonValue.Parse(output).AsObject!;
        Assert.Equal(false, document.GetBoolean("success"));
        Assert.Equal("conflict", document.GetArray("tabs")![0].AsObject!.GetString("status"));

        (exitCode, output, _) = cli.Run("push", "--force");
        Assert.Equal(0, exitCode);
        Assert.Equal(["'Quest'!B4"], cli.Google.Writes.Select(write => write.Range));
        Assert.Contains("pushed 1 cells to 1 tabs", output);

        (exitCode, output, _) = cli.Run("push", "--json");
        Assert.Equal(0, exitCode);
        document = JsonValue.Parse(output).AsObject!;
        Assert.Equal(true, document.GetBoolean("success"));
        Assert.Equal("in sync", document.GetArray("tabs")![0].AsObject!.GetString("status"));
    }

    [Fact]
    public void Check_with_discard_local_takes_Googles_content_and_push_rejects_unknown_flags()
    {
        using var cli = new Cli();
        Assert.Equal(0, cli.Run("check").ExitCode);
        File.WriteAllText(cli.SnapshotFile, File.ReadAllText(cli.SnapshotFile).Replace("1,First steps,1", "1,Hello,1"));
        Assert.Equal(1, cli.Run("check").ExitCode);

        Assert.Equal(0, cli.Run("check", "--discard-local").ExitCode);
        Assert.Contains("1,First steps,1", File.ReadAllText(cli.SnapshotFile));
        Assert.Equal(2, cli.Run("push", "--nope").ExitCode);
        Assert.Contains("--dry-run", cli.Run("help").Output);
    }
}
