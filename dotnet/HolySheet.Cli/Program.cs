using System.Net.Http;
using System.Runtime.InteropServices;
using HolySheet.Core;
using HolySheet.Core.Config;
using HolySheet.Core.Csv;
using HolySheet.Core.Output;
using HolySheet.Core.Schema;
using HolySheet.Core.Sources;
using HolySheet.Tooling;

namespace HolySheet.Cli;

public static class Program
{
    public const int ExitSuccess = 0;
    public const int ExitFailed = 1;
    public const int ExitUsage = 2;
    public const int ExitError = 3;

    public static HttpMessageHandler? GoogleHandler { get; set; }

    public static GoogleEndpoints? GoogleEndpoints { get; set; }

    public static async Task<int> Main(string[] args)
    {
        _ = typeof(HolySheet.Csv.SepCsvParser);

        if (!Arguments.TryParse(args, out Arguments? arguments, out string error))
        {
            Console.Error.WriteLine("error: " + error);
            Console.Error.WriteLine("Run 'holysheet help' for usage.");
            return ExitUsage;
        }

        var console = new Output(arguments!.Json);
        try
        {
            return arguments.Command switch
            {
                "help" or "" => Help(),
                "version" => Version(),
                "info" => Commands.Info(arguments, console),
                "init" => Commands.Init(arguments, console),
                "build" => await Commands.BuildAsync(arguments, console, commit: true).ConfigureAwait(false),
                "check" => await Commands.BuildAsync(arguments, console, commit: false).ConfigureAwait(false),
                "watch" => await Commands.WatchAsync(arguments, console).ConfigureAwait(false),
                "diff" => Commands.Diff(arguments, console),
                "verify" => Commands.Verify(arguments, console),
                "keygen" => Commands.Keygen(arguments, console),
                "profile" => Commands.Profile(arguments, console),
                "push" => await Commands.PushAsync(arguments, console).ConfigureAwait(false),
                _ => Unknown(arguments.Command)
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonFormatException or FormatException)
        {
            console.Error(exception.Message);
            return ExitError;
        }
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"error: unknown command '{command}'.");
        Console.Error.WriteLine("Run 'holysheet help' for usage.");
        return ExitUsage;
    }

    private static int Version()
    {
        Console.WriteLine(TableBuild.ToolName);
        return ExitSuccess;
    }

    private static int Help()
    {
        Console.WriteLine("""
            holysheet - build game tables from xlsx, CSV and Google Sheets into C# code and binary data

            Usage: holysheet <command> [options]

            Commands:
              init                 Create a holysheet.json config (and a sample sheet with --sample)
              build                Read the sources and write generated code and data
              check                Read and validate only; write nothing
              watch                Build, then build again whenever a source changes
              diff <old> <new>     Show what changed between two manifests (files or data folders)
              verify <dataDir>     Check a data folder against its manifest: hashes and signature
              keygen               Create a signing key pair
              profile [use|add|remove]  List the profiles, or choose, add or remove a local one
              push                 Send the snapshot CSV files back into the Google sheets they came from
              info                 Show the runtime and the CSV backends available
              version              Print the tool version

            Options:
              -c, --config <path>  Config file (default: ./holysheet.json)
              --json               Machine-readable output on stdout
              --offline            Do not contact Google; use the saved CSV snapshot           (build, check, watch)
              --discard-local      Let Google's content replace snapshot edits that were not pushed  (build, check, watch)
              --label <text>       Text written to the manifest as the build line              (build, watch)
              --csv <backend>      CSV parser: builtin (default) or sep                        (build, check, watch)
              --sequential         Convert and encode tables on one thread                     (build, check, watch)
              --timings            Print how long each phase took                              (build, check, watch)
              --only <names>       Read only these again, the rest from the last build:        (build, check)
                                   "Item.xlsx" (a workbook) or "Item.xlsx/Item.Rare" (a sheet);
                                   comma separated or repeated
              --interval <sec>     How often to re-read Google sources while watching (30)     (watch)
              --dir <path>         Where to create the config (default: current folder)        (init)
              --sample             Also create a sample workbook as CSV                        (init)
              --unity              Use output paths suited to a Unity project                  (init)
              --force              Replace existing init files or the requested signing key    (init, keygen)
                                   With push: the snapshot wins every conflict                 (push)
              --dry-run            Show what would be pushed and write nothing                 (push)
              --out <path>         Private key file to write (default: holysheet.private.key)  (keygen)
              --write-config       Store the public key in the config                          (keygen)
              --public-key <key>   Verify the signature with this key instead of the config's  (verify)
              --profile <name>     Read this profile's sources instead of the selected ones    (build, check, watch, push, profile)
              --none               Read the top-level sources even when a profile is set       (profile use)
              --folder <id|url>    Drive folder the new profile reads                          (profile add)
              --spreadsheet <id|url>  Spreadsheet the new profile reads                        (profile add)

            Exit codes: 0 success, 1 sheet errors or failed verification, 2 bad command line, 3 tool failure
            """);
        return ExitSuccess;
    }
}

public sealed class Arguments
{
    private static readonly HashSet<string> Flags = new(StringComparer.Ordinal) { "--json", "--offline", "--sequential", "--sample", "--unity", "--write-config", "--force", "--timings", "--none", "--dry-run", "--discard-local" };

    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal) { "--config", "--label", "--csv", "--interval", "--dir", "--out", "--public-key", "--profile", "--folder", "--spreadsheet" };

    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly List<string> _only = [];

    public IReadOnlyList<string> Only => _only;
    private readonly HashSet<string> _flags = new(StringComparer.Ordinal);

    public string Command { get; private set; } = "";

    public List<string> Positional { get; } = [];

    public bool Json => Has("--json");

    public bool Has(string flag) => _flags.Contains(flag);

    public string? Get(string option) => _values.TryGetValue(option, out string? value) ? value : null;

    public string ConfigPath => Path.GetFullPath(Get("--config") ?? HolySheetConfig.DefaultFileName);

    public static bool TryParse(string[] args, out Arguments? arguments, out string error)
    {
        arguments = new Arguments();
        error = "";
        for (int index = 0; index < args.Length; index++)
        {
            string arg = args[index] switch
            {
                "-c" => "--config",
                "-h" or "--help" => "help",
                "--version" => "version",
                _ => args[index]
            };

            if (arg == "--only")
            {
                if (index + 1 >= args.Length)
                {
                    error = "option '--only' needs a value.";
                    return false;
                }

                arguments._only.Add(args[++index]);
            }
            else if (Flags.Contains(arg))
            {
                arguments._flags.Add(arg);
            }
            else if (ValueOptions.Contains(arg))
            {
                if (index + 1 >= args.Length)
                {
                    error = $"option '{arg}' needs a value.";
                    return false;
                }

                arguments._values[arg] = args[++index];
            }
            else if (arg.StartsWith('-') && arg.Length > 1)
            {
                error = $"unknown option '{arg}'.";
                return false;
            }
            else if (arguments.Command.Length == 0)
            {
                arguments.Command = arg;
            }
            else
            {
                arguments.Positional.Add(arg);
            }
        }

        return true;
    }
}

public sealed class Output(bool json)
{
    private static readonly bool UseColor = !Console.IsOutputRedirected && Environment.GetEnvironmentVariable("NO_COLOR") == null;

    public bool Json { get; } = json;

    public void Info(string message)
    {
        if (!Json)
        {
            Console.WriteLine(message);
        }
    }

    public void Success(string message)
    {
        if (!Json)
        {
            WriteColored(message, ConsoleColor.Green);
        }
    }

    public void Error(string message)
    {
        if (Json)
        {
            Console.WriteLine(JsonValue.Object().Set("success", false).Set("error", message).ToValue().ToJson());
        }
        else
        {
            Console.Error.WriteLine("error: " + message);
        }
    }

    public void Diagnostics(IReadOnlyList<Diagnostic> diagnostics)
    {
        if (Json)
        {
            return;
        }

        foreach (Diagnostic diagnostic in diagnostics)
        {
            bool isError = diagnostic.Severity == Severity.Error;
            WriteColored((isError ? "error" : "warning") + ": " + diagnostic.Location, isError ? ConsoleColor.Red : ConsoleColor.Yellow);
            Console.WriteLine("  " + diagnostic.Message);
            if (diagnostic.Hint.Length > 0)
            {
                Console.WriteLine("  fix: " + diagnostic.Hint);
            }
        }
    }

    public void Document(JsonObject document)
    {
        if (Json)
        {
            Console.WriteLine(document.ToValue().ToJson());
        }
    }

    private static void WriteColored(string message, ConsoleColor color)
    {
        if (UseColor)
        {
            Console.ForegroundColor = color;
            Console.WriteLine(message);
            Console.ResetColor();
        }
        else
        {
            Console.WriteLine(message);
        }
    }

    public static JsonValue ToJson(Diagnostic diagnostic)
    {
        JsonObject item = JsonValue.Object()
            .Set("severity", diagnostic.Severity == Severity.Error ? "error" : "warning")
            .Set("location", diagnostic.Location)
            .Set("message", diagnostic.Message)
            .Set("hint", diagnostic.Hint);
        if (diagnostic.Origin is { } origin)
        {
            item.Set("workbook", origin.Workbook).Set("sheet", origin.Sheet).Set("cell", origin.A1).Set("row", origin.Row).Set("column", origin.Column);
        }

        return item.ToValue();
    }
}

internal static class Commands
{
    public static int Info(Arguments arguments, Output console)
    {
        ICsvParser? fast = CsvBackends.Fast;
        string backends = fast != null ? $"builtin (default), {fast.Name}" : $"builtin (sep unavailable: {CsvBackends.FastUnavailableReason})";
        if (console.Json)
        {
            console.Document(JsonValue.Object()
                .Set("tool", TableBuild.ToolName)
                .Set("runtime", RuntimeInformation.FrameworkDescription)
                .Set("csvBackends", JsonValue.Array(fast != null ? ["builtin", fast.Name] : ["builtin"]))
                .Set("csvDefault", CsvBackends.Resolve(CsvBackends.Auto).Name)
                .Set("serializers", JsonValue.Array(HolySheet.Core.Codecs.TableCodecs.All.Select(codec => codec.Name))));
            return Program.ExitSuccess;
        }

        console.Info($"tool         {TableBuild.ToolName}");
        console.Info($"runtime      {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.RuntimeIdentifier})");
        console.Info($"csv          {backends}");
        console.Info($"serializers  {string.Join(", ", HolySheet.Core.Codecs.TableCodecs.All.Select(codec => codec.Name))}");
        console.Info($"config       {arguments.ConfigPath}{(File.Exists(arguments.ConfigPath) ? "" : " (not found)")}");
        return Program.ExitSuccess;
    }

    public static int Init(Arguments arguments, Output console)
    {
        string directory = Path.GetFullPath(arguments.Get("--dir") ?? ".");
        bool sample = arguments.Has("--sample");
        string path = ProjectInit.Create(directory, sample, unity: arguments.Has("--unity") ? true : null, force: arguments.Has("--force"));
        console.Info($"created {path}");
        if (sample)
        {
            foreach (var file in ProjectInit.SampleFiles)
            {
                console.Info($"created {Path.Combine(directory, "Sheets", file.Name)}");
            }
        }

        console.Info(sample ? "Run 'holysheet build' to generate code and data." : "Put .xlsx files in the Sheets folder, then run 'holysheet build'.");
        console.Document(JsonValue.Object().Set("success", true).Set("config", path));
        return Program.ExitSuccess;
    }

    private static HolySheetConfig LoadConfig(Arguments arguments)
    {
        HolySheetConfig config = HolySheetConfig.LoadForRun(arguments.ConfigPath, arguments.Get("--profile"));
        if (arguments.Get("--label") is { } label)
        {
            config.BuildLabel = label;
        }

        if (arguments.Get("--csv") is { } csv)
        {
            config.CsvBackend = csv;
        }

        if (arguments.Has("--sequential"))
        {
            config.Parallel = false;
        }

        return config;
    }

    public static async Task<int> BuildAsync(Arguments arguments, Output console, bool commit)
    {
        HolySheetConfig config = LoadConfig(arguments);
        return await BuildOnceAsync(config, arguments, console, commit, CancellationToken.None).ConfigureAwait(false);
    }

    private static async Task<int> BuildOnceAsync(HolySheetConfig config, Arguments arguments, Output console, bool commit, CancellationToken cancellationToken)
    {
        SheetSelection? only = arguments.Only.Count > 0 ? SheetSelection.Parse(arguments.Only) : null;
        PrintProfile(config, console);

        using var validators = new ValidatorAssemblies();
        BuildResult result = await TableBuild.RunAsync(config, new TableBuildOptions { LoadValidatorAssembly = validators.Load, Offline = arguments.Has("--offline"), Only = only, DiscardLocal = arguments.Has("--discard-local"), HttpHandler = Program.GoogleHandler, GoogleEndpoints = Program.GoogleEndpoints }, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<Diagnostic> diagnostics = result.Diagnostics.Items;
        console.Diagnostics(diagnostics);

        CommitReport? report = null;
        if (result.Success && commit)
        {
            report = TableBuild.Commit(config, result);
        }

        if (console.Json)
        {
            JsonObject document = JsonValue.Object()
                .Set("success", result.Success)
                .Set("csvBackend", result.CsvBackend)
                .Set("errors", result.Diagnostics.ErrorCount)
                .Set("warnings", result.Diagnostics.WarningCount)
                .Set("readMs", (long)result.ReadTime.TotalMilliseconds)
                .Set("buildMs", (long)result.BuildTime.TotalMilliseconds)
                .Set("phases", JsonValue.Array(result.Phases.Select(phase => JsonValue.Object().Set("name", phase.Key).Set("ms", (long)phase.Value.TotalMilliseconds).ToValue())))
                .Set("diagnostics", JsonValue.Array(diagnostics.Select(Output.ToJson)))
                .Set("tables", JsonValue.Array(result.Tables.Select(table => JsonValue.Object().Set("name", table.Schema.Name).Set("rows", table.Rows.Count).Set("columns", table.Schema.Columns.Count).ToValue())))
                .Set("enums", JsonValue.Array(result.Enums.Select(definition => definition.Name)));
            if (config.ActiveProfile != null)
            {
                document.Set("profile", config.ActiveProfile);
            }

            if (result.Only != null)
            {
                document.Set("refreshed", JsonValue.Array(result.RefreshedSheets));
            }
            if (result.Output != null)
            {
                document.Set("schema", result.Output.SchemaHash).Set("content", result.Output.ContentHash);
            }

            if (report != null)
            {
                document.Set("written", JsonValue.Array(report.Written)).Set("deleted", JsonValue.Array(report.Deleted)).Set("unchanged", report.Unchanged);
            }

            console.Document(document);
        }

        if (result.Only != null && !console.Json)
        {
            console.Info($"  partial  read again: {(result.RefreshedSheets.Count == 0 ? "nothing" : string.Join(", ", result.RefreshedSheets))}; other sheets from the last build");
        }

        if (arguments.Has("--timings"))
        {
            console.Info("  phases  " + string.Join(", ", result.Phases.Select(phase => $"{phase.Key} {phase.Value.TotalMilliseconds:F0} ms")));
        }

        string summary = $"{result.Tables.Count} tables, {result.RowCount} rows, {result.Enums.Count} enums";
        string timing = $"read {result.ReadTime.TotalMilliseconds:F0} ms, build {result.BuildTime.TotalMilliseconds:F0} ms, csv {result.CsvBackend}";
        if (!result.Success)
        {
            console.Info($"failed: {result.Diagnostics.ErrorCount} errors, {result.Diagnostics.WarningCount} warnings. Nothing was written.");
            return Program.ExitFailed;
        }

        if (report == null)
        {
            console.Success($"ok: {summary}, {result.Diagnostics.WarningCount} warnings ({timing}). check writes nothing.");
            return Program.ExitSuccess;
        }

        foreach (string file in report.Written)
        {
            console.Info("  wrote   " + file);
        }

        foreach (string file in report.Deleted)
        {
            console.Info("  deleted " + file);
        }

        console.Success(report.HasChanges
            ? $"built: {summary}; {report.Written.Count} files written, {report.Deleted.Count} deleted, {report.Unchanged} unchanged ({timing})"
            : $"up to date: {summary}; nothing changed ({timing})");
        return Program.ExitSuccess;
    }

    private static void PrintProfile(HolySheetConfig config, Output console)
    {
        if (config.ActiveProfile != null)
        {
            console.Info($"profile: {config.ActiveProfile} ({(config.ActiveProfileIsLocal ? "local" : "config")})");
        }
    }

    public static async Task<int> PushAsync(Arguments arguments, Output console)
    {
        HolySheetConfig config = LoadConfig(arguments);
        PrintProfile(config, console);
        bool dryRun = arguments.Has("--dry-run");
        PushResult result = await GooglePush.RunAsync(config, new PushOptions { DryRun = dryRun, Force = arguments.Has("--force"), HttpHandler = Program.GoogleHandler, GoogleEndpoints = Program.GoogleEndpoints }, CancellationToken.None).ConfigureAwait(false);
        console.Diagnostics(result.Diagnostics.Items);

        int pushed = result.Tabs.Count(tab => tab.Status == PushTabStatus.Pushed);
        int created = result.Tabs.Count(tab => tab.Created);
        int pulled = result.Tabs.Count(tab => tab.Status == PushTabStatus.RemoteAhead);
        int conflicts = result.Tabs.Count(tab => tab.Status == PushTabStatus.Conflict);
        int inSync = result.Tabs.Count(tab => tab.Status == PushTabStatus.InSync);
        int cells = result.Tabs.Sum(tab => tab.CellsWritten);
        if (console.Json)
        {
            JsonObject document = JsonValue.Object()
                .Set("success", result.Success)
                .Set("dryRun", dryRun)
                .Set("errors", result.Diagnostics.ErrorCount)
                .Set("warnings", result.Diagnostics.WarningCount)
                .Set("cellsWritten", cells)
                .Set("diagnostics", JsonValue.Array(result.Diagnostics.Items.Select(Output.ToJson)))
                .Set("tabs", JsonValue.Array(result.Tabs.Select(tab => JsonValue.Object()
                    .Set("workbook", tab.Workbook).Set("tab", tab.Tab).Set("link", tab.Link).Set("status", PushStatusWord(tab))
                    .Set("cellsWritten", tab.CellsWritten).Set("created", tab.Created).Set("note", tab.Note).ToValue())));
            if (config.ActiveProfile != null)
            {
                document.Set("profile", config.ActiveProfile);
            }

            console.Document(document);
        }
        else
        {
            foreach (PushedTab tab in result.Tabs.Where(tab => tab.Status != PushTabStatus.InSync))
            {
                string name = tab.Tab.Length == 0 ? tab.Workbook : $"{tab.Workbook} / {tab.Tab}";
                string detail = tab.Status == PushTabStatus.Pushed ? $"  {tab.CellsWritten} cell(s)" : "";
                string note = tab.Note.Length == 0 ? "" : $"  ({tab.Note})";
                console.Info($"  {PushStatusWord(tab),-9} {name}{detail}{note}");
            }
        }

        if (!result.Success)
        {
            console.Info($"failed: {result.Diagnostics.ErrorCount} errors, {conflicts} conflicts.{(!dryRun && cells > 0 ? " Tabs listed as pushed or created were written before the failure." : " Nothing was written to Google.")}");
            return Program.ExitFailed;
        }

        string verb = dryRun ? "dry run: would push" : "pushed";
        console.Success($"{verb} {cells} cells to {pushed} tabs ({created} new), {pulled} updated from Google, {inSync} in sync, {result.Diagnostics.WarningCount} warnings.{(dryRun ? " Nothing was written." : "")}");
        return Program.ExitSuccess;
    }

    private static string PushStatusWord(PushedTab tab) => tab.Status switch
    {
        PushTabStatus.Pushed => tab.Created ? "created" : "pushed",
        PushTabStatus.RemoteAhead => "pulled",
        PushTabStatus.Conflict => "conflict",
        PushTabStatus.Skipped => "skipped",
        _ => "in sync"
    };

    public static async Task<int> WatchAsync(Arguments arguments, Output console)
    {
        HolySheetConfig config = LoadConfig(arguments);
        int interval = int.TryParse(arguments.Get("--interval"), out int seconds) && seconds > 0 ? seconds : 30;
        bool hasRemote = config.Sources.Any(source => source.IsRemote) && !arguments.Has("--offline");
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, args) =>
        {
            args.Cancel = true;
            stop.Cancel();
        };

        using var changed = new SemaphoreSlim(0);
        IEnumerable<string> paths = config.Sources.Where(source => source.Path != null).Select(source => config.Resolve(source.Path!))
            .Concat(arguments.Has("--offline") ? config.Sources.Where(source => source.Snapshot != null).Select(source => config.Resolve(source.Snapshot!)) : []);
        using var watcher = new SourceWatcher(paths, TimeSpan.FromMilliseconds(300), () =>
        {
            if (changed.CurrentCount == 0)
            {
                changed.Release();
            }
        });

        await BuildOnceAsync(config, arguments, console, commit: true, stop.Token).ConfigureAwait(false);
        console.Info($"watching {watcher.WatchedCount} folder(s){(hasRemote ? $", re-reading Google every {interval} s" : "")}. Press Ctrl+C to stop.");
        while (!stop.IsCancellationRequested)
        {
            try
            {
                // Local sources wake this up through the watcher. Remote ones have no change notification, so they are polled.
                bool signalled = await changed.WaitAsync(hasRemote ? TimeSpan.FromSeconds(interval) : Timeout.InfiniteTimeSpan, stop.Token).ConfigureAwait(false);
                if (signalled)
                {
                    console.Info($"[{DateTime.Now:HH:mm:ss}] change detected");
                }

                config = LoadConfig(arguments);
                await BuildOnceAsync(config, arguments, console, commit: true, stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception exception) when (exception is IOException or JsonFormatException)
            {
                console.Error(exception.Message);
            }
        }

        return Program.ExitSuccess;
    }

    public static int Profile(Arguments arguments, Output console)
    {
        HolySheetConfig config = HolySheetConfig.Load(arguments.ConfigPath);
        LocalProfiles local = LocalProfiles.Load(config.BaseDirectory);
        string action = arguments.Positional.Count > 0 ? arguments.Positional[0] : "";
        string? name = arguments.Positional.Count > 1 ? arguments.Positional[1] : null;
        switch (action)
        {
            case "":
                return ListProfiles(arguments, console, config, local);
            case "use":
                return UseProfile(arguments, console, config, local, name);
            case "add":
                return AddProfile(arguments, console, config, local, name);
            case "remove":
                return RemoveProfile(console, config, local, name);
            default:
                Console.Error.WriteLine($"error: unknown profile command '{action}'. Use: profile, profile use, profile add, profile remove.");
                return Program.ExitUsage;
        }
    }

    private static int ListProfiles(Arguments arguments, Output console, HolySheetConfig config, LocalProfiles local)
    {
        var diagnostics = new DiagnosticBag();
        ProfileChoice choice = ProfileSelection.Choose(config, local, arguments.Get("--profile"), diagnostics);
        string reason = choice.SelectedBy switch
        {
            ProfileSelectedBy.Flag => "--profile",
            ProfileSelectedBy.Environment => ProfileSelection.EnvironmentVariable,
            ProfileSelectedBy.LocalFile => "local file",
            ProfileSelectedBy.ConfigDefault => "config default",
            _ => ""
        };
        IReadOnlyList<string> names = ProfileSelection.Names(config, local);
        if (console.Json)
        {
            JsonObject document = JsonValue.Object().Set("success", !diagnostics.HasErrors).Set("active", choice.Name).Set("selectedBy", reason)
                .Set("profiles", JsonValue.Array(names.Select(item => JsonValue.Object().Set("name", item).Set("source", local.Profiles.ContainsKey(item) ? "local" : "config").Set("active", item == choice.Name).ToValue())));
            console.Document(document);
            return diagnostics.HasErrors ? Program.ExitFailed : Program.ExitSuccess;
        }

        console.Diagnostics(diagnostics.Items);
        foreach (string item in names)
        {
            string source = local.Profiles.ContainsKey(item) ? "local" : "config";
            console.Info($"{(item == choice.Name ? "*" : " ")} {item}  ({source}){(item == choice.Name ? $"  selected by {reason}" : "")}");
        }

        if (choice.Name == null && !diagnostics.HasErrors)
        {
            console.Info(names.Count == 0 ? "No profile is defined. Builds read the top-level sources." : "No profile is active. Builds read the top-level sources.");
        }

        return diagnostics.HasErrors ? Program.ExitFailed : Program.ExitSuccess;
    }

    private static int UseProfile(Arguments arguments, Output console, HolySheetConfig config, LocalProfiles local, string? name)
    {
        if (arguments.Has("--none") == (name != null))
        {
            Console.Error.WriteLine("error: profile use needs a name or --none: holysheet profile use <name>");
            return Program.ExitUsage;
        }

        if (name != null && !ProfileSelection.Names(config, local).Contains(name))
        {
            var diagnostics = new DiagnosticBag();
            ProfileSelection.Choose(config, local, name, null, diagnostics);
            console.Error(diagnostics.Items[0].Message);
            return Program.ExitError;
        }

        local.Selected = name ?? "";
        local.Save(config.BaseDirectory);
        console.Document(JsonValue.Object().Set("success", true).Set("profile", name));
        console.Info(name == null ? "builds read the top-level sources" : $"builds read the profile '{name}'");
        return Program.ExitSuccess;
    }

    private static int AddProfile(Arguments arguments, Output console, HolySheetConfig config, LocalProfiles local, string? name)
    {
        string? folder = arguments.Get("--folder");
        string? spreadsheet = arguments.Get("--spreadsheet");
        if (name == null || (folder == null) == (spreadsheet == null))
        {
            Console.Error.WriteLine("error: profile add needs a name and one of --folder or --spreadsheet: holysheet profile add <name> --folder <id or url>");
            return Program.ExitUsage;
        }

        if (!ProfileSelection.IsValidName(name))
        {
            console.Error($"The profile name '{name}' is not valid. {ProfileSelection.NameRule}");
            return Program.ExitError;
        }

        if (local.Profiles.ContainsKey(name) || config.Profiles.ContainsKey(name))
        {
            console.Error($"The profile '{name}' already exists. Remove it first, or pick another name.");
            return Program.ExitError;
        }

        var diagnostics = new DiagnosticBag();
        HolySheetConfig active = config.ForRun(arguments.Get("--profile"), diagnostics);
        if (diagnostics.HasErrors)
        {
            console.Error(diagnostics.Items[0].Message);
            return Program.ExitError;
        }

        SourceType type = folder != null ? SourceType.GoogleFolder : SourceType.Google;
        string kind = folder != null ? "googleFolder" : "google";
        List<SourceConfig> sources = active.Sources.Select(source => source.Clone()).ToList();
        List<SourceConfig> matching = sources.Where(source => source.Type == type).ToList();
        if (matching.Count != 1)
        {
            console.Error(matching.Count == 0
                ? $"The active sources have no {kind} source whose id could be replaced."
                : $"The active sources have {matching.Count} {kind} sources, so it is unclear which id to replace. Add the profile by editing holysheet.json.");
            return Program.ExitError;
        }

        string id = SourceConfig.ExtractGoogleId(folder ?? spreadsheet!);
        if (folder != null)
        {
            matching[0].FolderId = id;
        }
        else
        {
            matching[0].SpreadsheetId = id;
        }

        var profile = new ProfileConfig();
        profile.Sources.AddRange(sources);
        local.Profiles[name] = profile;
        local.Save(config.BaseDirectory);
        console.Document(JsonValue.Object().Set("success", true).Set("profile", name).Set("id", id));
        console.Info($"added the local profile '{name}' ({kind} {id}). Run 'holysheet profile use {name}' to build from it.");
        return Program.ExitSuccess;
    }

    private static int RemoveProfile(Output console, HolySheetConfig config, LocalProfiles local, string? name)
    {
        if (name == null)
        {
            Console.Error.WriteLine("error: profile remove needs a name: holysheet profile remove <name>");
            return Program.ExitUsage;
        }

        if (!local.Profiles.Remove(name))
        {
            console.Error(config.Profiles.ContainsKey(name)
                ? $"The profile '{name}' is defined in holysheet.json, not locally. Edit that file to remove it."
                : $"The profile '{name}' does not exist. {(local.Profiles.Count == 0 ? "No local profile is defined." : "Local profiles: " + string.Join(", ", local.Profiles.Keys) + ".")}");
            return Program.ExitError;
        }

        if (local.Selected == name)
        {
            local.Selected = null;
        }

        local.Save(config.BaseDirectory);
        console.Document(JsonValue.Object().Set("success", true).Set("profile", name));
        console.Info($"removed the local profile '{name}'");
        return Program.ExitSuccess;
    }

    private static TableManifest ReadManifest(string path)
    {
        string file = Directory.Exists(path) ? Path.Combine(path, TableManifest.DefaultFileName) : path;
        if (!File.Exists(file))
        {
            throw new IOException($"There is no manifest at '{file}'.");
        }

        try
        {
            return TableManifest.Parse(File.ReadAllText(file));
        }
        catch (TableLoadException exception)
        {
            throw new IOException($"{file}: {exception.Message}");
        }
    }

    public static int Diff(Arguments arguments, Output console)
    {
        if (arguments.Positional.Count != 2)
        {
            Console.Error.WriteLine("error: diff needs two manifests: holysheet diff <old> <new>");
            return Program.ExitUsage;
        }

        TableManifest older = ReadManifest(arguments.Positional[0]);
        TableManifest newer = ReadManifest(arguments.Positional[1]);
        TableManifestDiff diff = TableManifest.Diff(older, newer);
        long downloadBytes = diff.Added.Concat(diff.Changed).Sum(name => newer.FindTable(name)!.Bytes);
        if (console.Json)
        {
            console.Document(JsonValue.Object()
                .Set("hasChanges", diff.HasChanges)
                .Set("requiresNewCode", diff.RequiresNewCode)
                .Set("from", JsonValue.Object().Set("content", older.Content).Set("schema", older.Schema))
                .Set("to", JsonValue.Object().Set("content", newer.Content).Set("schema", newer.Schema))
                .Set("added", JsonValue.Array(diff.Added))
                .Set("changed", JsonValue.Array(diff.Changed))
                .Set("schemaChanged", JsonValue.Array(diff.SchemaChanged))
                .Set("removed", JsonValue.Array(diff.Removed))
                .Set("unchanged", JsonValue.Array(diff.Unchanged))
                .Set("download", JsonValue.Array(diff.Added.Concat(diff.Changed).Select(name =>
                {
                    TableManifestEntry entry = newer.FindTable(name)!;
                    return JsonValue.Object().Set("table", name).Set("file", entry.File).Set("bytes", entry.Bytes).Set("hash", entry.Hash).ToValue();
                })))
                .Set("downloadBytes", downloadBytes));
            return Program.ExitSuccess;
        }

        if (!diff.HasChanges)
        {
            console.Info("no changes: both manifests describe the same data.");
            return Program.ExitSuccess;
        }

        foreach (string name in diff.Added)
        {
            console.Info($"  + {name}  ({newer.FindTable(name)!.Rows} rows, {newer.FindTable(name)!.Bytes} bytes)");
        }

        foreach (string name in diff.Changed)
        {
            TableManifestEntry before = older.FindTable(name)!;
            TableManifestEntry after = newer.FindTable(name)!;
            string layout = diff.SchemaChanged.Contains(name) ? ", layout changed" : "";
            console.Info($"  ~ {name}  (rows {before.Rows} -> {after.Rows}, bytes {before.Bytes} -> {after.Bytes}{layout})");
        }

        foreach (string name in diff.Removed)
        {
            console.Info($"  - {name}");
        }

        console.Info($"{diff.Added.Count} added, {diff.Changed.Count} changed, {diff.Removed.Count} removed, {diff.Unchanged.Count} unchanged; {downloadBytes} bytes to fetch.");
        console.Info(diff.RequiresNewCode
            ? "The layout changed: clients need the new generated code, not only the new data."
            : "The layout is the same: clients can load the new data with the code they have.");
        return Program.ExitSuccess;
    }

    public static int Verify(Arguments arguments, Output console)
    {
        if (arguments.Positional.Count != 1)
        {
            Console.Error.WriteLine("error: verify needs a data folder: holysheet verify <dataDir>");
            return Program.ExitUsage;
        }

        string directory = Path.GetFullPath(arguments.Positional[0]);
        string? publicKey = arguments.Get("--public-key");
        string manifestName = TableManifest.DefaultFileName;
        if (File.Exists(arguments.ConfigPath))
        {
            HolySheetConfig config = HolySheetConfig.Load(arguments.ConfigPath);
            publicKey ??= config.Signing.PublicKey;
            manifestName = config.Output.ManifestFile;
        }

        var problems = new List<string>();
        TableManifest? manifest = null;
        try
        {
            manifest = TableManifest.Parse(File.ReadAllText(Path.Combine(directory, manifestName)));
        }
        catch (Exception exception) when (exception is TableLoadException or IOException)
        {
            problems.Add("manifest: " + exception.Message);
        }

        string signature = "not checked (no public key given)";
        if (manifest != null)
        {
            if (publicKey != null)
            {
                bool valid = manifest.IsSigned && TableSignature.Verify(manifest, publicKey);
                signature = valid ? "valid" : manifest.IsSigned ? "INVALID" : "MISSING";
                if (!valid)
                {
                    problems.Add(manifest.IsSigned ? "signature: does not match the public key" : "signature: the manifest is not signed");
                }
            }
            else if (manifest.IsSigned)
            {
                signature = "present, not checked (no public key given)";
            }

            foreach (TableManifestEntry entry in manifest.Tables)
            {
                string path = Path.Combine(directory, entry.File);
                if (!File.Exists(path))
                {
                    problems.Add($"{entry.File}: missing");
                    continue;
                }

                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length != entry.Bytes || TableHash.Compute(bytes) != entry.Hash)
                {
                    problems.Add($"{entry.File}: does not match the manifest (modified, truncated, or from another build)");
                }
            }
        }

        if (console.Json)
        {
            console.Document(JsonValue.Object().Set("success", problems.Count == 0).Set("signature", signature)
                .Set("tables", manifest?.Tables.Count ?? 0).Set("problems", JsonValue.Array(problems)));
        }
        else
        {
            foreach (string problem in problems)
            {
                Console.WriteLine("  FAILED " + problem);
            }

            console.Info($"signature: {signature}");
            if (problems.Count == 0)
            {
                console.Success($"ok: {manifest!.Tables.Count} tables match the manifest (content {manifest.Content[..12]}…)");
            }
            else
            {
                console.Info($"failed: {problems.Count} problem(s).");
            }
        }

        return problems.Count == 0 ? Program.ExitSuccess : Program.ExitFailed;
    }

    public static int Keygen(Arguments arguments, Output console)
    {
        string path = Path.GetFullPath(arguments.Get("--out") ?? "holysheet.private.key");
        if (File.Exists(path) && !arguments.Has("--force"))
        {
            console.Error($"'{path}' already exists. Replacing a key invalidates every client built with the old one. Use --force if that is intended.");
            return Program.ExitError;
        }

        (string privateKey, string publicKey) = SigningKeys.Generate();
        File.WriteAllText(path, privateKey);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        bool written = false;
        if (arguments.Has("--write-config") && File.Exists(arguments.ConfigPath))
        {
            HolySheetConfig config = HolySheetConfig.Load(arguments.ConfigPath);
            config.Signing.PublicKey = publicKey;
            config.Signing.PrivateKeyFile ??= Path.GetRelativePath(config.BaseDirectory, path).Replace('\\', '/');
            config.Save(arguments.ConfigPath);
            written = true;
        }

        if (console.Json)
        {
            console.Document(JsonValue.Object().Set("success", true).Set("privateKeyFile", path).Set("publicKey", publicKey).Set("configUpdated", written));
            return Program.ExitSuccess;
        }

        console.Info($"private key: {path}");
        console.Info("  Keep it secret and out of version control (add it to .gitignore). In CI, put its content in a secret");
        console.Info("  and name the environment variable in signing.privateKeyEnv.");
        console.Info($"public key:  {publicKey}");
        console.Info(written
            ? $"The public key was written to {arguments.ConfigPath}. The next build signs the manifest and bakes the key into the generated code."
            : "Put the public key in the config as signing.publicKey (or run again with --write-config).");
        return Program.ExitSuccess;
    }
}
