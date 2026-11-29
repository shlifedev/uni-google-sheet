using HolySheet.Core;
using HolySheet.Core.Config;
using HolySheet.Core.Output;

namespace HolySheet.Tests;

public partial class ProfileTests
{
    private static ProfileConfig Sections(string json) => new(JsonValue.Parse(json).AsObject!);

    private static string Text(ProfileConfig profile) => profile.Sections.ToValue().ToJson(false);

    private static string[] KeysOf(ProfileConfig profile) => profile.Sections.Members.Select(member => member.Key).ToArray();

    private static string ProfileInFile(string path, string name) =>
        JsonValue.Parse(File.ReadAllText(path)).AsObject!.GetObject("profiles")!.GetObject(name)!.ToValue().ToJson(false);

    private static HolySheetConfig TopLevel()
    {
        var config = new HolySheetConfig { Sources = { Csv("Top") } };
        config.Output.Code = "TopCode";
        config.Output.Data = "TopData";
        config.Output.Csv = "TopCsv";
        config.Output.Schema = false;
        config.Codegen.Namespace = "Top.Ns";
        config.Codegen.TablesClass = "TopTables";
        config.BuildLabel = "top";
        config.Signing.PublicKey = "top-key";
        return config;
    }

    private const string EverySection = """
        {
          "sources": [ { "type": "csv", "path": "MineSheets" } ],
          "output": { "code": "MineCode", "data": "MineData", "csv": "MineCsv", "schema": true, "manifestFile": "mine.manifest.json" },
          "codegen": { "namespace": "Mine.Ns", "tablesClass": "MineTables", "serializer": "messagepack" },
          "sheet": { "header": ["name", "type"], "arraySeparator": ";" },
          "csv": { "backend": "builtin" },
          "signing": { "publicKey": "mine-key", "privateKeyEnv": "MINE_KEY" },
          "build": { "label": "mine", "parallel": false, "cache": "mine-cache" }
        }
        """;

    [Fact]
    public void A_profile_reads_the_sections_it_has_and_the_top_level_for_the_rest()
    {
        HolySheetConfig config = TopLevel();
        config.Profiles["Dev"] = Sections("""{ "sources": [ { "type": "csv", "path": "DevSheets" } ], "codegen": { "namespace": "Dev.Ns" } }""");

        HolySheetConfig settings = config.ForProfile(config.Profiles["Dev"]);

        Assert.Equal(["DevSheets"], settings.Sources.Select(source => source.Path));
        Assert.Equal("Dev.Ns", settings.Codegen.Namespace);
        Assert.Equal("TopCode", settings.Output.Code);
        Assert.Equal("TopCsv", settings.Output.Csv);
        Assert.Equal("top", settings.BuildLabel);
        Assert.Equal("top-key", settings.Signing.PublicKey);
        Assert.Equal(config.BaseDirectory, settings.BaseDirectory);
        Assert.Null(settings.ActiveProfile);
        Assert.Null(settings.DefaultProfile);
        Assert.Empty(settings.Profiles);
        Assert.Equal(["Top"], config.Sources.Select(source => source.Path));
        Assert.Equal("Top.Ns", config.Codegen.Namespace);
    }

    [Fact]
    public void A_section_a_profile_has_replaces_the_whole_section_and_never_merges_field_by_field()
    {
        HolySheetConfig config = TopLevel();
        config.Profiles["Dev"] = Sections("""
            {
              "output": { "code": "DevCode" },
              "codegen": { "namespace": "Dev.Ns" },
              "sheet": { "arraySeparator": ";" },
              "build": { "parallel": false },
              "signing": {}
            }
            """);

        HolySheetConfig settings = config.ForProfile(config.Profiles["Dev"]);

        Assert.Equal("DevCode", settings.Output.Code);
        Assert.Equal("Generated/Data", settings.Output.Data);
        Assert.Null(settings.Output.Csv);
        Assert.True(settings.Output.Schema);
        Assert.Equal("Dev.Ns", settings.Codegen.Namespace);
        Assert.Equal("GameTables", settings.Codegen.TablesClass);
        Assert.Equal(';', settings.Sheet.ArraySeparator);
        Assert.Equal(["type", "name", "comment"], settings.Sheet.Header);
        Assert.False(settings.Parallel);
        Assert.Null(settings.BuildLabel);
        Assert.Null(settings.Signing.PublicKey);
        Assert.Equal(["Top"], settings.Sources.Select(source => source.Path));
    }

    [Fact]
    public void ForRun_gives_a_copy_whose_every_section_comes_from_the_chosen_profile()
    {
        using var temp = new TempDir();
        string path = Path.Combine(temp.Path, "holysheet.json");
        HolySheetConfig document = TopLevel();
        document.BaseDirectory = temp.Path;
        document.Save(path);
        var local = new LocalProfiles { Selected = "Mine" };
        local.Profiles["Mine"] = Sections(EverySection);
        local.Save(temp.Path);

        HolySheetConfig run = HolySheetConfig.LoadForRun(path);

        Assert.Equal(("Mine", true), (run.ActiveProfile, run.ActiveProfileIsLocal));
        Assert.Equal(["MineSheets"], run.Sources.Select(source => source.Path));
        Assert.Equal(("MineCode", "MineData", "MineCsv", true, "mine.manifest.json"), (run.Output.Code, run.Output.Data, run.Output.Csv, run.Output.Schema, run.Output.ManifestFile));
        Assert.Equal(("Mine.Ns", "MineTables", "messagepack"), (run.Codegen.Namespace, run.Codegen.TablesClass, run.Codegen.Serializer));
        Assert.Equal(["name", "type"], run.Sheet.Header);
        Assert.Equal(';', run.Sheet.ArraySeparator);
        Assert.Equal("builtin", run.CsvBackend);
        Assert.Equal(("mine-key", "MINE_KEY"), (run.Signing.PublicKey, run.Signing.PrivateKeyEnv));
        Assert.Equal(("mine", false, "mine-cache"), (run.BuildLabel, run.Parallel, run.CacheDirectory));
        Assert.Throws<InvalidOperationException>(() => run.Save(path));

        HolySheetConfig loaded = HolySheetConfig.Load(path);
        Assert.Equal(("TopCode", "Top.Ns", "top"), (loaded.Output.Code, loaded.Codegen.Namespace, loaded.BuildLabel));

        local.Selected = "";
        local.Save(temp.Path);
        HolySheetConfig plain = HolySheetConfig.LoadForRun(path);
        Assert.Null(plain.ActiveProfile);
        Assert.Equal(loaded.ToJson(), plain.ToJson());
    }

    [Fact]
    public void Sparse_profiles_stay_sparse_through_a_save_of_both_files()
    {
        using var temp = new TempDir();
        string path = Path.Combine(temp.Path, "holysheet.json");
        HolySheetConfig document = TopLevel();
        document.BaseDirectory = temp.Path;
        document.Profiles["Dev"] = Sections("""{ "sources": [ { "type": "csv", "path": "DevSheets" } ] }""");
        document.Profiles["Docs"] = Sections("""{ "codegen": { "namespace": "Docs.Ns" }, "extra": { "kept": true } }""");
        document.Save(path);
        var written = new LocalProfiles();
        written.Profiles["Mine"] = Sections("""{ "output": { "data": "MineData" } }""");
        written.Save(temp.Path);
        string dev = ProfileInFile(path, "Dev");
        string docs = ProfileInFile(path, "Docs");
        string mine = ProfileInFile(Path.Combine(temp.Path, LocalProfiles.RelativePath), "Mine");

        HolySheetConfig edited = HolySheetConfig.Load(path);
        LocalProfiles editedLocal = LocalProfiles.Load(temp.Path);
        edited.BuildLabel = "changed";
        edited.Output.Code = "Elsewhere";
        edited.Signing.PublicKey = null;
        editedLocal.Selected = "Mine";
        edited.Save(path);
        editedLocal.Save(temp.Path);

        Assert.Equal(dev, ProfileInFile(path, "Dev"));
        Assert.Equal(docs, ProfileInFile(path, "Docs"));
        Assert.Equal(mine, ProfileInFile(Path.Combine(temp.Path, LocalProfiles.RelativePath), "Mine"));
        Assert.Equal(["sources"], JsonValue.Parse(dev).AsObject!.Members.Select(member => member.Key));
        HolySheetConfig reloaded = HolySheetConfig.Load(path);
        Assert.Equal(("changed", "Elsewhere"), (reloaded.BuildLabel, reloaded.Output.Code));
        Assert.Equal("Elsewhere", reloaded.ForProfile(reloaded.Profiles["Dev"]).Output.Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Add_with_only_sources_holds_only_sources_and_the_other_sections_follow_the_top_level(bool isLocal)
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        var diagnostics = new DiagnosticBag();

        Assert.True(ProfileEdits.Add(config, local, "New", isLocal, ProfileConfig.FromSources([Csv("A")]), diagnostics));

        ProfileConfig added = isLocal ? local.Profiles["New"] : config.Profiles["New"];
        Assert.Equal(["sources"], KeysOf(added));
        Assert.Null(added.Sections["output"]);
        config.Output.Code = "ChangedLater";
        Assert.Equal("ChangedLater", config.ForProfile(added).Output.Code);
    }

    [Fact]
    public void Add_with_every_section_holds_all_seven_and_keeps_its_own_copy()
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        ProfileConfig sections = ProfileConfig.FromSettings(config);
        var diagnostics = new DiagnosticBag();

        Assert.True(ProfileEdits.Add(config, local, "Full", false, sections, diagnostics));

        ProfileConfig added = config.Profiles["Full"];
        Assert.Equal(ProfileConfig.SectionNames, KeysOf(added));
        Assert.Empty(added.Sections.GetObject("signing")!.Members);
        string before = Text(added);
        sections.Sections.Set("output", JsonValue.Object().Set("code", "Other"));
        Assert.Equal(before, Text(added));
        config.Output.Code = "ChangedLater";
        Assert.Equal("Generated/Code", config.ForProfile(added).Output.Code);
        Assert.Equal(config.ToSettingsJson().Replace("ChangedLater", "Generated/Code"), config.ForProfile(added).ToSettingsJson());
    }

    [Fact]
    public void Replace_gives_the_profile_every_section_of_the_settings_in_the_store_Choose_reads_first()
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        HolySheetConfig settings = TopLevel();
        settings.Codegen.Namespace = "New.Ns";
        settings.Sources.Clear();
        settings.Sources.Add(Csv("Replaced"));
        string tracked = Text(config.Profiles["Dev"]);
        var diagnostics = new DiagnosticBag();

        Assert.True(ProfileEdits.Replace(config, local, "Dev", settings, diagnostics));

        Assert.Equal(tracked, Text(config.Profiles["Dev"]));
        Assert.Equal(ProfileConfig.SectionNames, KeysOf(local.Profiles["Dev"]));
        HolySheetConfig read = config.ForProfile(local.Profiles["Dev"]);
        Assert.Equal(("New.Ns", "TopCode", "top-key"), (read.Codegen.Namespace, read.Output.Code, read.Signing.PublicKey));
        Assert.Equal(["Replaced"], read.Sources.Select(source => source.Path));

        Assert.True(ProfileEdits.Replace(config, local, "Prod", settings, diagnostics));
        Assert.Equal(ProfileConfig.SectionNames, KeysOf(config.Profiles["Prod"]));
        Assert.False(local.Profiles.ContainsKey("Prod"));
        Assert.False(diagnostics.HasErrors);
    }

    [Fact]
    public void A_failed_replace_reports_one_error_with_a_hint_and_changes_nothing()
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        string before = Snapshot(config, local);
        var diagnostics = new DiagnosticBag();

        Assert.False(ProfileEdits.Replace(config, local, "Nope", TopLevel(), diagnostics));

        Diagnostic error = Assert.Single(diagnostics.Items);
        Assert.Contains("'Nope' does not exist", error.Message);
        Assert.NotEmpty(error.Hint);
        Assert.Equal(before, Snapshot(config, local));
    }

    [Fact]
    public void Rename_keeps_the_store_and_the_sections_and_moves_the_references_that_name_the_old_name()
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        config.DefaultProfile = "Prod";
        local.Selected = "Mine";
        string mine = Text(local.Profiles["Mine"]);
        string tracked = Text(config.Profiles["Dev"]);
        var diagnostics = new DiagnosticBag();

        Assert.True(ProfileEdits.Rename(config, local, "Mine", "Mine2", diagnostics));

        Assert.False(local.Profiles.ContainsKey("Mine"));
        Assert.Equal(mine, Text(local.Profiles["Mine2"]));
        Assert.False(config.Profiles.ContainsKey("Mine2"));
        Assert.Equal("Mine2", local.Selected);
        Assert.Equal("Prod", config.DefaultProfile);

        local.Selected = "Prod";
        Assert.True(ProfileEdits.Rename(config, local, "Prod", "Live", diagnostics));
        Assert.False(config.Profiles.ContainsKey("Prod"));
        Assert.True(config.Profiles.ContainsKey("Live"));
        Assert.False(local.Profiles.ContainsKey("Live"));
        Assert.Equal("Live", local.Selected);
        Assert.Equal("Live", config.DefaultProfile);
        Assert.Equal(tracked, Text(config.Profiles["Dev"]));
        Assert.False(diagnostics.HasErrors);
    }

    [Fact]
    public void Renaming_a_local_profile_leaves_holysheet_json_as_it_was()
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        config.DefaultProfile = "Dev";
        local.Selected = "Dev";
        string before = config.ToJson();
        string mine = Text(local.Profiles["Dev"]);
        var diagnostics = new DiagnosticBag();

        Assert.True(ProfileEdits.Rename(config, local, "Dev", "Dev2", diagnostics));

        Assert.Equal(mine, Text(local.Profiles["Dev2"]));
        Assert.False(local.Profiles.ContainsKey("Dev"));
        Assert.Equal("Dev2", local.Selected);
        Assert.Equal(before, config.ToJson());
    }

    [Theory]
    [InlineData("Nope", "X")]
    [InlineData("Mine", "Dev")]
    [InlineData("Mine", "Prod")]
    [InlineData("Mine", "Mine")]
    [InlineData("Mine", "")]
    [InlineData("Mine", "no good")]
    [InlineData("Mine", "Default")]
    [InlineData("Mine", "DEFAULT")]
    public void A_failed_rename_reports_one_error_with_a_hint_and_changes_nothing(string name, string newName)
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        config.DefaultProfile = "Prod";
        local.Selected = "Mine";
        string before = Snapshot(config, local);
        var diagnostics = new DiagnosticBag();

        Assert.False(ProfileEdits.Rename(config, local, name, newName, diagnostics));

        Diagnostic error = Assert.Single(diagnostics.Items);
        Assert.Equal(Severity.Error, error.Severity);
        Assert.NotEmpty(error.Message);
        Assert.NotEmpty(error.Hint);
        Assert.Equal(before, Snapshot(config, local));
    }

    [Theory]
    [InlineData("Default")]
    [InlineData("default")]
    [InlineData("DEFAULT")]
    public void The_name_Default_is_reserved_for_the_top_level_and_Add_refuses_it_with_a_hint(string name)
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        string before = Snapshot(config, local);
        var diagnostics = new DiagnosticBag();

        Assert.False(ProfileEdits.Add(config, local, name, true, Profile(Csv("A")), diagnostics));

        Diagnostic error = Assert.Single(diagnostics.Items);
        Assert.Contains("reserved", error.Message);
        Assert.NotEmpty(error.Hint);
        Assert.Equal(before, Snapshot(config, local));
    }

    [Fact]
    public void Validate_reports_a_hand_written_profile_called_Default()
    {
        var config = new HolySheetConfig { Sources = { Csv("Sheets") } };
        config.Profiles["default"] = Profile(Csv("Sheets"));
        var diagnostics = new DiagnosticBag();

        config.Validate(diagnostics);

        Assert.Contains("'default' is reserved", Assert.Single(diagnostics.Items).Message);
    }

    [Fact]
    public void A_profile_that_leaves_sources_out_reads_the_top_level_sources_and_one_with_an_empty_list_has_no_source()
    {
        var config = new HolySheetConfig { Sources = { Csv("Top") } };
        config.Profiles["OnlyOutput"] = Sections("""{ "output": { "code": "X" } }""");
        config.Profiles["Empty"] = Sections("""{ "sources": [] }""");
        var local = new LocalProfiles();

        var diagnostics = new DiagnosticBag();
        ProfileChoice choice = ProfileSelection.Choose(config, local, "OnlyOutput", null, diagnostics);
        Assert.False(diagnostics.HasErrors);
        Assert.Equal("OnlyOutput", choice.Name);
        Assert.Equal(["Top"], choice.Settings.Sources.Select(source => source.Path));
        Assert.Equal("X", choice.Settings.Output.Code);

        diagnostics = new DiagnosticBag();
        choice = ProfileSelection.Choose(config, local, "Empty", null, diagnostics);
        Assert.Contains("'Empty' has no source", Assert.Single(diagnostics.Items).Message);
        Assert.Null(choice.Name);

        var bare = new HolySheetConfig();
        bare.Profiles["OnlyOutput"] = Sections("""{ "output": { "code": "X" } }""");
        diagnostics = new DiagnosticBag();
        ProfileSelection.Choose(bare, local, "OnlyOutput", null, diagnostics);
        Assert.Contains("'OnlyOutput' has no source", Assert.Single(diagnostics.Items).Message);
    }

    [Theory]
    [InlineData("""{ "sources": [ { "type": "nonsense" } ] }""")]
    [InlineData("""{ "sources": "x" }""")]
    [InlineData("""{ "output": "x" }""")]
    [InlineData("""{ "build": { "validators": "x" } }""")]
    public void A_profile_whose_sections_cannot_be_parsed_is_one_named_error_and_nothing_throws(string json)
    {
        using var temp = new TempDir();
        string text = "{ \"sources\": [ { \"type\": \"csv\", \"path\": \"Top\" } ], \"profiles\": { \"Bad\": " + json + ", \"Good\": { \"output\": { \"code\": \"G\" } } } }";
        File.WriteAllText(Path.Combine(temp.Path, "holysheet.json"), text);
        HolySheetConfig config = HolySheetConfig.Load(Path.Combine(temp.Path, "holysheet.json"));

        var diagnostics = new DiagnosticBag();
        HolySheetConfig run = config.ForRun("Bad", diagnostics);
        Diagnostic error = Assert.Single(diagnostics.Items);
        Assert.Contains("The profile 'Bad' cannot be read", error.Message);
        Assert.NotEmpty(error.Hint);
        Assert.Null(run.ActiveProfile);
        Assert.Equal(["Top"], run.Sources.Select(source => source.Path));

        var local = new LocalProfiles { Selected = "Bad" };
        ProfileListing listing = ProfileSelection.List(config, local, null);
        Assert.Null(listing.Active);
        Assert.Contains("'Bad' cannot be read", listing.Error);
        ProfileEntry bad = listing.Entries.Single(entry => entry.Name == "Bad");
        Assert.Null(bad.Settings);
        Assert.Contains("'Bad' cannot be read", bad.Error);
        ProfileEntry good = listing.Entries.Single(entry => entry.Name == "Good");
        Assert.Null(good.Error);
        Assert.Equal("G", good.Settings!.Output.Code);

        var validation = new DiagnosticBag();
        config.Validate(validation);
        Assert.Contains("The profile 'Bad' cannot be read", Assert.Single(validation.Items).Message);

        (int exitCode, _, string stderr) = Run(temp.Path, "check", "--profile", "Bad");
        Assert.Equal(3, exitCode);
        Assert.Contains("'Bad' cannot be read", stderr);
    }

    [Fact]
    public void An_unreadable_local_profile_can_still_be_listed_and_removed_from_the_command_line()
    {
        using var temp = new TempDir();
        WriteTwoSheetFolders(temp.Path);
        var local = new LocalProfiles();
        local.Profiles["Bad"] = Sections("""{ "sources": [ { "type": "nonsense" } ] }""");
        local.Save(temp.Path);

        (int exitCode, string output, _) = Run(temp.Path, "profile");
        Assert.Equal(0, exitCode);
        Assert.Contains("Bad  (local)", output);

        Assert.Equal(0, Run(temp.Path, "profile", "remove", "Bad").ExitCode);
        Assert.Empty(LocalProfiles.Load(temp.Path).Profiles);
    }

    [Fact]
    public void Profile_add_on_the_command_line_makes_a_local_profile_that_holds_only_sources()
    {
        using var temp = new TempDir();
        WriteFolderConfig(temp.Path);

        Assert.Equal(0, Run(temp.Path, "profile", "add", "Mine", "--folder", "OTHER").ExitCode);

        ProfileConfig mine = LocalProfiles.Load(temp.Path).Profiles["Mine"];
        Assert.Equal(["sources"], KeysOf(mine));
        Assert.Equal("OTHER", HolySheetConfig.Load(Path.Combine(temp.Path, "holysheet.json")).ForProfile(mine).Sources[0].FolderId);
    }

    private static void WriteProfileProject(string directory)
    {
        foreach ((string folder, string rows) in new[] { ("SheetsA", "1\n"), ("SheetsB", "1\n2\n3\n") })
        {
            Directory.CreateDirectory(Path.Combine(directory, folder));
            File.WriteAllText(Path.Combine(directory, folder, "Item.csv"), "Key<int>\nId\n\n" + rows);
        }

        var config = new HolySheetConfig { BaseDirectory = directory, Sources = { Csv("SheetsA") } };
        config.Output.Code = "CodeA";
        config.Output.Data = "DataA";
        config.Codegen.Namespace = "A.Data";
        config.Profiles["Dev"] = Sections("""
            {
              "sources": [ { "type": "csv", "path": "SheetsB" } ],
              "output": { "code": "CodeB", "data": "DataB", "manifestFile": "dev.manifest.json" },
              "codegen": { "namespace": "B.Data" }
            }
            """);
        config.Save(Path.Combine(directory, "holysheet.json"));
    }

    private static string AllText(string directory) =>
        string.Join("\n", Directory.GetFiles(directory, "*", SearchOption.AllDirectories).OrderBy(file => file, StringComparer.Ordinal).Select(File.ReadAllText));

    [Fact]
    public void A_build_under_a_profile_writes_to_its_output_with_its_namespace_and_leaves_the_Default_folders_alone()
    {
        using var temp = new TempDir();
        WriteProfileProject(temp.Path);

        (int exitCode, string output, string error) = Run(temp.Path, "build", "--profile", "Dev");

        Assert.Equal(0, exitCode);
        Assert.True(string.IsNullOrEmpty(error), error);
        Assert.Contains("profile: Dev (config)", output);
        Assert.Contains("1 tables, 3 rows", output);
        string code = temp.Combine("CodeB");
        string data = temp.Combine("DataB");
        Assert.True(File.Exists(Path.Combine(data, "dev.manifest.json")));
        Assert.True(File.Exists(Path.Combine(data, "Item.bytes")));
        Assert.Contains("namespace B.Data", AllText(code));
        Assert.DoesNotContain("A.Data", AllText(code));
        Assert.False(Directory.Exists(temp.Combine("CodeA")));
        Assert.False(Directory.Exists(temp.Combine("DataA")));

        string devCode = AllText(code);
        string devData = AllText(data);
        (exitCode, output, _) = Run(temp.Path, "build");

        Assert.Equal(0, exitCode);
        Assert.Contains("1 tables, 1 rows", output);
        Assert.Contains("namespace A.Data", AllText(temp.Combine("CodeA")));
        Assert.True(File.Exists(temp.Combine("DataA", "tables.manifest.json")));
        Assert.Equal(devCode, AllText(code));
        Assert.Equal(devData, AllText(data));
    }

    [Fact]
    public void Verify_reads_the_chosen_profiles_manifest_name()
    {
        using var temp = new TempDir();
        WriteProfileProject(temp.Path);
        Assert.Equal(0, Run(temp.Path, "build", "--profile", "Dev").ExitCode);
        string data = temp.Combine("DataB");

        Assert.Equal(1, Run(temp.Path, "verify", data).ExitCode);
        Assert.Equal(0, Run(temp.Path, "verify", data, "--profile", "Dev").ExitCode);
        new LocalProfiles { Selected = "Dev" }.Save(temp.Path);
        Assert.Equal(0, Run(temp.Path, "verify", data).ExitCode);
    }

    [Fact]
    public void A_partial_build_after_a_build_under_another_profile_is_refused_instead_of_mixing_sheets()
    {
        using var temp = new TempDir();
        foreach ((string side, string price, string thing) in new[] { ("a", "10", "1"), ("b", "99", "7") })
        {
            Directory.CreateDirectory(temp.Combine(side, "Sheets"));
            Directory.CreateDirectory(temp.Combine(side, "Extra"));
            File.WriteAllText(temp.Combine(side, "Sheets", "Item.csv"), $"Key<int>,int\nId,Price\n,\n1,{price}\n");
            File.WriteAllText(temp.Combine(side, "Extra", "Thing.csv"), $"Key<int>\nId\n\n{thing}\n");
        }

        var config = new HolySheetConfig { BaseDirectory = temp.Path, Sources = { Csv("a/Sheets"), Csv("a/Extra") } };
        config.Profiles["B"] = Sections("""{ "sources": [ { "type": "csv", "path": "b/Sheets" }, { "type": "csv", "path": "b/Extra" } ] }""");
        config.Save(temp.Combine("holysheet.json"));
        byte[] Item() => File.ReadAllBytes(temp.Combine("Generated", "Data", "Item.bytes"));

        Assert.Equal(0, Run(temp.Path, "build").ExitCode);
        byte[] fromA = Item();

        (int exitCode, string output, string error) = Run(temp.Path, "build", "--profile", "B", "--only", "Extra");
        Assert.Equal(1, exitCode);
        Assert.Contains("a different profile", output + error);
        Assert.Equal(fromA, Item());

        Assert.Equal(0, Run(temp.Path, "build", "--profile", "B").ExitCode);
        byte[] fromB = Item();
        Assert.NotEqual(fromA, fromB);
        Assert.Equal(0, Run(temp.Path, "build", "--profile", "B", "--only", "Extra").ExitCode);
        Assert.Equal(fromB, Item());

        (exitCode, output, error) = Run(temp.Path, "build", "--only", "Extra");
        Assert.Equal(1, exitCode);
        Assert.Contains("a different profile", output + error);
        Assert.Equal(fromB, Item());
    }

    [Fact]
    public void The_sheet_cache_remembers_the_profile_that_made_it_and_an_older_index_counts_as_no_profile()
    {
        using var temp = new TempDir();
        var workbook = new Workbook("Book", [Sheets.Of("Item", "Key<int>\nId\n\n1\n")]);

        SheetCache.Save(temp.Path, [workbook], "manifest");
        Assert.Equal("", SheetCache.Load(temp.Path)!.Profile);

        SheetCache.Save(temp.Path, [workbook], "manifest", "local:Dev");
        SheetCache cache = SheetCache.Load(temp.Path)!;
        Assert.Equal("local:Dev", cache.Profile);
        Assert.Equal(SheetCache.HashManifest("manifest"), cache.ManifestHash);
        Assert.Equal("Item", cache.Workbooks.Single().Sheets.Single().Name);
    }

    [Fact]
    public void A_profile_names_its_key_file_after_itself_and_Default_keeps_the_plain_name()
    {
        Assert.Equal("holysheet.private.key", SigningKeys.FileNameFor(null));
        Assert.Equal("holysheet.Dev.private.key", SigningKeys.FileNameFor("Dev"));
        Assert.Equal(SigningKeys.DefaultFileName, SigningKeys.FileNameFor(null));
    }

    [Fact]
    public void A_new_profile_takes_the_first_ProfileN_that_neither_store_holds()
    {
        HolySheetConfig config = TopLevel();
        var local = new LocalProfiles();
        Assert.Equal("Profile1", ProfileSelection.FreeName(config, local));

        config.Profiles["Profile1"] = Sections("""{ "sources": [ { "type": "csv", "path": "A" } ] }""");
        local.Profiles["Profile3"] = Sections("""{ "sources": [ { "type": "csv", "path": "B" } ] }""");
        Assert.Equal("Profile2", ProfileSelection.FreeName(config, local));

        local.Profiles["Profile2"] = Sections("""{ "sources": [ { "type": "csv", "path": "C" } ] }""");
        Assert.Equal("Profile4", ProfileSelection.FreeName(config, local));
    }
}
