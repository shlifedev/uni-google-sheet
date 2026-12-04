using HolySheet.Core;
using HolySheet.Core.Config;

namespace HolySheet.Tests;

public sealed class ProfileInheritanceTests
{
    private static ProfileConfig Profile(string json) => new(JsonValue.Parse(json).AsObject!);
    private static ProfileReference Shared(string name) => new("shared", name);
    private static HolySheetConfig Config()
    {
        var config = new HolySheetConfig();
        config.Sources.Add(new SourceConfig { Type = SourceType.Google, SpreadsheetId = "original", Auth = { Type = GoogleAuthType.ApiKey, ApiKeyEnv = "TEAM_KEY" } });
        config.Output.Data = "ParentData";
        config.Output.Schema = false;
        config.Signing.PublicKey = "team-key";
        return config;
    }
    private static void Ok(bool success, DiagnosticBag errors) => Assert.True(success, string.Join("\n", errors.Items.Select(item => item.Message)));

    [Fact]
    public void Multiple_levels_merge_fields_and_preserve_explicit_null_false_and_empty_arrays()
    {
        var config = Config();
        var local = new LocalProfiles();
        config.Profiles["Dev"] = Profile("""{"inherits":{"scope":"default"},"output":{"code":"DevCode"},"build":{"parallel":false}}""");
        local.Profiles["Mine"] = Profile("""{"inherits":{"scope":"shared","name":"Dev"},"signing":{"publicKey":null},"build":{"validators":[]}}""");
        HolySheetConfig result = ProfileInheritance.Resolve(config, local, new("local", "Mine"));
        Assert.Equal("DevCode", result.Output.Code);
        Assert.Equal("ParentData", result.Output.Data);
        Assert.False(result.Output.Schema);
        Assert.False(result.Parallel);
        Assert.Null(result.Signing.PublicKey);
        Assert.Empty(result.ValidatorAssemblies);
        Assert.Equal("team-key", config.Signing.PublicKey);
        config.Output.Data = "Changed";
        Assert.Equal("Changed", ProfileInheritance.Resolve(config, local, new("local", "Mine")).Output.Data);
    }

    [Fact]
    public void A_pinned_equal_value_survives_edits_and_reload_until_the_override_is_disabled()
    {
        using var temp = new TempDir();
        var config = Config();
        config.BaseDirectory = temp.Path;
        var local = new LocalProfiles();
        var errors = new DiagnosticBag();
        Ok(ProfileInheritance.Create(config, local, "Dev", false, ProfileReference.Default, errors), errors);
        Ok(ProfileInheritance.SetOverride(config, local, Shared("Dev"), "output/data", true, errors), errors);
        HolySheetConfig edited = ProfileInheritance.Resolve(config, local, Shared("Dev"));
        edited.BuildLabel = "child";
        Ok(ProfileEdits.Replace(config, local, "Dev", edited, errors), errors);
        config.Output.Data = "Changed";
        string path = Path.Combine(temp.Path, "holysheet.json");
        config.Save(path);
        config = HolySheetConfig.Load(path);
        Assert.Equal("ParentData", ProfileInheritance.Resolve(config, local, Shared("Dev")).Output.Data);
        Assert.Null(config.Profiles["Dev"].Sections["codegen"]);
        Ok(ProfileInheritance.SetOverride(config, local, Shared("Dev"), "output/data", false, errors), errors);
        Assert.Equal("Changed", ProfileInheritance.Resolve(config, local, Shared("Dev")).Output.Data);
    }

    [Fact]
    public void Source_field_overrides_follow_ids_across_reordering_and_keep_authentication_inherited()
    {
        var config = Config();
        config.Sources.Add(new SourceConfig { Type = SourceType.Csv, Path = "Other" });
        var local = new LocalProfiles();
        var errors = new DiagnosticBag();
        Ok(ProfileInheritance.Create(config, local, "Dev", false, ProfileReference.Default, errors), errors);
        Assert.Null(config.Sources[0].Id);
        Ok(ProfileInheritance.SetOverride(config, local, Shared("Dev"), "sources/0/spreadsheetId", true, errors), errors);
        Assert.NotNull(config.Sources[0].Id);
        var edited = ProfileInheritance.Resolve(config, local, Shared("Dev"));
        edited.Sources[0].SpreadsheetId = "copy";
        Ok(ProfileEdits.Replace(config, local, "Dev", edited, errors), errors);
        config.Sources[0].Auth.ApiKeyEnv = "NEW_KEY";
        config.Sources.Reverse();
        var result = ProfileInheritance.Resolve(config, local, Shared("Dev"));
        Assert.Equal("copy", result.Sources[1].SpreadsheetId);
        Assert.Equal("NEW_KEY", result.Sources[1].Auth.ApiKeyEnv);
        Assert.True(ProfileInheritance.IsOverridden(config.Profiles["Dev"], result, "sources/1/spreadsheetId"));
        Assert.False(ProfileInheritance.IsOverridden(config.Profiles["Dev"], result, "sources/1/auth/apiKeyEnv"));
        config.Sources.RemoveAt(1);
        Assert.Contains("no longer exists", Assert.Throws<JsonFormatException>(() => ProfileInheritance.Resolve(config, local, Shared("Dev"))).Message);
    }

    [Fact]
    public void Whole_list_override_materializes_field_overrides_and_reset_restores_the_parent_list()
    {
        var config = Config();
        var local = new LocalProfiles();
        var errors = new DiagnosticBag();
        config.Profiles["Dev"] = Profile("""{"inherits":{"scope":"default"}}""");
        Ok(ProfileInheritance.SetOverride(config, local, Shared("Dev"), "sources/0/spreadsheetId", true, errors), errors);
        var edited = ProfileInheritance.Resolve(config, local, Shared("Dev"));
        edited.Sources[0].SpreadsheetId = "copy";
        Ok(ProfileEdits.Replace(config, local, "Dev", edited, errors), errors);
        Ok(ProfileInheritance.SetOverride(config, local, Shared("Dev"), "sources", true, errors), errors);
        Assert.Null(config.Profiles["Dev"].Sections["sourceOverrides"]);
        edited = ProfileInheritance.Resolve(config, local, Shared("Dev"));
        Assert.Equal("copy", edited.Sources[0].SpreadsheetId);
        edited.Sources.Clear();
        Ok(ProfileEdits.Replace(config, local, "Dev", edited, errors), errors);
        Assert.Empty(ProfileInheritance.Resolve(config, local, Shared("Dev")).Sources);
        Ok(ProfileInheritance.SetOverride(config, local, Shared("Dev"), "sources", false, errors), errors);
        Assert.Equal("original", ProfileInheritance.Resolve(config, local, Shared("Dev")).Sources[0].SpreadsheetId);
    }

    [Fact]
    public void Converting_and_detaching_a_legacy_profile_preserves_its_effective_settings()
    {
        var config = Config();
        var local = new LocalProfiles();
        var errors = new DiagnosticBag();
        config.Profiles["Dev"] = Profile("""{"output":{"code":"OnlyCode"},"signing":{}}""");
        string before = ProfileInheritance.Resolve(config, local, Shared("Dev")).ToSettingsJson();
        Ok(ProfileInheritance.SetParent(config, local, Shared("Dev"), ProfileReference.Default, errors), errors);
        Assert.Equal(before, ProfileInheritance.Resolve(config, local, Shared("Dev")).ToSettingsJson());
        Ok(ProfileInheritance.SetParent(config, local, Shared("Dev"), null, errors), errors);
        config.Output.Data = "Later";
        Assert.Equal(before, ProfileInheritance.Resolve(config, local, Shared("Dev")).ToSettingsJson());
    }

    [Fact]
    public void Scoped_parents_are_unambiguous_and_parent_rename_and_delete_observe_children()
    {
        var config = Config();
        var local = new LocalProfiles();
        var errors = new DiagnosticBag();
        config.Profiles["Dev"] = Profile("""{"output":{"data":"Shared"}}""");
        local.Profiles["Dev"] = Profile("""{"output":{"data":"Local"}}""");
        Ok(ProfileInheritance.Create(config, local, "Child", true, Shared("Dev"), errors), errors);
        Assert.Equal("Shared", ProfileInheritance.Resolve(config, local, new("local", "Child")).Output.Data);
        Assert.Equal("Local", ProfileSelection.Choose(config, local, "Dev", null, errors).Settings.Output.Data);
        Assert.False(ProfileEdits.Remove(config, local, "shared:Dev", new DiagnosticBag()));
        Ok(ProfileEdits.Rename(config, local, "shared:Dev", "Team", errors), errors);
        Assert.Equal(Shared("Team"), ProfileInheritance.Parent(local.Profiles["Child"]));
        Assert.True(local.Profiles.ContainsKey("Dev"));
    }

    [Theory]
    [InlineData("{\"inherits\":{\"scope\":\"shared\",\"name\":\"Dev\"}}", "cycle")]
    [InlineData("{\"inherits\":{\"scope\":\"shared\",\"name\":\"Missing\"}}", "does not exist")]
    [InlineData("{\"inherits\":{\"scope\":\"local\",\"name\":\"Mine\"}}", "cannot inherit a local")]
    [InlineData("{\"inherits\":{\"scope\":\"default\"},\"sources\":[],\"sourceOverrides\":{}}", "not both")]
    public void Invalid_inheritance_is_reported_without_a_fallback(string json, string error)
    {
        var config = Config();
        config.Profiles["Dev"] = Profile(json);
        var diagnostics = new DiagnosticBag();
        Assert.Null(ProfileSelection.SettingsOf(config, new LocalProfiles(), "Dev", diagnostics));
        Assert.Contains(error, Assert.Single(diagnostics.Items).Message);
    }

    [Fact]
    public void Invalid_reparenting_is_atomic_and_duplicate_source_ids_are_rejected()
    {
        var config = Config();
        var local = new LocalProfiles();
        var errors = new DiagnosticBag();
        Ok(ProfileInheritance.Create(config, local, "A", false, ProfileReference.Default, errors), errors);
        Ok(ProfileInheritance.Create(config, local, "B", false, Shared("A"), errors), errors);
        string before = config.ToJson();
        Assert.False(ProfileInheritance.SetParent(config, local, Shared("A"), Shared("B"), errors));
        Assert.Equal(before, config.ToJson());
        config.Sources[0].Id = "same";
        config.Sources.Add(new SourceConfig { Id = "same", Type = SourceType.Csv, Path = "Other" });
        Assert.Contains("unique", Assert.Throws<JsonFormatException>(() => ProfileInheritance.Resolve(config, local, Shared("B"))).Message);
    }
}
