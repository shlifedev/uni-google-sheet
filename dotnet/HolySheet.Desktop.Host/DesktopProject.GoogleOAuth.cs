using System.Text.Json.Nodes;
using HolySheet.Core.Config;
using HolySheet.Core.Sources;

namespace HolySheet.Desktop.Host;

public sealed partial class DesktopProject
{
    private readonly GoogleOAuth _googleOAuth;
    private CancellationTokenSource? _googleSignIn;

    public JsonObject ImportGoogleClient(string? json, string? path, string? clientId = null)
    {
        string directory = RequireDirectory();
        if ((json != null ? 1 : 0) + (path != null ? 1 : 0) + (clientId != null ? 1 : 0) != 1)
            throw new RpcException(RpcException.InvalidParams, "Supply exactly one of clientId, json or path.");
        GoogleOAuthClient client = clientId != null ? GoogleOAuthClient.FromClientId(clientId)
            : path != null ? _googleOAuth.ImportFile(path, directory) : _googleOAuth.ImportClient(json!);
        return new JsonObject { ["client"] = JsonNode.Parse(client.ToJson()) };
    }

    public JsonObject GoogleAccountStatus(JsonObject auth) => GoogleStatus(_googleOAuth.Status(ParseGoogleAuth(auth), RequireDirectory()));

    public async Task<JsonObject> SignInGoogleAsync(JsonObject auth)
    {
        GoogleAuthConfig settings = ParseGoogleAuth(auth);
        string directory;
        CancellationTokenSource cancellation;
        lock (_gate)
        {
            directory = RequireDirectory();
            if (_googleSignIn != null) throw new RpcException(RpcException.Busy, "A Google sign-in is already running.");
            cancellation = new CancellationTokenSource();
            _googleSignIn = cancellation;
        }

        try
        {
            return GoogleStatus(await _googleOAuth.SignInAsync(settings, directory, GoogleOAuth.OpenBrowser, cancellation.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            throw new RpcException(RpcException.ToolError, "Google sign-in cancelled.");
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_googleSignIn, cancellation)) _googleSignIn = null;
                cancellation.Dispose();
            }
        }
    }

    public JsonObject CancelGoogleSignIn()
    {
        lock (_gate) _googleSignIn?.Cancel();
        return new JsonObject();
    }

    public async Task<JsonObject> SignOutGoogleAsync(JsonObject auth)
    {
        string directory = RequireDirectory();
        GoogleAuthConfig settings = ParseGoogleAuth(auth);
        await _googleOAuth.SignOutAsync(settings, directory).ConfigureAwait(false);
        return GoogleStatus(_googleOAuth.Status(settings, directory));
    }

    private static GoogleAuthConfig ParseGoogleAuth(JsonObject auth)
    {
        var source = new JsonObject { ["type"] = "google", ["spreadsheetId"] = "oauth", ["auth"] = auth.DeepClone() };
        return HolySheetConfig.ParseSourcesText(new JsonArray(source).ToJsonString())[0].Auth;
    }

    private static JsonObject GoogleStatus(GoogleOAuthStatus status) => new()
    {
        ["clientId"] = status.ClientId,
        ["account"] = status.Account,
        ["signedIn"] = status.SignedIn,
        ["canWrite"] = status.CanWrite
    };
}
