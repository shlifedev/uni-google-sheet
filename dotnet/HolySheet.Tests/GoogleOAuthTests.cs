using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using HolySheet.Core;
using HolySheet.Core.Config;
using HolySheet.Core.Sources;
using HolySheet.Desktop.Host;

namespace HolySheet.Tests;

public class GoogleOAuthTests
{
    private const string ClientId = "123-team.apps.googleusercontent.com";
    private const string ClientJson = """
        {"installed":{"client_id":"123-team.apps.googleusercontent.com","project_id":"team",
        "client_secret":"CLIENT-SECRET","token_uri":"https://untrusted.test/token","auth_uri":"https://untrusted.test/auth",
        "refresh_token":"DO-NOT-SAVE","access_token":"DO-NOT-SAVE"},"unknown":"DO-NOT-SAVE"}
        """;
    private const string Scopes = "openid email " + GoogleSheetsSource.ReadScopes;

    private sealed class MemoryStore : IGoogleOAuthStore
    {
        public ConcurrentDictionary<string, string> Values { get; } = new();
        public string? Read(string key) => Values.GetValueOrDefault(key);
        public void Write(string key, string value) => Values[key] = value;
        public void Delete(string key) => Values.TryRemove(key, out _);
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }

    private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

    private static GoogleAuthConfig Auth(GoogleOAuth oauth) => new() { Type = GoogleAuthType.OAuth, OAuthClient = oauth.ImportClient(ClientJson) };

    private static Task<HttpResponseMessage> Respond(HttpRequestMessage request) => Task.FromResult(request.RequestUri!.AbsolutePath switch
    {
        "/token" => Json(new { access_token = "ACCESS", refresh_token = "REFRESH", scope = Scopes, expires_in = 3600 }),
        "/v1/userinfo" => Json(new { email = "user@team.test" }),
        "/revoke" => Json(new { }),
        _ => throw new InvalidOperationException("Unexpected OAuth request.")
    });

    private static async Task<GoogleOAuthStatus> SignIn(GoogleOAuth oauth, GoogleAuthConfig auth, Func<Dictionary<string, string>, Task>? beforeCallback = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var opened = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<GoogleOAuthStatus> signing = oauth.SignInAsync(auth, ".", url => opened.TrySetResult(url), timeout.Token);
        string url = await opened.Task.WaitAsync(timeout.Token);
        Assert.Equal("accounts.google.com", new Uri(url).Host);
        Dictionary<string, string> query = GoogleOAuthCallback.ParseQuery(new Uri(url).Query.TrimStart('?'));
        Assert.Equal(ClientId, query["client_id"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal("offline", query["access_type"]);
        Assert.DoesNotContain("CLIENT-SECRET", url);
        if (beforeCallback != null) await beforeCallback(query);
        using var local = new HttpClient();
        using HttpResponseMessage response = await local.GetAsync(query["redirect_uri"] + "?code=CODE&state=" + query["state"], timeout.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await signing;
    }

    [Fact]
    public void Import_and_config_roundtrip_keep_desktop_settings_but_exclude_user_tokens()
    {
        var store = new MemoryStore();
        var oauth = new GoogleOAuth(store);
        GoogleAuthConfig auth = Auth(oauth);
        Assert.Empty(store.Values);
        Assert.Contains("project_id", auth.OAuthClient!.ToJson());
        Assert.Contains("CLIENT-SECRET", auth.OAuthClient.ToJson());
        Assert.DoesNotContain("DO-NOT-SAVE", auth.OAuthClient.ToJson());
        Assert.Contains("untrusted", auth.OAuthClient.ToJson());

        var config = new HolySheetConfig { Sources = { new SourceConfig { Type = SourceType.Google, SpreadsheetId = "sheet", Auth = auth } } };
        config.Profiles["team"] = ProfileConfig.FromSettings(config);
        string text = config.ToJson();
        Assert.Contains("CLIENT-SECRET", text);
        Assert.DoesNotContain("refresh_token", text);
        Assert.DoesNotContain("access_token", text);
        HolySheetConfig restored = HolySheetConfig.Parse(text, ".");
        Assert.Equal(ClientId, restored.Sources[0].Auth.OAuthClient!.ClientId);
        Assert.Equal(GoogleAuthType.OAuth, restored.Sources[0].Auth.Type);
        Assert.Equal(ClientId, restored.Sources[0].Clone().Auth.OAuthClient!.ClientId);
    }

    [Theory]
    [InlineData("{\"web\":{\"client_id\":\"123.apps.googleusercontent.com\"}}")]
    [InlineData("{\"type\":\"service_account\",\"private_key\":\"PRIVATE\"}")]
    [InlineData("{\"installed\":{\"client_id\":\"https://untrusted.test\"}}")]
    [InlineData("{\"installed\":{\"client_id\":\".apps.googleusercontent.com\"}}")]
    [InlineData("{\"installed\":{\"client_id\":\"x.apps.googleusercontent.com&scope=anything\"}}")]
    [InlineData("{\"client_secret\":\"SECRET\" broken")]
    public void Only_valid_desktop_client_JSON_is_accepted_without_echoing_secrets(string json)
    {
        var store = new MemoryStore();
        FormatException error = Assert.Throws<FormatException>(() => new GoogleOAuth(store).ImportClient(json));
        Assert.DoesNotContain("SECRET", error.Message);
        Assert.DoesNotContain("PRIVATE", error.Message);
        Assert.Empty(store.Values);
    }

    [Fact]
    public void Saving_shared_and_local_profiles_preserves_client_JSON_without_user_tokens()
    {
        var auth = JsonValue.Object().Set("type", "oauth").Set("oauthClient", JsonValue.Parse(ClientJson));
        var source = JsonValue.Object().Set("type", "google").Set("spreadsheetId", "sheet").Set("auth", auth);
        var profile = new ProfileConfig(JsonValue.Object().Set("sources", JsonValue.Array(new[] { source.ToValue() })));
        var config = new HolySheetConfig { Profiles = { ["team"] = profile } };
        var local = new LocalProfiles { Profiles = { ["team"] = profile } };
        foreach (string saved in new[] { config.ToJson(), local.ToJson() })
        {
            Assert.Contains(ClientId, saved);
            Assert.Contains("CLIENT-SECRET", saved);
            Assert.DoesNotContain("DO-NOT-SAVE", saved);
            Assert.Contains("untrusted.test", saved);
        }
    }

    [Fact]
    public async Task Writing_requires_consent_and_remains_disabled_when_the_source_opts_out()
    {
        var store = new MemoryStore();
        using var http = new HttpClient(new Handler(request => Task.FromResult(request.RequestUri!.AbsolutePath == "/token"
            ? Json(new { access_token = "WRITE", refresh_token = "REFRESH", expires_in = 3600, scope = "openid email " + GoogleSheetsSource.PushScopes })
            : Json(new { email = "user@team.test" }))));
        var oauth = new GoogleOAuth(store, http);
        GoogleAuthConfig auth = Auth(oauth);
        auth.OAuthWriteAccess = true;
        GoogleOAuthStatus status = await SignIn(oauth, auth, query =>
        {
            Assert.Contains(GoogleSheetsSource.ScopePrefix + "spreadsheets", query["scope"]);
            Assert.DoesNotContain("spreadsheets.readonly", query["scope"]);
            return Task.CompletedTask;
        });
        Assert.True(status.CanWrite);
        Assert.Equal("WRITE", (await oauth.GetCredentialAsync(auth, ".", GoogleSheetsSource.PushScopes)).AccessToken);
        auth.OAuthWriteAccess = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => oauth.GetCredentialAsync(auth, ".", GoogleSheetsSource.PushScopes));
    }

    [Fact]
    public async Task Missing_consent_for_a_requested_scope_does_not_persist_tokens()
    {
        var store = new MemoryStore();
        using var http = new HttpClient(new Handler(_ => Task.FromResult(Json(new { access_token = "ACCESS", refresh_token = "REFRESH", expires_in = 3600, scope = "openid email" }))));
        var oauth = new GoogleOAuth(store, http);
        GoogleAuthConfig auth = Auth(oauth);
        await Assert.ThrowsAsync<InvalidOperationException>(() => SignIn(oauth, auth));
        Assert.False(oauth.Status(auth, ".").SignedIn);
    }

    [Fact]
    public async Task A_sheet_build_uses_the_saved_Google_login_without_opening_a_browser()
    {
        using var temp = new TempDir();
        var store = new MemoryStore();
        using var http = new HttpClient(new Handler(Respond));
        var oauth = new GoogleOAuth(store, http);
        GoogleAuthConfig auth = Auth(oauth);
        await SignIn(oauth, auth);
        using var sheets = new Handler(request =>
        {
            Assert.Equal("Bearer ACCESS", request.Headers.Authorization!.ToString());
            string body = request.RequestUri!.AbsolutePath.Contains("values:batchGet", StringComparison.Ordinal)
                ? """{"valueRanges":[{"range":"Item!A1:B4","values":[["Key<int>","string"],["Id","Name"],[],["1","Sword"]]}]}"""
                : """{"properties":{"title":"Team Data"},"sheets":[{"properties":{"sheetId":0,"title":"Item"}}]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        });
        var config = new HolySheetConfig
        {
            BaseDirectory = temp.Path, CsvBackend = "builtin",
            Sources = { new SourceConfig { Type = SourceType.Google, SpreadsheetId = "sheet", Auth = auth } }
        };
        BuildResult result = TableBuild.Run(config, new TableBuildOptions { HttpHandler = sheets, GoogleEndpoints = new GoogleEndpoints { OAuth = oauth } });
        Assert.True(result.Success, Sheets.Errors(result));
        Assert.Equal("Sword", result.Tables[0].Rows[0].Values[1]);
    }

    [Fact]
    public void A_relative_file_is_resolved_locally_without_embedding_its_contents()
    {
        using var temp = new TempDir();
        File.WriteAllText(temp.Combine("oauth.json"), ClientJson);
        var store = new MemoryStore();
        var oauth = new GoogleOAuth(store);
        var auth = new GoogleAuthConfig { Type = GoogleAuthType.OAuth, OAuthClientFile = "oauth.json" };
        Assert.Equal(ClientId, oauth.ResolveClient(auth, temp.Path).ClientId);
        Assert.Null(auth.OAuthClient);
        Assert.Empty(store.Values);
        auth.OAuthClient = GoogleOAuthClient.Parse(ClientJson);
        Assert.Throws<InvalidOperationException>(() => oauth.ResolveClient(auth, temp.Path));
    }

    [Fact]
    public async Task Sign_in_checks_state_and_PKCE_then_stores_only_the_refresh_credential()
    {
        var store = new MemoryStore();
        Dictionary<string, string>? authorization = null;
        using var http = new HttpClient(new Handler(async request =>
        {
            Assert.Equal("https", request.RequestUri!.Scheme);
            Assert.Contains(request.RequestUri.Host, new[] { "oauth2.googleapis.com", "openidconnect.googleapis.com" });
            if (request.RequestUri.AbsolutePath == "/token")
            {
                Dictionary<string, string> form = GoogleOAuthCallback.ParseQuery(await request.Content!.ReadAsStringAsync());
                Assert.Equal("authorization_code", form["grant_type"]);
                Assert.Equal("CODE", form["code"]);
                Assert.Equal("CLIENT-SECRET", form["client_secret"]);
                Assert.Equal(authorization!["code_challenge"], GoogleOAuth.Challenge(form["code_verifier"]));
                Assert.Equal(authorization["redirect_uri"], form["redirect_uri"]);
            }
            else Assert.Equal("Bearer ACCESS", request.Headers.Authorization!.ToString());
            return await Respond(request);
        }));
        var oauth = new GoogleOAuth(store, http);
        GoogleAuthConfig auth = Auth(oauth);
        GoogleOAuthStatus status = await SignIn(oauth, auth, async query =>
        {
            authorization = query;
            using var local = new HttpClient();
            foreach (string invalid in new[] { "?code=BAD&state=wrong", "?code=BAD&state=" + query["state"] + "&state=duplicate" })
            {
                using HttpResponseMessage response = await local.GetAsync(query["redirect_uri"] + invalid);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }
        });
        Assert.Equal("user@team.test", status.Account);
        Assert.False(status.CanWrite);
        string saved = store.Read(GoogleOAuth.Key(ClientId, "token"))!;
        Assert.Contains("REFRESH", saved);
        Assert.DoesNotContain("ACCESS", saved);
        GoogleCredential credential = await oauth.GetCredentialAsync(auth, ".", GoogleSheetsSource.ReadScopes);
        Assert.Equal("ACCESS", credential.AccessToken);
        Assert.Equal(status.Account, credential.Account);
    }

    [Fact]
    public async Task Clients_that_accept_PKCE_without_a_secret_can_still_use_just_the_ID()
    {
        var store = new MemoryStore();
        using var http = new HttpClient(new Handler(async request =>
        {
            if (request.Content != null) Assert.DoesNotContain("client_secret", await request.Content.ReadAsStringAsync());
            return await Respond(request);
        }));
        var oauth = new GoogleOAuth(store, http);
        var auth = new GoogleAuthConfig { Type = GoogleAuthType.OAuth, OAuthClient = GoogleOAuthClient.FromClientId(ClientId) };
        Assert.True((await SignIn(oauth, auth)).SignedIn);
    }

    [Fact]
    public async Task A_new_session_refreshes_once_for_concurrent_reads()
    {
        var store = new MemoryStore();
        using var initial = new HttpClient(new Handler(Respond));
        var first = new GoogleOAuth(store, initial);
        GoogleAuthConfig auth = Auth(first);
        await SignIn(first, auth);
        int refreshes = 0;
        using var http = new HttpClient(new Handler(async request =>
        {
            Dictionary<string, string> form = GoogleOAuthCallback.ParseQuery(await request.Content!.ReadAsStringAsync());
            Assert.Equal("refresh_token", form["grant_type"]);
            Assert.Equal("REFRESH", form["refresh_token"]);
            Assert.Equal("CLIENT-SECRET", form["client_secret"]);
            Interlocked.Increment(ref refreshes);
            await Task.Delay(20);
            return Json(new { access_token = "REFRESHED", expires_in = 3600 });
        }));
        var next = new GoogleOAuth(store, http);
        GoogleCredential[] credentials = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => next.GetCredentialAsync(auth, ".", GoogleSheetsSource.ReadScopes)));
        Assert.Equal(1, refreshes);
        Assert.All(credentials, credential => Assert.Equal("REFRESHED", credential.AccessToken));
    }

    [Fact]
    public async Task Switching_accounts_in_another_shell_invalidates_the_cached_access_token()
    {
        var store = new MemoryStore();
        string user = "first";
        using var http = new HttpClient(new Handler(request => Task.FromResult(request.RequestUri!.AbsolutePath == "/token"
            ? Json(new { access_token = "ACCESS-" + user, refresh_token = "REFRESH-" + user, expires_in = 3600, scope = Scopes })
            : Json(new { email = user + "@team.test" }))));
        var first = new GoogleOAuth(store, http);
        GoogleAuthConfig auth = Auth(first);
        await SignIn(first, auth);
        user = "second";
        await SignIn(new GoogleOAuth(store, http), auth);
        GoogleCredential credential = await first.GetCredentialAsync(auth, ".", GoogleSheetsSource.ReadScopes);
        Assert.Equal("second@team.test", credential.Account);
        Assert.Equal("ACCESS-second", credential.AccessToken);
    }

    [Fact]
    public async Task Cancellation_closes_the_loopback_listener_without_saving_a_login()
    {
        var store = new MemoryStore();
        using var http = new HttpClient(new Handler(Respond));
        var oauth = new GoogleOAuth(store, http);
        GoogleAuthConfig auth = Auth(oauth);
        using var cancellation = new CancellationTokenSource();
        string? redirect = null;
        Task<GoogleOAuthStatus> task = oauth.SignInAsync(auth, ".", url =>
        {
            redirect = GoogleOAuthCallback.ParseQuery(new Uri(url).Query.TrimStart('?'))["redirect_uri"];
            cancellation.Cancel();
        }, cancellation.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.False(oauth.Status(auth, ".").SignedIn);
        using var local = new HttpClient();
        await Assert.ThrowsAsync<HttpRequestException>(() => local.GetAsync(redirect));
    }

    [Fact]
    public async Task Denied_consent_does_not_save_a_login()
    {
        var store = new MemoryStore();
        using var http = new HttpClient(new Handler(Respond));
        var oauth = new GoogleOAuth(store, http);
        GoogleAuthConfig auth = Auth(oauth);
        var opened = new TaskCompletionSource<string>();
        Task<GoogleOAuthStatus> task = oauth.SignInAsync(auth, ".", url => opened.SetResult(url));
        Dictionary<string, string> query = GoogleOAuthCallback.ParseQuery(new Uri(await opened.Task).Query.TrimStart('?'));
        using var local = new HttpClient();
        using HttpResponseMessage response = await local.GetAsync(query["redirect_uri"] + "?error=access_denied&state=" + query["state"]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => task.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.False(oauth.Status(auth, ".").SignedIn);
    }

    [Fact]
    public async Task Revoked_refresh_token_is_removed_and_write_access_requires_explicit_opt_in()
    {
        var store = new MemoryStore();
        using var initial = new HttpClient(new Handler(Respond));
        var oauth = new GoogleOAuth(store, initial);
        GoogleAuthConfig auth = Auth(oauth);
        await SignIn(oauth, auth);
        await Assert.ThrowsAsync<InvalidOperationException>(() => oauth.GetCredentialAsync(auth, ".", GoogleSheetsSource.PushScopes));
        auth.OAuthWriteAccess = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => oauth.GetCredentialAsync(auth, ".", GoogleSheetsSource.PushScopes));
        using var revoked = new HttpClient(new Handler(_ => Task.FromResult(Json(new { error = "invalid_grant", error_description = "SECRET" }, HttpStatusCode.BadRequest))));
        var restarted = new GoogleOAuth(store, revoked);
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => restarted.GetCredentialAsync(auth, ".", GoogleSheetsSource.ReadScopes));
        Assert.DoesNotContain("SECRET", error.Message);
        Assert.False(restarted.Status(auth, ".").SignedIn);
    }

    [Fact]
    public async Task Sign_out_removes_the_login_even_if_network_revocation_fails()
    {
        var store = new MemoryStore();
        using var http = new HttpClient(new Handler(request => request.RequestUri!.AbsolutePath == "/revoke"
            ? throw new HttpRequestException("offline") : Respond(request)));
        var oauth = new GoogleOAuth(store, http);
        GoogleAuthConfig auth = Auth(oauth);
        await SignIn(oauth, auth);
        await Assert.ThrowsAsync<InvalidOperationException>(() => oauth.SignOutAsync(auth, "."));
        Assert.False(oauth.Status(auth, ".").SignedIn);
        Assert.Empty(store.Values);
    }

    [Fact]
    public void Desktop_import_returns_the_client_JSON_for_profile_storage()
    {
        using var temp = new TempDir();
        var store = new MemoryStore();
        var project = new DesktopProject((_, _) => { }, new GoogleOAuth(store));
        project.Open(temp.Path);
        System.Text.Json.Nodes.JsonObject result = project.ImportGoogleClient(ClientJson, null);
        Assert.Contains("CLIENT-SECRET", result.ToJsonString());
        Assert.DoesNotContain("refresh_token", result.ToJsonString());
        Assert.Empty(store.Values);
        Assert.DoesNotContain("client_secret", project.ImportGoogleClient(null, null, ClientId).ToJsonString());
        var auth = new System.Text.Json.Nodes.JsonObject { ["type"] = "oauth", ["oauthClient"] = result["client"]!.DeepClone() };
        Assert.False(project.GoogleAccountStatus(auth)["signedIn"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Importing_original_JSON_resolves_Googles_missing_client_secret_response()
    {
        var store = new MemoryStore();
        using var http = new HttpClient(new Handler(async request =>
        {
            if (request.RequestUri!.AbsolutePath == "/token")
            {
                Dictionary<string, string> form = GoogleOAuthCallback.ParseQuery(await request.Content!.ReadAsStringAsync());
                if (!form.ContainsKey("client_secret"))
                    return Json(new { error = "invalid_request", error_description = "client_secret is missing." }, HttpStatusCode.BadRequest);
                Assert.Equal("CLIENT-SECRET", form["client_secret"]);
            }
            return await Respond(request);
        }));
        var oauth = new GoogleOAuth(store, http);
        var auth = new GoogleAuthConfig { Type = GoogleAuthType.OAuth, OAuthClient = GoogleOAuthClient.FromClientId(ClientId) };
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => SignIn(oauth, auth));
        Assert.Contains("client_secret is missing", error.Message);
        Assert.Contains("Import OAuth JSON", error.Message);
        Assert.False(oauth.Status(auth, ".").SignedIn);

        auth.OAuthClient = oauth.ImportClient(ClientJson);
        Assert.True((await SignIn(oauth, auth)).SignedIn);
        Assert.Contains("CLIENT-SECRET", auth.OAuthClient.ToJson());
    }

    [Fact]
    public async Task Profile_JSON_works_on_a_new_computer_and_each_profile_supplies_its_own_secret()
    {
        var config = new HolySheetConfig();
        foreach (string name in new[] { "dev", "prod" })
        {
            var source = new SourceConfig { Type = SourceType.Google, SpreadsheetId = "sheet", Auth = new GoogleAuthConfig
            { Type = GoogleAuthType.OAuth, OAuthClient = GoogleOAuthClient.Parse(ClientJson.Replace("CLIENT-SECRET", name + "-secret")) } };
            config.Profiles[name] = ProfileConfig.FromSources(new[] { source });
        }
        config = HolySheetConfig.Parse(config.ToJson(), ".");
        foreach (string name in new[] { "dev", "prod" })
        {
            var choice = ProfileSelection.Choose(config, new LocalProfiles(), name, null, new DiagnosticBag());
            var store = new MemoryStore();
            using var http = new HttpClient(new Handler(async request =>
            {
                if (request.RequestUri!.AbsolutePath == "/token")
                {
                    var form = GoogleOAuthCallback.ParseQuery(await request.Content!.ReadAsStringAsync());
                    Assert.Equal(name + "-secret", form["client_secret"]);
                    Assert.Equal("oauth2.googleapis.com", request.RequestUri.Host);
                }
                return await Respond(request);
            }));
            Assert.True((await SignIn(new GoogleOAuth(store, http), choice.Settings.Sources[0].Auth)).SignedIn);
            Assert.Contains("REFRESH", Assert.Single(store.Values).Value);
        }
        Assert.DoesNotContain("REFRESH", config.ToJson());
    }

    [Fact]
    public void Desktop_metadata_roundtrips_without_exposing_mutable_settings()
    {
        string text = "{\"installed\":{\"client_id\":\"" + ClientId + "\",\"client_secret\":\"secret\",\"redirect_uris\":[\"http://localhost\"],\"auth_provider_x509_cert_url\":\"https://www.googleapis.com/oauth2/v1/certs\"}}";
        var client = GoogleOAuthClient.Parse(text);
        var saved = client.ToJsonValue();
        saved.AsObject!.GetObject("installed")!.Set("client_secret", "changed");
        Assert.Equal("secret", client.ClientSecret);
        Assert.Contains("http://localhost", client.ToJson());
        Assert.Contains("auth_provider_x509_cert_url", client.ToJson());
    }

    [Theory]
    [InlineData("invalid_grant")]
    [InlineData("invalid_request")]
    [InlineData("invalid_scope")]
    [InlineData("invalid_client")]
    public async Task Token_errors_show_the_error_code_without_echoing_sensitive_response_details(string code)
    {
        var store = new MemoryStore();
        using var http = new HttpClient(new Handler(_ => Task.FromResult(Json(new
        {
            error = code,
            error_description = "authorization_code=PRIVATE-CODE client_secret=PRIVATE-SECRET refresh_token=PRIVATE-TOKEN"
        }, HttpStatusCode.BadRequest))));
        var oauth = new GoogleOAuth(store, http);
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => SignIn(oauth, Auth(oauth)));
        Assert.Contains(code, error.Message);
        Assert.Contains("HTTP 400", error.Message);
        Assert.DoesNotContain("PRIVATE", error.Message);
    }
}
