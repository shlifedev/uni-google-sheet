using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using HolySheet.Core;
using HolySheet.Core.Codecs;
using HolySheet.Core.Config;
using HolySheet.Core.Csv;
using HolySheet.Core.Output;
using HolySheet.Core.Sources;
using HolySheet.Tooling;

namespace HolySheet.Desktop.Host;

public sealed record RunRecord(BuildResult Build, CommitReport? Commit, string? Failure, bool Committed, DateTimeOffset FinishedAt);

public sealed partial class DesktopProject
{
    private readonly Action<string, JsonNode?> _notify;
    private readonly object _gate = new();
    private string? _directory;
    private string _configName = HolySheetConfig.DefaultFileName;
    private RunRecord? _last;
    private Task<JsonObject>? _running;

    public DesktopProject(Action<string, JsonNode?> notify, GoogleOAuth? googleOAuth = null)
    {
        _notify = notify;
        _googleOAuth = googleOAuth ?? GoogleOAuth.Default;
    }

    public string? Directory => _directory;

    public string ConfigPath => Path.Combine(RequireDirectory(), _configName);

    public RunRecord? LastRun => _last;

    public static JsonObject AppInfo()
    {
        ICsvParser? fast = CsvBackends.Fast;
        return new JsonObject
        {
            ["tool"] = TableBuild.ToolName,
            ["runtime"] = RuntimeInformation.FrameworkDescription,
            ["os"] = RuntimeInformation.OSDescription,
            ["csvBackends"] = Json.Strings(fast != null ? [CsvBackends.Builtin, fast.Name] : [CsvBackends.Builtin]),
            ["csvDefault"] = CsvBackends.Resolve(CsvBackends.Auto).Name,
            ["sepAvailable"] = fast != null,
            ["sepUnavailableReason"] = fast == null ? CsvBackends.FastUnavailableReason : null,
            ["serializers"] = Json.Strings(TableCodecs.All.Select(codec => codec.Name))
        };
    }

    public JsonObject Open(string path)
    {
        string full = Path.GetFullPath(path);
        string directory;
        string configName;
        if (File.Exists(full))
        {
            directory = Path.GetDirectoryName(full)!;
            configName = Path.GetFileName(full);
        }
        else if (System.IO.Directory.Exists(full))
        {
            directory = full;
            configName = HolySheetConfig.DefaultFileName;
        }
        else
        {
            throw new RpcException(RpcException.ToolError, $"'{full}' does not exist.");
        }

        lock (_gate)
        {
            _googleSignIn?.Cancel();
            _directory = directory;
            _configName = configName;
            _last = null;
        }

        return State();
    }

    public JsonObject Close()
    {
        lock (_gate)
        {
            _googleSignIn?.Cancel();
            _directory = null;
            _configName = HolySheetConfig.DefaultFileName;
            _last = null;
        }

        return State();
    }

    public JsonObject Init(string directory, bool sample, bool? unity)
    {
        ProjectInit.Create(directory, sample, unity);
        return Open(directory);
    }

    public JsonObject State()
    {
        string? directory = _directory;
        string? configPath = directory == null ? null : Path.Combine(directory, _configName);
        var state = new JsonObject
        {
            ["dir"] = directory,
            ["configPath"] = configPath,
            ["hasConfig"] = false,
            ["config"] = null,
            ["configError"] = null,
            ["unityProject"] = directory != null && ProjectInit.IsUnityProject(directory),
            ["sources"] = new JsonArray(),
            ["profiles"] = null,
            ["keyFileExists"] = false,
            ["keyIgnored"] = false,
            ["running"] = IsRunning,
            ["lastRun"] = _last == null ? null : RunJson.Describe(_last)
        };
        if (directory == null || configPath == null || !File.Exists(configPath))
        {
            return state;
        }

        state["hasConfig"] = true;
        HolySheetConfig config;
        try
        {
            config = HolySheetConfig.Load(configPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonFormatException)
        {
            state["configError"] = exception.Message;
            return state;
        }

        HolySheetConfig run = ForRun(config);
        state["canPreviewOffline"] = run.CanPreviewOffline();
        state["profiles"] = ProfilesState(config);
        state["config"] = JsonNode.Parse(config.ToJson());
        state["sources"] = Json.Array(config.Sources.Select(source => (JsonNode?)SourceState(config, source)));
        string keyFile = config.Resolve(config.Signing.PrivateKeyFile ?? KeyPairWriter.DefaultFileName);
        state["keyFileExists"] = File.Exists(keyFile);
        state["keyIgnored"] = KeyPairWriter.IsIgnored(directory, Path.GetFileName(keyFile));
        return state;
    }

    private static JsonObject ProfilesState(HolySheetConfig config)
    {
        LocalProfiles local;
        string? loadError = null;
        try
        {
            local = LocalProfiles.Load(config.BaseDirectory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonFormatException)
        {
            local = new LocalProfiles();
            loadError = exception.Message;
        }

        ProfileListing listing = ProfileSelection.ListAll(config, local);
        var items = new List<JsonNode?> { ProfileItem(config, null, false, config, null, null, false) };
        items.AddRange(listing.Entries.Select(entry => ProfileItem(config, entry.Name, entry.IsLocal, entry.Settings, entry.Error, entry.Profile, !entry.IsLocal && local.Profiles.ContainsKey(entry.Name))));
        return new JsonObject
        {
            ["active"] = listing.Active,
            ["activeKey"] = ProfileInheritance.ReferenceOf(config, local, listing.Active).Key,
            ["selectedBy"] = listing.SelectedBy switch
            {
                ProfileSelectedBy.LocalFile => "localFile",
                ProfileSelectedBy.ConfigDefault => "configDefault",
                ProfileSelectedBy.Environment => "environment",
                _ => "none"
            },
            ["error"] = loadError ?? listing.Error,
            ["items"] = Json.Array(items)
        };
    }

    private static JsonObject ProfileItem(HolySheetConfig document, string? name, bool isLocal, HolySheetConfig? settings, string? error, ProfileConfig? definition, bool shadowed)
    {
        ProfileReference? parent = null;
        try { if (definition != null) parent = ProfileInheritance.Parent(definition); }
        catch (JsonFormatException) { }
        string keyFile = settings == null ? "" : document.Resolve(settings.Signing.PrivateKeyFile ?? KeyPairWriter.DefaultFileName);
        return new JsonObject
        {
            ["name"] = name,
            ["key"] = name == null ? "default" : (isLocal ? "local:" : "shared:") + name,
            ["parent"] = parent == null ? null : JsonNode.Parse(parent.ToJson().ToValue().ToJson(false)),
            ["inherited"] = definition?.Sections[ProfileInheritance.ParentKey] != null,
            ["overrides"] = Json.Array(definition != null && settings != null ? ProfileInheritance.OverridePaths(definition, settings).Select(path => (JsonNode?)System.Text.Json.Nodes.JsonValue.Create(path)) : []),
            ["shadowed"] = shadowed,
            ["local"] = isLocal,
            ["error"] = error,
            ["config"] = settings == null ? null : JsonNode.Parse(settings.ToSettingsJson()),
            ["sources"] = Json.Array((settings?.Sources ?? []).Select(source => (JsonNode?)SourceState(document, source))),
            ["keyFileExists"] = settings != null && File.Exists(keyFile),
            ["keyIgnored"] = settings != null && KeyPairWriter.IsIgnored(document.BaseDirectory, Path.GetFileName(keyFile))
        };
    }

    private static HolySheetConfig ForRun(HolySheetConfig document)
    {
        try
        {
            var diagnostics = new DiagnosticBag();
            HolySheetConfig run = document.ForRun(null, diagnostics);
            return diagnostics.HasErrors ? document : run;
        }
        catch (JsonFormatException)
        {
            return document;
        }
    }

    private static JsonObject SourceState(HolySheetConfig config, SourceConfig source)
    {
        string? resolved = source.Path is { Length: > 0 } path ? config.Resolve(path) : null;
        string? link = source.Type switch
        {
            SourceType.Google when !string.IsNullOrEmpty(source.SpreadsheetId) => HolySheet.Core.Sources.GoogleSheetsSource.SpreadsheetLink(source.SpreadsheetId),
            SourceType.GoogleFolder when !string.IsNullOrEmpty(source.FolderId) => HolySheet.Core.Sources.GoogleFolderSource.FolderLink(source.FolderId),
            _ => null
        };
        return new JsonObject
        {
            ["resolved"] = resolved,
            ["exists"] = resolved != null && (File.Exists(resolved) || System.IO.Directory.Exists(resolved)),
            ["link"] = link,
            ["snapshotResolved"] = source.Snapshot is { Length: > 0 } snapshot ? config.Resolve(snapshot) : null
        };
    }

    public JsonObject UseProfile(string? name) =>
        EditProfiles((config, local, diagnostics) => ProfileEdits.Use(config, local, name, diagnostics));

    public JsonObject AddProfile(string? name, bool isLocal, string? from)
    {
        string? added = null;
        JsonObject state = EditProfiles((config, local, diagnostics) =>
        {
            added = name ?? ProfileSelection.FreeName(config, local);
            return ProfileSelection.SettingsOf(config, local, from, diagnostics) is { } settings
                && ProfileEdits.Add(config, local, added, isLocal, ProfileConfig.FromSettings(settings), diagnostics);
        });
        state["profile"] = added;
        return state;
    }

    public JsonObject InheritProfile(string? name, bool isLocal, JsonObject parent)
    {
        ProfileReference reference = ProfileReference.Parse(HolySheet.Core.Config.JsonValue.Parse(parent.ToJsonString()));
        string? added = null;
        JsonObject state = EditProfiles((config, local, diagnostics) =>
        {
            added = name ?? ProfileSelection.FreeName(config, local);
            return ProfileInheritance.Create(config, local, added, isLocal, reference, diagnostics);
        });
        state["profile"] = added;
        return state;
    }

    public JsonObject SetProfileParent(string name, JsonObject? parent) =>
        EditProfiles((config, local, diagnostics) => ProfileInheritance.SetParent(config, local, ProfileInheritance.ReferenceOf(config, local, name),
            parent == null ? null : ProfileReference.Parse(HolySheet.Core.Config.JsonValue.Parse(parent.ToJsonString())), diagnostics));

    public JsonObject SetProfileOverride(string name, string path, bool enabled) =>
        EditProfiles((config, local, diagnostics) => ProfileInheritance.SetOverride(config, local, ProfileInheritance.ReferenceOf(config, local, name), path, enabled, diagnostics));

    public JsonObject RenameProfile(string name, string to) =>
        EditProfiles((config, local, diagnostics) => ProfileEdits.Rename(config, local, name, to, diagnostics));

    public JsonObject RemoveProfile(string name) =>
        EditProfiles((config, local, diagnostics) => ProfileEdits.Remove(config, local, name, diagnostics));

    public JsonObject SaveProfile(string? name, JsonObject edited)
    {
        HolySheetConfig settings = HolySheetConfig.Parse(Json.WithoutNulls(edited).ToJsonString(), RequireDirectory());
        return EditProfiles((config, local, diagnostics) =>
        {
            if (name != null)
            {
                return ProfileEdits.Replace(config, local, name, settings, diagnostics);
            }

            config.CopySettingsFrom(settings);
            return true;
        });
    }

    private static bool EditSettings(HolySheetConfig config, LocalProfiles local, string? profile, DiagnosticBag diagnostics, Action<HolySheetConfig> change)
    {
        if (profile == null)
        {
            change(config);
            return true;
        }

        if (ProfileSelection.SettingsOf(config, local, profile, diagnostics) is not { } settings)
        {
            return false;
        }

        change(settings);
        return ProfileEdits.Replace(config, local, profile, settings, diagnostics);
    }

    private HolySheetConfig SettingsFor(string? profile)
    {
        RequireDirectory();
        HolySheetConfig config = HolySheetConfig.Load(ConfigPath);
        var diagnostics = new DiagnosticBag();
        return ProfileSelection.SettingsOf(config, profile == null ? new LocalProfiles() : LocalProfiles.Load(config.BaseDirectory), profile, diagnostics)
            ?? throw Failure(diagnostics);
    }

    private static RpcException Failure(DiagnosticBag diagnostics)
    {
        Diagnostic error = diagnostics.Items[0];
        return new RpcException(RpcException.ToolError, error.Hint.Length > 0 ? error.Message + " " + error.Hint : error.Message);
    }

    private JsonObject EditProfiles(Func<HolySheetConfig, LocalProfiles, DiagnosticBag, bool> edit)
    {
        RequireDirectory();
        HolySheetConfig config = HolySheetConfig.Load(ConfigPath);
        LocalProfiles local = LocalProfiles.Load(config.BaseDirectory);
        string configBefore = config.ToJson();
        string localBefore = local.ToJson();
        var diagnostics = new DiagnosticBag();
        if (!edit(config, local, diagnostics))
        {
            throw Failure(diagnostics);
        }

        bool configChanged = config.ToJson() != configBefore;
        if (configChanged)
        {
            config.Save(ConfigPath);
        }

        if (local.ToJson() != localBefore)
        {
            local.Save(config.BaseDirectory);
        }

        JsonObject state = State();
        if (configChanged)
        {
            var problems = new DiagnosticBag();
            config.Validate(problems, requireSources: false);
            state["diagnostics"] = Json.Array(problems.Items.Select(RunJson.Diagnostic));
        }

        return state;
    }

    public JsonObject ToProjectPath(string path)
    {
        string directory = RequireDirectory();
        string full = Path.GetFullPath(path);
        string relative = Path.GetRelativePath(directory, full);
        bool inside = !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
        return new JsonObject { ["path"] = inside ? (relative == "." ? "." : relative.Replace('\\', '/')) : full.Replace('\\', '/'), ["inside"] = inside };
    }

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _running is { IsCompleted: false };
            }
        }
    }

    /// <summary>
    /// Reads the sources and, with <paramref name="commit"/> and no errors, writes code and data. With
    /// <paramref name="only"/> ("Item.xlsx" or "Item.xlsx/Item.Rare"), reads just those again and takes the rest
    /// from the last build. Refuses while another run is going: two builds must never write the same folder.
    /// </summary>
    public Task<JsonObject> RunAsync(bool commit, bool offline, IReadOnlyList<string> only, string trigger, bool refreshGoogle = false,
        (string Workbook, string Sheet, bool UseLocal)? copy = null)
    {
        string configPath = ConfigPath;
        SheetSelection? selection = only.Count > 0 ? SheetSelection.Parse(only) : null;
        Task<JsonObject> task;
        lock (_gate)
        {
            if (_running is { IsCompleted: false })
            {
                throw new RpcException(RpcException.Busy, "A build is already running.");
            }

            BuildResult? previous = copy.HasValue ? _last?.Build : null;
            if (copy.HasValue && previous == null) throw new RpcException(RpcException.ToolError, "Refresh the project before downloading a tab.");
            _notify("run.started", new JsonObject { ["commit"] = commit, ["offline"] = offline, ["only"] = Json.Strings(only), ["trigger"] = trigger });
            task = Task.Run(() => Finish(Run(configPath, commit, offline, selection, refreshGoogle, copy, previous), trigger));
            _running = task;
        }

        return task;
    }

    private static RunRecord Run(string configPath, bool commit, bool offline, SheetSelection? only, bool refreshGoogle,
        (string Workbook, string Sheet, bool UseLocal)? copy, BuildResult? previous)
    {
        try
        {
            HolySheetConfig config = HolySheetConfig.LoadForRun(configPath);
            using var validators = new ValidatorAssemblies();
            var options = new TableBuildOptions { LoadValidatorAssembly = validators.Load, Offline = offline, Only = only, RefreshGoogle = refreshGoogle, KeepGooglePreview = true };
            BuildResult build = copy is { } change && previous != null
                ? GoogleTabCopies.ChangeAsync(config, previous, change.Workbook, change.Sheet, change.UseLocal, options).GetAwaiter().GetResult()
                : TableBuild.Run(config, options);
            CommitReport? report = commit && build.Success ? TableBuild.Commit(config, build) : null;
            build.ReleaseBuildData();
            return new RunRecord(build, report, null, commit, DateTimeOffset.Now);
        }
        catch (Exception exception)
        {
            string message = exception is IOException or UnauthorizedAccessException or JsonFormatException or InvalidOperationException
                ? exception.Message
                : exception.GetType().Name + ": " + exception.Message;
            return new RunRecord(previous ?? new BuildResult(new DiagnosticBag()), null, message, commit, DateTimeOffset.Now);
        }
    }

    private JsonObject Finish(RunRecord record, string trigger)
    {
        lock (_gate)
        {
            _last = record;
        }

        JsonObject result = RunJson.Describe(record);
        result["trigger"] = trigger;
        _notify("run.finished", result.DeepClone());
        return result;
    }
    // ---- Tables ----

    public JsonObject TableModel() => _last == null ? TableView.Empty() : TableView.Model(_last.Build);

    public JsonObject Preview(string table, string? sheet)
    {
        RunRecord last = _last ?? throw new RpcException(RpcException.ToolError, "Nothing has been read yet. Run a check first.");
        return TableView.Preview(last.Build, table, sheet);
    }

    public JsonObject LocateSource(string workbook, string? sheet) =>
        SourceLocator.Result(SourceLocator.FindSourceFile(LoadConfigOrNull(), _last?.Build.WorkbookOrigins, workbook, sheet));

    public JsonObject LocateProblem(string location, string? workbook, string? sheet)
    {
        if (location is "config" or "holysheet" or "signing")
        {
            return SourceLocator.Result(ConfigPath);
        }

        (string book, string? page) = SourceLocator.SplitProblem(location, workbook, sheet);
        return LocateSource(book, page);
    }

    public JsonObject CreateKeyPair(string? profile)
    {
        string? path = null;
        JsonObject state = EditProfiles((config, local, diagnostics) => EditSettings(config, local, profile, diagnostics,
            settings => path = KeyPairWriter.CreateForConfig(settings, SigningKeys.FileNameFor(profile == null ? null : ProfileInheritance.ReferenceOf(config, local, profile).Name))));
        state["privateKeyFile"] = path;
        return state;
    }

    public JsonObject IgnoreKey(string? profile)
    {
        HolySheetConfig settings = SettingsFor(profile);
        KeyPairWriter.AddToGitignore(RequireDirectory(), Path.GetFileName(settings.Signing.PrivateKeyFile ?? KeyPairWriter.DefaultFileName));
        return State();
    }

    public JsonObject StopSigning(string? profile) =>
        EditProfiles((config, local, diagnostics) => EditSettings(config, local, profile, diagnostics, settings =>
        {
            settings.Signing.PublicKey = null;
            settings.Signing.PrivateKeyFile = null;
            settings.Signing.PrivateKeyEnv = null;
        }));

    public JsonObject Verify(string? dataDirectory, string? profile)
    {
        HolySheetConfig config = SettingsFor(profile);
        string directory = string.IsNullOrEmpty(dataDirectory) ? config.Resolve(config.Output.Data) : config.Resolve(dataDirectory);
        VerifyReport report = DataVerifier.Verify(directory, config.Signing.PublicKey, config.Output.ManifestFile);
        return new JsonObject
        {
            ["success"] = report.Success,
            ["directory"] = report.Directory,
            ["signature"] = report.Signature,
            ["tables"] = report.Tables,
            ["content"] = report.Content,
            ["problems"] = Json.Strings(report.Problems)
        };
    }

    private string RequireDirectory() => _directory ?? throw new RpcException(RpcException.NoProject, "No project folder is open.");

    private HolySheetConfig? LoadConfigOrNull()
    {
        try
        {
            return _directory != null && File.Exists(ConfigPath) ? HolySheetConfig.LoadForRun(ConfigPath) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonFormatException)
        {
            return null;
        }
    }
}
