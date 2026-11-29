using HolySheet.Core;
using HolySheet.Core.Config;

namespace HolySheet.Tests;

[Collection("console")]
public partial class ProfileTests
{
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

    private static SourceConfig Csv(string path) => new() { Type = SourceType.Csv, Path = path };

    private static SourceConfig Folder(string id) => new() { Type = SourceType.GoogleFolder, FolderId = id, Snapshot = "snap", Auth = { Type = GoogleAuthType.ApiKey, ApiKeyEnv = "KEY" } };

    private static ProfileConfig Profile(params SourceConfig[] sources) => ProfileConfig.FromSources(sources);

    private static List<SourceConfig> SourcesOf(HolySheetConfig config, ProfileConfig profile) => config.ForProfile(profile).Sources;

    private static string WriteTwoSheetFolders(string directory)
    {
        Directory.CreateDirectory(Path.Combine(directory, "SheetsA"));
        Directory.CreateDirectory(Path.Combine(directory, "SheetsB"));
        File.WriteAllText(Path.Combine(directory, "SheetsA", "Item.csv"), "Key<int>\nId\n\n1\n");
        File.WriteAllText(Path.Combine(directory, "SheetsB", "Item.csv"), "Key<int>\nId\n\n1\n2\n3\n");
        var config = new HolySheetConfig { BaseDirectory = directory, Sources = { Csv("SheetsA") }, DefaultProfile = null };
        config.Profiles["Dev"] = Profile(Csv("SheetsA"));
        config.Profiles["Prod"] = Profile(Csv("SheetsB"));
        string path = Path.Combine(directory, "holysheet.json");
        config.Save(path);
        return path;
    }

    private static string WriteFolderConfig(string directory)
    {
        var config = new HolySheetConfig { BaseDirectory = directory, Sources = { Folder("PROD") } };
        string path = Path.Combine(directory, "holysheet.json");
        config.Save(path);
        return path;
    }

    [Fact]
    public void A_config_without_profiles_round_trips_unchanged_and_writes_no_profile_keys()
    {
        var config = new HolySheetConfig { Sources = { Csv("Sheets"), Folder("PROD") } };
        string json = config.ToJson();
        Assert.DoesNotContain("profile", json);
        Assert.Equal(json, HolySheetConfig.Parse(json, config.BaseDirectory).ToJson());
    }

    [Fact]
    public void A_config_with_profiles_round_trips()
    {
        var config = new HolySheetConfig { Sources = { Folder("PROD") }, DefaultProfile = "Dev" };
        config.Profiles["Dev"] = Profile(Folder("DEV"));
        config.Profiles["Local"] = Profile(Csv("Sheets"), Csv("More"));
        string json = config.ToJson();

        HolySheetConfig parsed = HolySheetConfig.Parse(json, config.BaseDirectory);
        Assert.Equal("Dev", parsed.DefaultProfile);
        Assert.Equal(["Dev", "Local"], parsed.Profiles.Keys);
        Assert.Equal("DEV", SourcesOf(parsed, parsed.Profiles["Dev"])[0].FolderId);
        Assert.Equal(["Sheets", "More"], SourcesOf(parsed, parsed.Profiles["Local"]).Select(source => source.Path));
        Assert.Equal(json, parsed.ToJson());
    }

    [Fact]
    public void Two_checkouts_with_the_same_config_read_different_sources()
    {
        using var first = new TempDir();
        using var second = new TempDir();
        string firstConfig = WriteTwoSheetFolders(first.Path);
        string secondConfig = WriteTwoSheetFolders(second.Path);
        Assert.Equal(File.ReadAllText(firstConfig), File.ReadAllText(secondConfig));
        new LocalProfiles { Selected = "Dev" }.Save(first.Path);
        new LocalProfiles { Selected = "Prod" }.Save(second.Path);

        BuildResult fromFirst = TableBuild.Run(HolySheetConfig.LoadForRun(firstConfig), new TableBuildOptions());
        BuildResult fromSecond = TableBuild.Run(HolySheetConfig.LoadForRun(secondConfig), new TableBuildOptions());

        Assert.True(fromFirst.Success);
        Assert.True(fromSecond.Success);
        Assert.Equal(1, fromFirst.RowCount);
        Assert.Equal(3, fromSecond.RowCount);
    }

    [Fact]
    public void The_flag_beats_the_environment_beats_the_local_file_beats_the_config_default_beats_none()
    {
        var config = new HolySheetConfig { Sources = { Csv("Top") }, DefaultProfile = "FromConfig" };
        foreach (string name in new[] { "FromFlag", "FromEnvironment", "FromLocal", "FromConfig" })
        {
            config.Profiles[name] = Profile(Csv(name));
        }

        var local = new LocalProfiles { Selected = "FromLocal" };
        ProfileChoice Choose(HolySheetConfig source, LocalProfiles state, string? flag, string? environment) =>
            ProfileSelection.Choose(source, state, flag, environment, new DiagnosticBag());

        ProfileChoice choice = Choose(config, local, "FromFlag", "FromEnvironment");
        Assert.Equal(("FromFlag", ProfileSelectedBy.Flag), (choice.Name, choice.SelectedBy));
        choice = Choose(config, local, null, "FromEnvironment");
        Assert.Equal(("FromEnvironment", ProfileSelectedBy.Environment), (choice.Name, choice.SelectedBy));
        choice = Choose(config, local, null, null);
        Assert.Equal(("FromLocal", ProfileSelectedBy.LocalFile), (choice.Name, choice.SelectedBy));
        choice = Choose(config, new LocalProfiles(), null, null);
        Assert.Equal(("FromConfig", ProfileSelectedBy.ConfigDefault), (choice.Name, choice.SelectedBy));
        Assert.False(choice.IsLocal);

        config.DefaultProfile = null;
        choice = Choose(config, new LocalProfiles(), null, null);
        Assert.Null(choice.Name);
        Assert.Equal(ProfileSelectedBy.None, choice.SelectedBy);
        Assert.Equal("Top", choice.Settings.Sources[0].Path);
    }

    [Fact]
    public void A_local_profile_shadows_a_tracked_one_and_is_marked_local()
    {
        var config = new HolySheetConfig { Sources = { Csv("Top") } };
        config.Profiles["Dev"] = Profile(Csv("Tracked"));
        var local = new LocalProfiles();
        local.Profiles["Dev"] = Profile(Csv("Mine"));

        ProfileChoice choice = ProfileSelection.Choose(config, local, "Dev", null, new DiagnosticBag());
        Assert.True(choice.IsLocal);
        Assert.Equal("Mine", choice.Settings.Sources[0].Path);
    }

    [Fact]
    public void An_unknown_profile_fails_and_lists_the_available_names()
    {
        using var temp = new TempDir();
        WriteTwoSheetFolders(temp.Path);
        var local = new LocalProfiles();
        local.Profiles["Mine"] = Profile(Csv("SheetsA"));
        local.Save(temp.Path);

        (int exitCode, _, string error) = Run(temp.Path, "check", "--profile", "Nope");

        Assert.Equal(3, exitCode);
        Assert.Contains("'Nope' does not exist", error);
        Assert.Contains("Available profiles: Dev, Mine, Prod.", error);
    }

    [Fact]
    public void Invalid_profile_names_and_empty_profiles_are_reported()
    {
        var config = new HolySheetConfig { Sources = { Csv("Sheets") } };
        config.Profiles["bad name"] = Profile(Csv("Sheets"));
        config.Profiles["Empty"] = Profile();
        var diagnostics = new DiagnosticBag();
        config.Validate(diagnostics);

        string messages = string.Join("\n", diagnostics.Items.Select(item => item.Message));
        Assert.Contains("'bad name' is not valid", messages);
        Assert.Contains("'Empty' has no source", messages);
    }

    [Fact]
    public void Saving_the_document_config_after_a_run_with_a_profile_keeps_the_top_level_sources()
    {
        using var temp = new TempDir();
        string path = WriteTwoSheetFolders(temp.Path);
        HolySheetConfig document = HolySheetConfig.Load(path);
        HolySheetConfig run = document.ForRun("Prod", new DiagnosticBag());
        Assert.Equal("SheetsB", run.Sources[0].Path);
        Assert.Equal("Prod", run.ActiveProfile);

        document.BuildLabel = "edited";
        document.Save(path);

        HolySheetConfig saved = HolySheetConfig.Load(path);
        Assert.Equal("SheetsA", Assert.Single(saved.Sources).Path);
        Assert.Equal("SheetsB", SourcesOf(saved, saved.Profiles["Prod"])[0].Path);
        Assert.Throws<InvalidOperationException>(() => run.Save(path));
    }

    [Fact]
    public void Profile_add_use_and_remove_change_what_builds_read()
    {
        using var temp = new TempDir();
        string path = WriteFolderConfig(temp.Path);

        (int exitCode, string output, _) = Run(temp.Path, "profile", "add", "Mine", "--folder", "https://drive.google.com/drive/folders/ABC-123_x?usp=sharing");
        Assert.Equal(0, exitCode);
        Assert.Contains("ABC-123_x", output);
        Assert.Equal("PROD", HolySheetConfig.LoadForRun(path).Sources[0].FolderId);

        (exitCode, _, _) = Run(temp.Path, "profile", "use", "Mine");
        Assert.Equal(0, exitCode);
        HolySheetConfig run = HolySheetConfig.LoadForRun(path);
        Assert.Equal("Mine", run.ActiveProfile);
        Assert.True(run.ActiveProfileIsLocal);
        Assert.Equal("ABC-123_x", run.Sources[0].FolderId);
        Assert.Equal("snap", run.Sources[0].Snapshot);
        Assert.Equal(GoogleAuthType.ApiKey, run.Sources[0].Auth.Type);

        (_, output, _) = Run(temp.Path, "profile");
        Assert.Contains("* Mine  (local)  selected by local file", output);

        (exitCode, _, _) = Run(temp.Path, "profile", "remove", "Mine");
        Assert.Equal(0, exitCode);
        run = HolySheetConfig.LoadForRun(path);
        Assert.Null(run.ActiveProfile);
        Assert.Equal("PROD", run.Sources[0].FolderId);
        Assert.Empty(LocalProfiles.Load(temp.Path).Profiles);
        Assert.Null(LocalProfiles.Load(temp.Path).Selected);
    }

    [Fact]
    public void Profile_use_none_reads_the_top_level_sources_even_with_a_config_default()
    {
        using var temp = new TempDir();
        string path = WriteTwoSheetFolders(temp.Path);
        HolySheetConfig document = HolySheetConfig.Load(path);
        document.DefaultProfile = "Prod";
        document.Save(path);
        Assert.Equal("SheetsB", HolySheetConfig.LoadForRun(path).Sources[0].Path);

        Assert.Equal(0, Run(temp.Path, "profile", "use", "--none").ExitCode);

        HolySheetConfig run = HolySheetConfig.LoadForRun(path);
        Assert.Null(run.ActiveProfile);
        Assert.Equal("SheetsA", run.Sources[0].Path);
    }

    [Fact]
    public void Profile_use_rejects_an_unknown_name_and_remove_keeps_tracked_profiles()
    {
        using var temp = new TempDir();
        WriteTwoSheetFolders(temp.Path);

        (int exitCode, _, string error) = Run(temp.Path, "profile", "use", "Nope");
        Assert.Equal(3, exitCode);
        Assert.Contains("Available profiles: Dev, Prod.", error);
        Assert.False(File.Exists(Path.Combine(temp.Path, LocalProfiles.RelativePath)));

        (exitCode, _, error) = Run(temp.Path, "profile", "remove", "Dev");
        Assert.Equal(3, exitCode);
        Assert.Contains("defined in holysheet.json", error);
    }

    [Fact]
    public void Build_and_check_print_the_active_profile_and_put_it_in_the_json_document()
    {
        using var temp = new TempDir();
        WriteTwoSheetFolders(temp.Path);

        (int exitCode, string output, _) = Run(temp.Path, "check", "--profile", "Prod");
        Assert.Equal(0, exitCode);
        Assert.Contains("profile: Prod (config)", output);
        Assert.Contains("3 rows", output);

        var local = new LocalProfiles { Selected = "Mine" };
        local.Profiles["Mine"] = Profile(Csv("SheetsA"));
        local.Save(temp.Path);
        (_, output, _) = Run(temp.Path, "check");
        Assert.Contains("profile: Mine (local)", output);

        (_, output, _) = Run(temp.Path, "check", "--json");
        Assert.Contains("\"profile\": \"Mine\"", output);

        File.Delete(Path.Combine(temp.Path, LocalProfiles.RelativePath));
        (_, output, _) = Run(temp.Path, "check", "--json");
        Assert.DoesNotContain("\"profile\"", output);
    }

    [Fact]
    public void The_first_write_of_the_local_file_adds_a_gitignore_that_ignores_everything()
    {
        using var temp = new TempDir();
        string ignore = Path.Combine(temp.Path, ".holysheet", "local", ".gitignore");
        Assert.False(File.Exists(ignore));

        new LocalProfiles { Selected = "Dev" }.Save(temp.Path);

        Assert.Equal("*", File.ReadAllText(ignore).Trim());
        Assert.Equal("Dev", LocalProfiles.Load(temp.Path).Selected);
    }

    private static (HolySheetConfig Config, LocalProfiles Local) TwoStores()
    {
        var config = new HolySheetConfig { Sources = { Csv("Top") } };
        config.Profiles["Dev"] = Profile(Csv("TrackedDev"));
        config.Profiles["Prod"] = Profile(Csv("TrackedProd"));
        var local = new LocalProfiles();
        local.Profiles["Dev"] = Profile(Csv("MineDev"));
        local.Profiles["Mine"] = Profile(Csv("MineOnly"));
        return (config, local);
    }

    private static string Snapshot(HolySheetConfig config, LocalProfiles local) =>
        config.ToJson() + "|" + local.Selected + "|" + string.Join(",", local.Profiles.Select(item => item.Key + "=" + item.Value.Sections.ToValue().ToJson(false)));

    [Fact]
    public void List_reports_the_active_profile_and_who_selected_it()
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        ProfileListing none = ProfileSelection.List(config, local, null);
        Assert.Null(none.Active);
        Assert.Equal(ProfileSelectedBy.None, none.SelectedBy);
        Assert.Null(none.Error);

        config.DefaultProfile = "Prod";
        ProfileListing byDefault = ProfileSelection.List(config, local, null);
        Assert.Equal(("Prod", ProfileSelectedBy.ConfigDefault), (byDefault.Active, byDefault.SelectedBy));

        local.Selected = "Mine";
        ProfileListing byFile = ProfileSelection.List(config, local, null);
        Assert.Equal(("Mine", ProfileSelectedBy.LocalFile), (byFile.Active, byFile.SelectedBy));

        ProfileListing byEnvironment = ProfileSelection.List(config, local, "Prod");
        Assert.Equal(("Prod", ProfileSelectedBy.Environment), (byEnvironment.Active, byEnvironment.SelectedBy));

        local.Selected = "";
        ProfileListing topLevel = ProfileSelection.List(config, local, null);
        Assert.Null(topLevel.Active);
        Assert.Null(topLevel.Error);
    }

    [Fact]
    public void List_reports_an_error_for_a_missing_and_for_an_empty_selected_profile()
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        local.Selected = "Gone";
        ProfileListing missing = ProfileSelection.List(config, local, null);
        Assert.Null(missing.Active);
        Assert.Contains("'Gone' does not exist", missing.Error);
        Assert.Equal(3, missing.Entries.Count);

        local.Profiles["Empty"] = Profile();
        local.Selected = "Empty";
        ProfileListing empty = ProfileSelection.List(config, local, null);
        Assert.Null(empty.Active);
        Assert.Contains("'Empty' has no source", empty.Error);
        Assert.Contains(empty.Entries, entry => entry.Name == "Empty");
    }

    [Fact]
    public void List_has_one_entry_per_name_and_the_local_one_wins()
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        ProfileListing listing = ProfileSelection.List(config, local, null);

        Assert.Equal(["Dev", "Mine", "Prod"], listing.Entries.Select(entry => entry.Name));
        Assert.Equal([true, true, false], listing.Entries.Select(entry => entry.IsLocal));
        Assert.Equal("MineDev", listing.Entries[0].Settings!.Sources[0].Path);
        Assert.Equal("TrackedProd", listing.Entries[2].Settings!.Sources[0].Path);
    }

    [Fact]
    public void Use_sets_the_local_selection_and_none_beats_a_config_default()
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        config.DefaultProfile = "Prod";
        var diagnostics = new DiagnosticBag();

        Assert.True(ProfileEdits.Use(config, local, "Mine", diagnostics));
        Assert.Equal("Mine", local.Selected);
        Assert.True(ProfileEdits.Use(config, local, null, diagnostics));
        Assert.Equal("", local.Selected);
        Assert.Null(ProfileSelection.List(config, local, null).Active);
        Assert.False(diagnostics.HasErrors);
        Assert.Equal("Prod", config.DefaultProfile);
    }

    [Fact]
    public void Use_with_an_unknown_name_fails_with_a_hint_and_changes_nothing()
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        local.Selected = "Mine";
        string before = Snapshot(config, local);
        var diagnostics = new DiagnosticBag();

        Assert.False(ProfileEdits.Use(config, local, "Nope", diagnostics));

        Diagnostic error = Assert.Single(diagnostics.Items);
        Assert.Contains("'Nope' does not exist", error.Message);
        Assert.Contains("Available profiles: Dev, Mine, Prod.", error.Message);
        Assert.NotEmpty(error.Hint);
        Assert.Equal(before, Snapshot(config, local));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Add_puts_a_copy_of_the_sources_in_the_asked_store(bool isLocal)
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        List<SourceConfig> sources = new() { Csv("A"), Csv("B") };
        var diagnostics = new DiagnosticBag();

        Assert.True(ProfileEdits.Add(config, local, "New-1.x", isLocal, ProfileConfig.FromSources(sources), diagnostics));

        ProfileConfig added = isLocal ? local.Profiles["New-1.x"] : config.Profiles["New-1.x"];
        Assert.False(isLocal ? config.Profiles.ContainsKey("New-1.x") : local.Profiles.ContainsKey("New-1.x"));
        Assert.Equal(["A", "B"], SourcesOf(config, added).Select(source => source.Path));
        Assert.NotSame(sources[0], SourcesOf(config, added)[0]);
        sources[0].Path = "Changed";
        Assert.Equal("A", SourcesOf(config, added)[0].Path);
        Assert.False(diagnostics.HasErrors);
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad name")]
    [InlineData("Dev")]
    [InlineData("Mine")]
    [InlineData("Prod")]
    public void A_failed_add_reports_one_error_with_a_hint_and_changes_nothing(string name)
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        string before = Snapshot(config, local);
        var diagnostics = new DiagnosticBag();

        Assert.False(ProfileEdits.Add(config, local, name, true, Profile(Csv("A")), diagnostics));

        Diagnostic error = Assert.Single(diagnostics.Items);
        Assert.Equal(Severity.Error, error.Severity);
        Assert.NotEmpty(error.Message);
        Assert.NotEmpty(error.Hint);
        Assert.Equal(before, Snapshot(config, local));
    }

    [Fact]
    public void Remove_takes_the_profile_from_the_store_Choose_reads_first()
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        var diagnostics = new DiagnosticBag();

        Assert.True(ProfileEdits.Remove(config, local, "Dev", diagnostics));
        Assert.False(local.Profiles.ContainsKey("Dev"));
        Assert.True(config.Profiles.ContainsKey("Dev"));

        Assert.True(ProfileEdits.Remove(config, local, "Dev", diagnostics));
        Assert.False(config.Profiles.ContainsKey("Dev"));
        Assert.False(diagnostics.HasErrors);
    }

    [Fact]
    public void Remove_clears_the_selection_and_the_config_default_that_named_it()
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        config.DefaultProfile = "Prod";
        local.Selected = "Mine";
        var diagnostics = new DiagnosticBag();

        Assert.True(ProfileEdits.Remove(config, local, "Mine", diagnostics));
        Assert.Null(local.Selected);
        Assert.Equal("Prod", config.DefaultProfile);

        local.Selected = "Prod";
        Assert.True(ProfileEdits.Remove(config, local, "Prod", diagnostics));
        Assert.Null(local.Selected);
        Assert.Null(config.DefaultProfile);

        local.Selected = "";
        Assert.True(ProfileEdits.Remove(config, local, "Dev", diagnostics));
        Assert.Equal("", local.Selected);
    }

    [Fact]
    public void Removing_a_local_profile_leaves_holysheet_json_as_it_was()
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        config.DefaultProfile = "Dev";
        string before = config.ToJson();
        var diagnostics = new DiagnosticBag();

        Assert.True(ProfileEdits.Remove(config, local, "Dev", diagnostics));

        Assert.False(local.Profiles.ContainsKey("Dev"));
        Assert.Equal(before, config.ToJson());
    }

    [Fact]
    public void Removing_a_missing_profile_reports_one_error_with_a_hint_and_changes_nothing()
    {
        (HolySheetConfig config, LocalProfiles local) = TwoStores();
        config.DefaultProfile = "Prod";
        local.Selected = "Mine";
        string before = Snapshot(config, local);
        var diagnostics = new DiagnosticBag();

        Assert.False(ProfileEdits.Remove(config, local, "Nope", diagnostics));

        Diagnostic error = Assert.Single(diagnostics.Items);
        Assert.Contains("'Nope' does not exist", error.Message);
        Assert.NotEmpty(error.Hint);
        Assert.Equal(before, Snapshot(config, local));
    }
}
