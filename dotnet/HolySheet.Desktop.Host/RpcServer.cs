using System.Text.Json;
using System.Text.Json.Nodes;
using HolySheet.Core.Config;

namespace HolySheet.Desktop.Host;

public sealed class RpcException(int code, string message) : Exception(message)
{
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;

    public const int ToolError = 1;

    public const int Busy = 2;

    public const int NoProject = 3;

    public int Code { get; } = code;
}

public sealed class RpcServer
{
    private static readonly JsonSerializerOptions Compact = new() { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly TextReader _input;
    private readonly TextWriter _output;
    private readonly object _writeLock = new();

    public RpcServer(TextReader input, TextWriter output)
    {
        _input = input;
        _output = output;
        Project = new DesktopProject(Notify);
    }

    public DesktopProject Project { get; }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        var running = new List<Task>();
        while (await _input.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (line.Length == 0)
            {
                continue;
            }

            running.RemoveAll(task => task.IsCompleted);
            running.Add(Task.Run(() => HandleLineAsync(line), cancellationToken));
        }

        await Task.WhenAll(running).ConfigureAwait(false);
    }

    public async Task HandleLineAsync(string line)
    {
        JsonNode? id = null;
        try
        {
            JsonObject request;
            try
            {
                request = JsonNode.Parse(line) as JsonObject ?? throw new RpcException(RpcException.InvalidRequest, "A request is a JSON object.");
            }
            catch (JsonException exception)
            {
                throw new RpcException(RpcException.ParseError, "Not JSON: " + exception.Message);
            }

            id = request["id"]?.DeepClone();
            string method = request["method"]?.GetValue<string>() ?? throw new RpcException(RpcException.InvalidRequest, "The request has no method.");
            JsonObject parameters = request["params"] as JsonObject ?? new JsonObject();
            JsonNode? result = await DispatchAsync(method, parameters).ConfigureAwait(false);
            if (id != null)
            {
                Write(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result });
            }
        }
        catch (Exception exception)
        {
            (int code, string message) = Describe(exception);
            if (id != null || code == RpcException.ParseError)
            {
                Write(new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id,
                    ["error"] = new JsonObject { ["code"] = code, ["message"] = message }
                });
            }
        }
    }

    public Task<JsonNode?> DispatchAsync(string method, JsonObject parameters)
    {
        return method switch
        {
            "app.info" => Sync(DesktopProject.AppInfo()),
            "project.open" => Sync(Project.Open(Required(parameters, "path"))),
            "project.state" => Sync(Project.State()),
            "project.init" => Sync(Project.Init(Required(parameters, "dir"), Bool(parameters, "sample"), parameters["unity"]?.GetValue<bool?>())),
            "project.close" => Sync(Project.Close()),
            "profile.use" => Sync(Project.UseProfile(Optional(parameters, "name"))),
            "profile.add" => Sync(Project.AddProfile(Optional(parameters, "name"), Bool(parameters, "local"), Optional(parameters, "from"))),
            "profile.inherit" => Sync(Project.InheritProfile(Optional(parameters, "name"), Bool(parameters, "local"), parameters["parent"] as JsonObject ?? throw new RpcException(RpcException.InvalidParams, "parent must be an object."))),
            "profile.parent" => Sync(Project.SetProfileParent(Required(parameters, "name"), parameters["parent"] == null ? null : parameters["parent"] as JsonObject ?? throw new RpcException(RpcException.InvalidParams, "parent must be an object or null."))),
            "profile.override" => Sync(Project.SetProfileOverride(Required(parameters, "name"), Required(parameters, "path"), Bool(parameters, "enabled"))),
            "profile.rename" => Sync(Project.RenameProfile(Required(parameters, "name"), Required(parameters, "to"))),
            "profile.remove" => Sync(Project.RemoveProfile(Required(parameters, "name"))),
            "profile.save" => Sync(Project.SaveProfile(Optional(parameters, "name"), parameters["config"] as JsonObject ?? throw new RpcException(RpcException.InvalidParams, "'config' must be an object."))),
            "run" => Wrap(Project.RunAsync(Bool(parameters, "commit"), Bool(parameters, "offline"), Strings(parameters, "only"), "user", Bool(parameters, "refreshGoogle"))),
            "source.localCopy" => Wrap(Project.RunAsync(false, false, [], "user", copy: (Required(parameters, "workbook"),
                Required(parameters, "sheet"), parameters["useLocal"]?.GetValue<bool>() ?? throw new RpcException(RpcException.InvalidParams, "Specify useLocal.")))),
            "tables.model" => Sync(Project.TableModel()),
            "tables.preview" => Sync(Project.Preview(Required(parameters, "table"), Optional(parameters, "sheet"))),
            "source.locate" => Sync(Project.LocateSource(Required(parameters, "workbook"), Optional(parameters, "sheet"))),
            "problem.locate" => Sync(Project.LocateProblem(Required(parameters, "location"), Optional(parameters, "workbook"), Optional(parameters, "sheet"))),
            "path.toProject" => Sync(Project.ToProjectPath(Required(parameters, "path"))),
            "googleOAuth.import" => Sync(Project.ImportGoogleClient(Optional(parameters, "json"), Optional(parameters, "path"), Optional(parameters, "clientId"))),
            "googleOAuth.status" => Sync(Project.GoogleAccountStatus(OAuthSettings(parameters))),
            "googleOAuth.signIn" => Wrap(Project.SignInGoogleAsync(OAuthSettings(parameters))),
            "googleOAuth.cancel" => Sync(Project.CancelGoogleSignIn()),
            "googleOAuth.signOut" => Wrap(Project.SignOutGoogleAsync(OAuthSettings(parameters))),
            "signing.createKeyPair" => Sync(Project.CreateKeyPair(Optional(parameters, "profile"))),
            "signing.ignoreKey" => Sync(Project.IgnoreKey(Optional(parameters, "profile"))),
            "signing.stop" => Sync(Project.StopSigning(Optional(parameters, "profile"))),
            "signing.verify" => Sync(Project.Verify(Optional(parameters, "dataDir"), Optional(parameters, "profile"))),
            _ => throw new RpcException(RpcException.MethodNotFound, $"Unknown method '{method}'.")
        };

        static Task<JsonNode?> Sync(JsonNode? node) => Task.FromResult(node);

        static async Task<JsonNode?> Wrap(Task<JsonObject> task) => await task.ConfigureAwait(false);
    }

    private void Notify(string method, JsonNode? parameters)
    {
        Write(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });
    }

    private void Write(JsonObject message)
    {
        string text = message.ToJsonString(Compact);
        lock (_writeLock)
        {
            _output.WriteLine(text);
            _output.Flush();
        }
    }

    private static (int Code, string Message) Describe(Exception exception)
    {
        return exception switch
        {
            RpcException rpc => (rpc.Code, rpc.Message),
            IOException or UnauthorizedAccessException or JsonFormatException or FormatException => (RpcException.ToolError, exception.Message),
            InvalidOperationException or JsonException => (RpcException.InvalidParams, exception.Message),
            _ => (RpcException.InternalError, exception.GetType().Name + ": " + exception.Message)
        };
    }

    private static string Required(JsonObject parameters, string name) =>
        Optional(parameters, name) ?? throw new RpcException(RpcException.InvalidParams, $"'{name}' is required.");

    private static JsonObject OAuthSettings(JsonObject parameters) => parameters["auth"] as JsonObject
        ?? throw new RpcException(RpcException.InvalidParams, "'auth' must be an object.");

    private static string? Optional(JsonObject parameters, string name) =>
        parameters[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static bool Bool(JsonObject parameters, string name) =>
        parameters[name] is JsonValue value && value.TryGetValue(out bool flag) && flag;

    private static IReadOnlyList<string> Strings(JsonObject parameters, string name) =>
        parameters[name] is JsonArray array ? array.Select(item => item?.GetValue<string>() ?? "").Where(text => text.Length > 0).ToList() : [];
}
