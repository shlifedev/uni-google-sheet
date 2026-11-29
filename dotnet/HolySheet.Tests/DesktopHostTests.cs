using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using HolySheet.Desktop.Host;

namespace HolySheet.Tests;

public sealed class DesktopHostTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly StringWriter _wire = new();
    private readonly RpcServer _server;
    private readonly ConcurrentQueue<JsonObject> _notifications = new();

    public DesktopHostTests()
    {
        _server = new RpcServer(new StringReader(""), new NotificationWriter(_wire, _notifications));
    }

    public void Dispose()
    {
        _temp.Dispose();
    }

    private async Task<JsonObject> Call(string method, JsonObject? parameters = null) =>
        (JsonObject)(await _server.DispatchAsync(method, parameters ?? new JsonObject()))!;

    private Task<JsonObject> Run(bool commit, params string[] only) =>
        Call("run", new JsonObject { ["commit"] = commit, ["only"] = new JsonArray(only.Select(item => (JsonNode?)item).ToArray()) });

    private async Task<JsonObject> InitSample()
    {
        JsonObject state = await Call("project.init", new JsonObject { ["dir"] = _temp.Path, ["sample"] = true });
        Assert.True(state["hasConfig"]!.GetValue<bool>());
        return state;
    }

    private async Task OpenGameData()
    {
        CopyDirectory(Repo.SampleData, _temp.Path);
        await Call("project.open", new JsonObject { ["path"] = _temp.Combine("holysheet.memorypack.json") });
        JsonObject result = await Run(commit: false);
        Assert.Equal("checked", result["status"]!.GetValue<string>());
    }

    private string LocalProfilesPath => _temp.Combine(".holysheet", "local", "profiles.json");

    private string ConfigPath => _temp.Combine("holysheet.json");

    private static JsonObject Profiles(JsonObject state) => state["profiles"]!.AsObject();

    private static IEnumerable<JsonObject> Items(JsonObject state) => Profiles(state)["items"]!.AsArray().Select(item => item!.AsObject());

    private static JsonObject Item(JsonObject state, string? name) => Items(state).Single(item => item["name"]?.GetValue<string>() == name);

    private static string[] Names(JsonObject state) => Items(state).Skip(1).Select(item => item["name"]!.GetValue<string>()).ToArray();

    private static readonly string[] SectionKeys = ["sources", "output", "codegen", "sheet", "csv", "signing", "build"];

    private static string[] KeysOf(string json, string profile, bool local = false)
    {
        JsonObject root = JsonNode.Parse(json)!.AsObject();
        return root["profiles"]![profile]!.AsObject().Select(member => member.Key).ToArray();
    }

    private Task<JsonObject> SaveProfile(string? name, JsonObject config) =>
        Call("profile.save", new JsonObject { ["name"] = name, ["config"] = config.DeepClone() });

    private void EditConfigFile(Action<JsonObject> edit)
    {
        JsonObject root = JsonNode.Parse(File.ReadAllText(ConfigPath))!.AsObject();
        edit(root);
        File.WriteAllText(ConfigPath, root.ToJsonString());
    }

    [Fact]
    public async Task A_project_without_profiles_lists_only_Default_and_writes_no_local_file()
    {
        JsonObject state = await InitSample();

        JsonObject profiles = Profiles(state);
        Assert.Null(profiles["active"]);
        Assert.Equal("none", profiles["selectedBy"]!.GetValue<string>());
        Assert.Null(profiles["error"]);
        JsonObject standard = Assert.Single(profiles["items"]!.AsArray())!.AsObject();
        Assert.Null(standard["name"]);
        Assert.False(standard["local"]!.GetValue<bool>());
        Assert.Null(standard["error"]);
        Assert.False(File.Exists(LocalProfilesPath));
    }

    [Fact]
    public async Task Default_is_the_first_item_and_holds_the_top_level_settings_without_profile_keys()
    {
        JsonObject state = await InitSample();
        await Call("profile.add", new JsonObject { ["name"] = "Dev", ["local"] = false });
        state = await Call("project.state");

        JsonObject standard = Items(state).First();
        Assert.Null(standard["name"]);
        Assert.Equal(["Dev"], Names(state));
        JsonObject config = standard["config"]!.AsObject();
        Assert.Equal(SectionKeys.Where(key => key != "signing"), config.Select(member => member.Key));
        Assert.Equal(state["config"]!["output"]!.ToJsonString(), config["output"]!.ToJsonString());
        Assert.Null(config["profile"]);
        Assert.Null(config["profiles"]);
        Assert.NotNull(state["config"]!["profiles"]);
        Assert.True(standard["sources"]![0]!["exists"]!.GetValue<bool>());
        Assert.False(standard["keyFileExists"]!.GetValue<bool>());
        Assert.False(standard["keyIgnored"]!.GetValue<bool>());
    }

    [Fact]
    public async Task profile_add_copies_every_section_of_Default_into_the_asked_file()
    {
        JsonObject state = await InitSample();
        int top = state["config"]!["sources"]!.AsArray().Count;

        state = await Call("profile.add", new JsonObject { ["name"] = "Shared", ["local"] = false });
        Assert.False(File.Exists(LocalProfilesPath));
        Assert.Equal(SectionKeys, KeysOf(File.ReadAllText(ConfigPath), "Shared"));
        JsonObject shared = Item(state, "Shared");
        Assert.False(shared["local"]!.GetValue<bool>());
        Assert.Null(shared["error"]);
        Assert.Equal(top, shared["config"]!["sources"]!.AsArray().Count);
        Assert.Equal(top, shared["sources"]!.AsArray().Count);
        Assert.NotNull(shared["sources"]![0]!["exists"]);
        Assert.Equal(Item(state, null)["config"]!.ToJsonString(), shared["config"]!.ToJsonString());

        string configBefore = File.ReadAllText(ConfigPath);
        state = await Call("profile.add", new JsonObject { ["name"] = "Mine", ["local"] = true });
        Assert.Equal(configBefore, File.ReadAllText(ConfigPath));
        Assert.Contains("\"Mine\"", File.ReadAllText(LocalProfilesPath));
        Assert.Equal(SectionKeys, JsonNode.Parse(File.ReadAllText(LocalProfilesPath))!["profiles"]!["Mine"]!.AsObject().Select(member => member.Key));
        Assert.True(Item(state, "Mine")["local"]!.GetValue<bool>());
        Assert.True(File.Exists(_temp.Combine(".holysheet", "local", ".gitignore")));
        Assert.Equal(["Mine", "Shared"], Names(state));
    }

    [Fact]
    public async Task profile_add_from_a_profile_copies_that_profiles_whole_settings()
    {
        await InitSample();
        EditConfigFile(root => root["profiles"] = new JsonObject
        {
            ["Sparse"] = new JsonObject { ["codegen"] = new JsonObject { ["namespace"] = "Sparse.Ns" } }
        });
        string configBefore = File.ReadAllText(ConfigPath);

        JsonObject state = await Call("profile.add", new JsonObject { ["name"] = "Copy", ["local"] = true, ["from"] = "Sparse" });

        Assert.Equal(configBefore, File.ReadAllText(ConfigPath));
        Assert.Equal(SectionKeys, JsonNode.Parse(File.ReadAllText(LocalProfilesPath))!["profiles"]!["Copy"]!.AsObject().Select(member => member.Key));
        JsonObject copy = Item(state, "Copy")["config"]!.AsObject();
        Assert.Equal("Sparse.Ns", copy["codegen"]!["namespace"]!.GetValue<string>());
        Assert.Equal(Item(state, null)["config"]!["output"]!.ToJsonString(), copy["output"]!.ToJsonString());
        Assert.Equal(["sources", "codegen"], Item(state, "Sparse")["config"]!.AsObject().Select(member => member.Key).Where(key => key is "sources" or "codegen"));

        RpcException missing = await Assert.ThrowsAsync<RpcException>(() => Call("profile.add", new JsonObject { ["name"] = "Other", ["local"] = true, ["from"] = "Nope" }));
        Assert.Contains("'Nope' does not exist", missing.Message);
        Assert.DoesNotContain("Other", File.ReadAllText(LocalProfilesPath));
    }

    [Fact]
    public async Task profile_add_with_no_name_takes_the_first_free_ProfileN_and_says_which()
    {
        await InitSample();

        JsonObject first = await Call("profile.add", new JsonObject { ["name"] = null, ["local"] = false });
        Assert.Equal("Profile1", first["profile"]!.GetValue<string>());
        Assert.Equal(["Profile1"], Names(first));

        await Call("profile.add", new JsonObject { ["name"] = "Profile2", ["local"] = true });
        JsonObject third = await Call("profile.add", new JsonObject { ["local"] = true, ["from"] = "Profile2" });
        Assert.Equal("Profile3", third["profile"]!.GetValue<string>());
        Assert.True(Item(third, "Profile3")["local"]!.GetValue<bool>());

        await Call("profile.remove", new JsonObject { ["name"] = "Profile1" });
        JsonObject again = await Call("profile.add", new JsonObject { ["local"] = false });
        Assert.Equal("Profile1", again["profile"]!.GetValue<string>());
    }

    [Fact]
    public async Task profile_add_rejects_a_bad_taken_or_reserved_name_with_the_engine_message_and_writes_nothing()
    {
        await InitSample();
        await Call("profile.add", new JsonObject { ["name"] = "Dev", ["local"] = false });
        string before = File.ReadAllText(ConfigPath);

        RpcException duplicate = await Assert.ThrowsAsync<RpcException>(() => Call("profile.add", new JsonObject { ["name"] = "Dev", ["local"] = true }));
        Assert.Contains("'Dev' already exists", duplicate.Message);
        Assert.Contains("Pick another name.", duplicate.Message);
        RpcException invalid = await Assert.ThrowsAsync<RpcException>(() => Call("profile.add", new JsonObject { ["name"] = "bad name", ["local"] = true }));
        Assert.Contains("not valid", invalid.Message);
        RpcException reserved = await Assert.ThrowsAsync<RpcException>(() => Call("profile.add", new JsonObject { ["name"] = "default", ["local"] = true }));
        Assert.Contains("reserved", reserved.Message);
        Assert.Contains("Pick another name.", reserved.Message);

        Assert.Equal(before, File.ReadAllText(ConfigPath));
        Assert.False(File.Exists(LocalProfilesPath));
    }

    [Fact]
    public async Task profile_use_saves_the_choice_to_the_local_file_only_and_null_means_the_top_level_settings()
    {
        await InitSample();
        await Call("profile.add", new JsonObject { ["name"] = "Dev", ["local"] = false });
        string configBefore = File.ReadAllText(ConfigPath);

        JsonObject state = await Call("profile.use", new JsonObject { ["name"] = "Dev" });
        Assert.Equal("Dev", Profiles(state)["active"]!.GetValue<string>());
        Assert.Equal("localFile", Profiles(state)["selectedBy"]!.GetValue<string>());
        Assert.Equal(configBefore, File.ReadAllText(ConfigPath));
        Assert.Contains("\"profile\": \"Dev\"", File.ReadAllText(LocalProfilesPath));

        state = await Call("profile.use", new JsonObject { ["name"] = null });
        Assert.Null(Profiles(state)["active"]);
        Assert.Equal("localFile", Profiles(state)["selectedBy"]!.GetValue<string>());
        Assert.Contains("\"profile\": \"\"", File.ReadAllText(LocalProfilesPath));
        Assert.Equal(configBefore, File.ReadAllText(ConfigPath));
    }

    [Fact]
    public async Task profile_use_of_an_unknown_name_is_an_error_and_writes_no_local_file()
    {
        await InitSample();

        RpcException error = await Assert.ThrowsAsync<RpcException>(() => Call("profile.use", new JsonObject { ["name"] = "Nope" }));

        Assert.Contains("'Nope' does not exist", error.Message);
        Assert.False(File.Exists(LocalProfilesPath));
    }

    [Fact]
    public async Task profile_rename_changes_only_the_file_that_holds_the_profile_and_moves_the_references_to_it()
    {
        await InitSample();
        await Call("profile.add", new JsonObject { ["name"] = "Shared", ["local"] = false });
        await Call("profile.add", new JsonObject { ["name"] = "Mine", ["local"] = true });
        EditConfigFile(root => root["profile"] = "Shared");
        await Call("profile.use", new JsonObject { ["name"] = "Mine" });
        string configBefore = File.ReadAllText(ConfigPath);

        JsonObject state = await Call("profile.rename", new JsonObject { ["name"] = "Mine", ["to"] = "Mine2" });
        Assert.Equal(configBefore, File.ReadAllText(ConfigPath));
        Assert.Equal(["Mine2", "Shared"], Names(state));
        Assert.Equal("Mine2", Profiles(state)["active"]!.GetValue<string>());
        Assert.Contains("\"profile\": \"Mine2\"", File.ReadAllText(LocalProfilesPath));
        Assert.Equal(SectionKeys, JsonNode.Parse(File.ReadAllText(LocalProfilesPath))!["profiles"]!["Mine2"]!.AsObject().Select(member => member.Key));

        string localBefore = File.ReadAllText(LocalProfilesPath);
        state = await Call("profile.rename", new JsonObject { ["name"] = "Shared", ["to"] = "Team" });
        Assert.Equal(localBefore, File.ReadAllText(LocalProfilesPath));
        Assert.Equal(["Mine2", "Team"], Names(state));
        JsonObject root = JsonNode.Parse(File.ReadAllText(ConfigPath))!.AsObject();
        Assert.Equal("Team", root["profile"]!.GetValue<string>());
        Assert.Equal(["Team"], root["profiles"]!.AsObject().Select(member => member.Key));
    }

    [Fact]
    public async Task profile_rename_rejects_a_missing_taken_reserved_or_bad_name_and_writes_nothing()
    {
        await InitSample();
        await Call("profile.add", new JsonObject { ["name"] = "Shared", ["local"] = false });
        await Call("profile.add", new JsonObject { ["name"] = "Mine", ["local"] = true });
        string configBefore = File.ReadAllText(ConfigPath);
        string localBefore = File.ReadAllText(LocalProfilesPath);

        RpcException missing = await Assert.ThrowsAsync<RpcException>(() => Call("profile.rename", new JsonObject { ["name"] = "Nope", ["to"] = "X" }));
        Assert.Contains("'Nope' does not exist", missing.Message);
        RpcException taken = await Assert.ThrowsAsync<RpcException>(() => Call("profile.rename", new JsonObject { ["name"] = "Mine", ["to"] = "Shared" }));
        Assert.Contains("'Shared' already exists", taken.Message);
        RpcException reserved = await Assert.ThrowsAsync<RpcException>(() => Call("profile.rename", new JsonObject { ["name"] = "Mine", ["to"] = "Default" }));
        Assert.Contains("reserved", reserved.Message);
        Assert.Contains("Pick another name.", reserved.Message);
        RpcException invalid = await Assert.ThrowsAsync<RpcException>(() => Call("profile.rename", new JsonObject { ["name"] = "Mine", ["to"] = "no good" }));
        Assert.Contains("not valid", invalid.Message);

        Assert.Equal(configBefore, File.ReadAllText(ConfigPath));
        Assert.Equal(localBefore, File.ReadAllText(LocalProfilesPath));
    }

    [Fact]
    public async Task profile_save_with_no_name_saves_the_top_level_settings_and_keeps_profile_and_profiles()
    {
        JsonObject state = await InitSample();
        await Call("profile.add", new JsonObject { ["name"] = "Dev", ["local"] = false });
        EditConfigFile(root =>
        {
            root["profile"] = "Dev";
            root["profiles"]!["Sparse"] = new JsonObject { ["codegen"] = new JsonObject { ["namespace"] = "Sparse.Ns" } };
        });
        JsonObject before = JsonNode.Parse(File.ReadAllText(ConfigPath))!.AsObject();
        JsonObject config = Item(await Call("project.state"), null)["config"]!.DeepClone().AsObject();
        config["codegen"]!["namespace"] = "My.Game";
        config["build"] = new JsonObject { ["label"] = null, ["parallel"] = false };
        config["profile"] = "Other";
        config["profiles"] = new JsonObject();

        JsonObject saved = await SaveProfile(null, config);

        Assert.Equal("My.Game", saved["config"]!["codegen"]!["namespace"]!.GetValue<string>());
        Assert.Equal("My.Game", Item(saved, null)["config"]!["codegen"]!["namespace"]!.GetValue<string>());
        JsonObject after = JsonNode.Parse(File.ReadAllText(ConfigPath))!.AsObject();
        Assert.Equal("My.Game", after["codegen"]!["namespace"]!.GetValue<string>());
        Assert.Equal(before["profile"]!.ToJsonString(), after["profile"]!.ToJsonString());
        Assert.Equal(before["profiles"]!.ToJsonString(), after["profiles"]!.ToJsonString());
        Assert.True(saved["sources"]![0]!["exists"]!.GetValue<bool>());
        Assert.False(File.Exists(LocalProfilesPath));

        config["sources"]![0]!["type"] = "nonsense";
        string text = File.ReadAllText(ConfigPath);
        await Assert.ThrowsAnyAsync<Exception>(() => SaveProfile(null, config));
        Assert.Equal(text, File.ReadAllText(ConfigPath));
    }

    [Fact]
    public async Task profile_save_with_a_name_replaces_every_section_in_the_store_that_holds_the_profile()
    {
        await InitSample();
        await Call("profile.add", new JsonObject { ["name"] = "Shared", ["local"] = false });
        await Call("profile.add", new JsonObject { ["name"] = "Mine", ["local"] = true });
        EditConfigFile(root => root["profiles"]!["Shared"] = new JsonObject { ["sources"] = root["profiles"]!["Shared"]!["sources"]!.DeepClone() });
        JsonObject edit = Item(await Call("project.state"), "Mine")["config"]!.DeepClone().AsObject();
        edit["sources"] = new JsonArray(new JsonObject { ["type"] = "csv", ["path"] = "Other", ["name"] = null });
        edit["output"]!["data"] = "MineData";

        string configBefore = File.ReadAllText(ConfigPath);
        JsonObject state = await SaveProfile("Mine", edit);
        Assert.Equal(configBefore, File.ReadAllText(ConfigPath));
        JsonObject mine = Item(state, "Mine");
        Assert.Equal("Other", mine["config"]!["sources"]![0]!["path"]!.GetValue<string>());
        Assert.Equal("MineData", mine["config"]!["output"]!["data"]!.GetValue<string>());
        Assert.Equal("Other", mine["sources"]![0]!["resolved"]!.GetValue<string>().Split('/').Last());
        Assert.Contains("MineData", File.ReadAllText(LocalProfilesPath));
        Assert.Equal("Generated/Data", Item(state, null)["config"]!["output"]!["data"]!.GetValue<string>());

        string localBefore = File.ReadAllText(LocalProfilesPath);
        edit["output"]!["data"] = "SharedData";
        state = await SaveProfile("Shared", edit);
        Assert.Equal(localBefore, File.ReadAllText(LocalProfilesPath));
        Assert.Equal(SectionKeys, KeysOf(File.ReadAllText(ConfigPath), "Shared"));
        Assert.Contains("SharedData", File.ReadAllText(ConfigPath));
        Assert.False(Item(state, "Shared")["sources"]![0]!["exists"]!.GetValue<bool>());

        RpcException error = await Assert.ThrowsAsync<RpcException>(() => SaveProfile("Nope", edit));
        Assert.Contains("'Nope' does not exist", error.Message);
    }

    [Fact]
    public async Task profile_remove_deletes_from_the_right_file_and_clears_a_selection_that_named_it()
    {
        await InitSample();
        await Call("profile.add", new JsonObject { ["name"] = "Shared", ["local"] = false });
        await Call("profile.add", new JsonObject { ["name"] = "Mine", ["local"] = true });
        await Call("profile.use", new JsonObject { ["name"] = "Mine" });

        JsonObject state = await Call("profile.remove", new JsonObject { ["name"] = "Mine" });
        Assert.Equal(["Shared"], Names(state));
        Assert.Null(Profiles(state)["active"]);
        Assert.Equal("none", Profiles(state)["selectedBy"]!.GetValue<string>());
        Assert.DoesNotContain("Mine", File.ReadAllText(LocalProfilesPath));
        Assert.Contains("\"Shared\"", File.ReadAllText(ConfigPath));

        state = await Call("profile.remove", new JsonObject { ["name"] = "Shared" });
        Assert.Empty(Names(state));
        Assert.DoesNotContain("Shared", File.ReadAllText(ConfigPath));

        RpcException error = await Assert.ThrowsAsync<RpcException>(() => Call("profile.remove", new JsonObject { ["name"] = "Shared" }));
        Assert.Contains("'Shared' does not exist", error.Message);
    }

    [Fact]
    public async Task A_selection_that_names_a_missing_profile_is_reported_in_the_state()
    {
        await InitSample();
        Directory.CreateDirectory(_temp.Combine(".holysheet", "local"));
        File.WriteAllText(LocalProfilesPath, "{ \"profile\": \"Gone\" }");

        JsonObject profiles = Profiles(await Call("project.state"));

        Assert.Null(profiles["active"]);
        Assert.Contains("'Gone' does not exist", profiles["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_profile_whose_sections_cannot_be_read_is_listed_with_its_error_and_can_be_removed()
    {
        await InitSample();
        EditConfigFile(root => root["profiles"] = new JsonObject
        {
            ["Broken"] = new JsonObject { ["sources"] = new JsonArray(new JsonObject { ["type"] = "nonsense" }) }
        });

        JsonObject state = await Call("project.state");
        JsonObject broken = Item(state, "Broken");
        Assert.Contains("The profile 'Broken' cannot be read", broken["error"]!.GetValue<string>());
        Assert.Null(broken["config"]);
        Assert.Empty(broken["sources"]!.AsArray());
        Assert.Null(Item(state, null)["error"]);

        await Call("profile.use", new JsonObject { ["name"] = "Broken" });
        JsonObject selected = Profiles(await Call("project.state"));
        Assert.Null(selected["active"]);
        Assert.Contains("'Broken' cannot be read", selected["error"]!.GetValue<string>());

        state = await Call("profile.remove", new JsonObject { ["name"] = "Broken" });
        Assert.Empty(Names(state));
    }

    [Fact]
    public async Task A_new_project_checks_builds_and_is_then_up_to_date()
    {
        await InitSample();

        JsonObject check = await Run(commit: false);
        Assert.Equal("checked", check["status"]!.GetValue<string>());
        Assert.Equal(3, check["tables"]!.GetValue<int>());
        Assert.False(Directory.Exists(_temp.Combine("Generated")));

        JsonObject build = await Run(commit: true);
        Assert.Equal("built", build["status"]!.GetValue<string>());
        Assert.NotEmpty(build["written"]!.AsArray());
        Assert.StartsWith("Built 3 tables", build["summary"]!.GetValue<string>());

        JsonObject again = await Run(commit: true);
        Assert.Equal("upToDate", again["status"]!.GetValue<string>());

        string[] methods = _notifications.Select(message => message["method"]!.GetValue<string>()).ToArray();
        Assert.Equal(["run.started", "run.finished", "run.started", "run.finished", "run.started", "run.finished"], methods);
    }

    [Fact]
    public async Task Opening_a_project_can_preview_offline_only_when_every_google_source_has_a_local_snapshot()
    {
        JsonObject state = await InitSample();
        Assert.True(state["canPreviewOffline"]!.GetValue<bool>());
        var config = state["config"]!.AsObject();
        config["sources"]!.AsArray().Add(new JsonObject { ["type"] = "google", ["spreadsheetId"] = "example", ["snapshot"] = "local-copy" });
        await SaveProfile(null, config.DeepClone().AsObject());
        Assert.False((await Call("project.state"))["canPreviewOffline"]!.GetValue<bool>());
        Directory.CreateDirectory(_temp.Combine("local-copy"));
        Assert.True((await Call("project.state"))["canPreviewOffline"]!.GetValue<bool>());
        config["sources"]!.AsArray().Add(new JsonObject { ["type"] = "googleFolder", ["folderId"] = "example" });
        await SaveProfile(null, config.DeepClone().AsObject());
        Assert.False((await Call("project.state"))["canPreviewOffline"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Sheet_errors_are_reported_with_their_cell_and_nothing_is_written()
    {
        await InitSample();
        File.AppendAllText(_temp.Combine("Sheets", "Item.csv"), "3001,Broken,Weapon,,not a number,,\n");

        JsonObject result = await Run(commit: true);

        Assert.Equal("errors", result["status"]!.GetValue<string>());
        JsonObject problem = result["diagnostics"]!.AsArray().Select(item => item!.AsObject()).First(item => item["severity"]!.GetValue<string>() == "error");
        Assert.Equal("Item", problem["sheet"]!.GetValue<string>());
        Assert.Equal("E8", problem["cell"]!.GetValue<string>());
        Assert.Empty(result["written"]!.AsArray());
        Assert.False(Directory.Exists(_temp.Combine("Generated")));
    }

    [Fact]
    public async Task A_second_run_is_refused_while_one_is_going()
    {
        await InitSample();
        Task<JsonObject> first = Run(commit: false);

        var refused = await Assert.ThrowsAsync<RpcException>(() => Run(commit: false));

        Assert.Equal(RpcException.Busy, refused.Code);
        Assert.Equal("checked", (await first)["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_model_lists_tables_with_their_sheets_and_enums_by_where_they_are_defined()
    {
        await OpenGameData();

        JsonObject model = await Call("tables.model");

        JsonObject item = model["tables"]!.AsArray().Select(node => node!.AsObject()).Single(table => table["name"]!.GetValue<string>() == "Item");
        var roles = item["sheets"]!.AsArray().Select(node => node!["sheet"]!.GetValue<string>() + ":" + node["role"]!.GetValue<string>()).ToArray();
        Assert.Equal(["Item:defines", "Item.Col.Balance:columns", "Item.Rare:rows"], roles);
        Assert.Contains(model["workbooks"]!.AsArray(), node => node!["name"]!.GetValue<string>() == "Game.xlsx" && node["type"]!.GetValue<string>() == "xlsx");
        JsonObject monsterIds = model["enums"]!.AsArray().Select(node => node!.AsObject()).Single(definition => definition["name"]!.GetValue<string>() == "EMonsterId");
        Assert.True(monsterIds["mapping"]!.GetValue<bool>());
        JsonObject tags = model["enums"]!.AsArray().Select(node => node!.AsObject()).Single(definition => definition["name"]!.GetValue<string>() == "EItemTag");
        Assert.False(tags["mapping"]!.GetValue<bool>());
        Assert.Contains(tags["members"]!.AsArray(), member => member!["display"]!.GetValue<string>().EndsWith("(1 << 1)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_preview_shows_a_table_or_the_part_one_sheet_added()
    {
        await OpenGameData();

        JsonObject whole = await Call("tables.preview", new JsonObject { ["table"] = "Item" });
        JsonArray rows = whole["rows"]!.AsArray();
        Assert.Contains(rows, row => row!["label"]!.GetValue<string>().StartsWith("Rare ", StringComparison.Ordinal));
        Assert.Equal(0, whole["keyColumn"]!.GetValue<int>());
        JsonObject id = whole["columns"]![0]!.AsObject();
        Assert.Equal(("Id", "int", "number", "A"), (id["name"]!.GetValue<string>(), id["typeClass"]!.GetValue<string>(), id["sortKind"]!.GetValue<string>(), id["letter"]!.GetValue<string>()));

        JsonObject rare = await Call("tables.preview", new JsonObject { ["table"] = "Item", ["sheet"] = "Item.Rare" });
        Assert.All(rare["rows"]!.AsArray(), row => Assert.Equal("Item.Rare", row!["sheet"]!.GetValue<string>()));
        Assert.All(rare["rows"]!.AsArray(), row => Assert.True(int.TryParse(row!["label"]!.GetValue<string>(), out _)));

        JsonObject balance = await Call("tables.preview", new JsonObject { ["table"] = "Item", ["sheet"] = "Item.Col.Balance" });
        JsonArray columns = balance["columns"]!.AsArray();
        Assert.Equal("Id", columns[0]!["name"]!.GetValue<string>());
        Assert.True(columns.Count < whole["columns"]!.AsArray().Count);
        Assert.All(columns.Skip(1), column => Assert.Equal("Item.Col.Balance", column!["sheet"]!.GetValue<string>()));
    }

    [Fact]
    public async Task A_partial_run_reads_only_the_selected_sheet_again()
    {
        await InitSample();
        await Run(commit: true);

        JsonObject partial = await Run(commit: true, "Sheets/Item");

        Assert.True(partial["partial"]!.GetValue<bool>());
        Assert.Equal(["Sheets / Item"], partial["refreshed"]!.AsArray().Select(node => node!.GetValue<string>()));
    }

    [Fact]
    public async Task Saving_the_config_goes_through_the_engine_parser()
    {
        JsonObject state = await InitSample();
        JsonObject config = state["config"]!.DeepClone().AsObject();
        config["codegen"]!["namespace"] = "My.Game";
        config["build"] = new JsonObject { ["label"] = null, ["parallel"] = false };

        JsonObject saved = await SaveProfile(null, config);

        Assert.Equal("My.Game", saved["config"]!["codegen"]!["namespace"]!.GetValue<string>());
        Assert.Contains("\"My.Game\"", File.ReadAllText(_temp.Combine("holysheet.json")));
        Assert.True(saved["sources"]![0]!["exists"]!.GetValue<bool>());

        config["sources"]![0]!["type"] = "nonsense";
        string before = File.ReadAllText(_temp.Combine("holysheet.json"));
        await Assert.ThrowsAnyAsync<Exception>(() => SaveProfile(null, config));
        Assert.Equal(before, File.ReadAllText(_temp.Combine("holysheet.json")));
    }

    [Fact]
    public async Task A_config_that_does_not_parse_is_reported_instead_of_opened()
    {
        File.WriteAllText(_temp.Combine("holysheet.json"), "{ \"sources\": [ }");

        JsonObject state = await Call("project.open", new JsonObject { ["path"] = _temp.Path });

        Assert.True(state["hasConfig"]!.GetValue<bool>());
        Assert.Null(state["config"]);
        Assert.Contains("holysheet.json", state["configError"]!.GetValue<string>());
    }

    [Fact]
    public async Task Signing_creates_a_key_once_and_the_built_data_verifies()
    {
        await InitSample();

        JsonObject signed = await Call("signing.createKeyPair");
        Assert.True(signed["keyFileExists"]!.GetValue<bool>());
        Assert.False(signed["keyIgnored"]!.GetValue<bool>());
        Assert.False(string.IsNullOrEmpty(signed["config"]!["signing"]!["publicKey"]!.GetValue<string>()));
        await Assert.ThrowsAsync<IOException>(() => Call("signing.createKeyPair"));

        Assert.True((await Call("signing.ignoreKey"))["keyIgnored"]!.GetValue<bool>());

        Assert.Equal("built", (await Run(commit: true))["status"]!.GetValue<string>());
        JsonObject report = await Call("signing.verify");
        Assert.True(report["success"]!.GetValue<bool>(), report.ToJsonString());
        Assert.Equal("valid", report["signature"]!.GetValue<string>());

        string data = report["directory"]!.GetValue<string>();
        File.WriteAllBytes(Path.Combine(data, "Item.bytes"), [1, 2, 3]);
        JsonObject tampered = await Call("signing.verify");
        Assert.False(tampered["success"]!.GetValue<bool>());
        Assert.Contains(tampered["problems"]!.AsArray(), problem => problem!.GetValue<string>().StartsWith("Item.bytes", StringComparison.Ordinal));

        JsonObject stopped = await Call("signing.stop");
        Assert.Null(stopped["config"]!["signing"]);
    }

    [Fact]
    public async Task Signing_acts_on_the_asked_profile_and_leaves_Default_alone()
    {
        await InitSample();
        await Call("profile.add", new JsonObject { ["name"] = "Dev", ["local"] = false });
        string defaultKey = _temp.Combine("holysheet.private.key");
        string devKey = _temp.Combine("holysheet.Dev.private.key");

        JsonObject signed = await Call("signing.createKeyPair", new JsonObject { ["profile"] = "Dev" });
        Assert.Equal(devKey, signed["privateKeyFile"]!.GetValue<string>());
        Assert.True(File.Exists(devKey));
        Assert.False(File.Exists(defaultKey));
        Assert.False(string.IsNullOrEmpty(Item(signed, "Dev")["config"]!["signing"]!["publicKey"]!.GetValue<string>()));
        Assert.Equal("holysheet.Dev.private.key", Item(signed, "Dev")["config"]!["signing"]!["privateKeyFile"]!.GetValue<string>());
        Assert.True(Item(signed, "Dev")["keyFileExists"]!.GetValue<bool>());
        Assert.Null(Item(signed, null)["config"]!["signing"]);
        Assert.Null(signed["config"]!["signing"]);
        Assert.False(File.Exists(LocalProfilesPath));
        await Assert.ThrowsAsync<IOException>(() => Call("signing.createKeyPair", new JsonObject { ["profile"] = "Dev" }));

        JsonObject ignored = await Call("signing.ignoreKey", new JsonObject { ["profile"] = "Dev" });
        Assert.True(Item(ignored, "Dev")["keyIgnored"]!.GetValue<bool>());
        Assert.False(Item(ignored, null)["keyIgnored"]!.GetValue<bool>());

        await Call("profile.use", new JsonObject { ["name"] = "Dev" });
        Assert.Equal("built", (await Run(commit: true))["status"]!.GetValue<string>());
        JsonObject report = await Call("signing.verify", new JsonObject { ["profile"] = "Dev" });
        Assert.True(report["success"]!.GetValue<bool>(), report.ToJsonString());
        Assert.Equal("valid", report["signature"]!.GetValue<string>());
        Assert.StartsWith("present, not checked", (await Call("signing.verify"))["signature"]!.GetValue<string>());

        JsonObject stopped = await Call("signing.stop", new JsonObject { ["profile"] = "Dev" });
        Assert.Null(Item(stopped, "Dev")["config"]!["signing"]);
        Assert.Null(JsonNode.Parse(File.ReadAllText(ConfigPath))!["signing"]);
        Assert.Equal(JsonValueKind.Object, JsonNode.Parse(File.ReadAllText(ConfigPath))!["profiles"]!["Dev"]!["signing"]!.GetValueKind());
        Assert.Empty(JsonNode.Parse(File.ReadAllText(ConfigPath))!["profiles"]!["Dev"]!["signing"]!.AsObject());

        RpcException unknown = await Assert.ThrowsAsync<RpcException>(() => Call("signing.stop", new JsonObject { ["profile"] = "Nope" }));
        Assert.Contains("'Nope' does not exist", unknown.Message);
    }

    [Fact]
    public async Task Signing_a_local_profile_changes_the_local_file_and_not_holysheet_json()
    {
        await InitSample();
        await Call("profile.add", new JsonObject { ["name"] = "Mine", ["local"] = true });
        string configBefore = File.ReadAllText(ConfigPath);

        JsonObject signed = await Call("signing.createKeyPair", new JsonObject { ["profile"] = "Mine" });

        Assert.Equal(configBefore, File.ReadAllText(ConfigPath));
        Assert.Contains("publicKey", File.ReadAllText(LocalProfilesPath));
        Assert.True(Item(signed, "Mine")["local"]!.GetValue<bool>());
        Assert.False(string.IsNullOrEmpty(Item(signed, "Mine")["config"]!["signing"]!["publicKey"]!.GetValue<string>()));

        string localBefore = File.ReadAllText(LocalProfilesPath);
        await Call("signing.stop", new JsonObject { ["profile"] = "Mine" });
        Assert.Equal(configBefore, File.ReadAllText(ConfigPath));
        Assert.NotEqual(localBefore, File.ReadAllText(LocalProfilesPath));
    }

    [Fact]
    public async Task A_never_built_CSV_project_opens_and_checks_offline_without_a_selection()
    {
        Directory.CreateDirectory(_temp.Combine("Csv"));
        File.WriteAllText(_temp.Combine("Csv", "Item.csv"), "Key<int>\nId\n\n1\n");
        File.WriteAllText(ConfigPath, "{ \"sources\": [ { \"type\": \"csv\", \"path\": \"Csv\" } ] }");

        JsonObject state = await Call("project.open", new JsonObject { ["path"] = _temp.Path });
        Assert.True(state["canPreviewOffline"]!.GetValue<bool>());
        JsonObject result = await Call("run", new JsonObject { ["commit"] = false, ["offline"] = true, ["only"] = new JsonArray() });

        Assert.Equal("checked", result["status"]!.GetValue<string>());
        Assert.False(result["partial"]!.GetValue<bool>());
        Assert.Empty(result["diagnostics"]!.AsArray());
    }

    [Fact]
    public async Task Sources_and_problems_open_at_their_file()
    {
        await InitSample();
        await Run(commit: false);

        JsonObject sheet = await Call("source.locate", new JsonObject { ["workbook"] = "Sheets", ["sheet"] = "Item" });
        Assert.Equal(_temp.Combine("Sheets", "Item.csv"), sheet["target"]!.GetValue<string>());

        JsonObject cell = await Call("problem.locate", new JsonObject { ["location"] = "Sheets / Monster!C4" });
        Assert.Equal(_temp.Combine("Sheets", "Monster.csv"), cell["target"]!.GetValue<string>());

        JsonObject config = await Call("problem.locate", new JsonObject { ["location"] = "config" });
        Assert.Equal(_temp.Combine("holysheet.json"), config["target"]!.GetValue<string>());

        Assert.Equal("Sheets/Item.csv", (await Call("path.toProject", new JsonObject { ["path"] = _temp.Combine("Sheets", "Item.csv") }))["path"]!.GetValue<string>());
    }

    [Fact]
    public async Task Refresh_reads_a_saved_sheet_without_writing_build_output()
    {
        await InitSample();
        JsonObject previous = await Run(commit: false);

        File.AppendAllText(_temp.Combine("Sheets", "Item.csv"), "3001,Shield,Armor,,70,,\n");

        JsonObject refreshed = await Run(commit: false);
        Assert.Equal("checked", refreshed["status"]!.GetValue<string>());
        Assert.Equal(previous["rows"]!.GetValue<int>() + 1, refreshed["rows"]!.GetValue<int>());
        Assert.False(Directory.Exists(_temp.Combine("Generated")));
    }

    [Fact]
    public async Task The_wire_carries_one_message_per_line_with_the_request_id()
    {
        var output = new StringWriter();
        string requests = "{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"app.info\"}\n"
            + "{\"jsonrpc\":\"2.0\",\"id\":\"x\",\"method\":\"no.such\"}\n"
            + "not json\n";
        var server = new RpcServer(new StringReader(requests), output);

        await server.RunAsync();

        JsonObject[] messages = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!.AsObject()).ToArray();
        Assert.Equal(3, messages.Length);
        JsonObject info = messages.Single(message => message["id"]?.ToJsonString() == "7");
        Assert.Equal("holysheet/2.0.0", info["result"]!["tool"]!.GetValue<string>());
        JsonObject unknown = messages.Single(message => message["id"]?.ToJsonString() == "\"x\"");
        Assert.Equal(RpcException.MethodNotFound, unknown["error"]!["code"]!.GetValue<int>());
        JsonObject garbage = messages.Single(message => message["id"] == null);
        Assert.Equal(RpcException.ParseError, garbage["error"]!["code"]!.GetValue<int>());
    }

    private static void CopyDirectory(string from, string to)
    {
        foreach (string directory in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, directory)));
        }

        foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
        }
    }

    private sealed class NotificationWriter(TextWriter inner, ConcurrentQueue<JsonObject> notifications) : TextWriter
    {
        public override System.Text.Encoding Encoding => inner.Encoding;

        public override void Write(char value) => inner.Write(value);

        public override void WriteLine(string? value)
        {
            inner.WriteLine(value);
            if (value != null && JsonNode.Parse(value) is JsonObject message && message["method"] != null)
            {
                notifications.Enqueue(message);
            }
        }
    }
}
