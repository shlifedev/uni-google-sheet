#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HolySheet.Core.Config;

namespace HolySheet.Core.Sources
{
    public sealed class GoogleOAuthStatus
    {
        internal GoogleOAuthStatus(string clientId, string? account, bool canWrite)
        {
            ClientId = clientId;
            Account = account;
            CanWrite = canWrite;
        }

        public string ClientId { get; }
        public string? Account { get; }
        public bool SignedIn => Account != null;
        public bool CanWrite { get; }
    }

    public sealed class GoogleOAuth
    {
        private const string TokenUrl = "https://oauth2.googleapis.com/token";
        private const string UserInfoUrl = "https://openidconnect.googleapis.com/v1/userinfo";
        private const string RevokeUrl = "https://oauth2.googleapis.com/revoke";
        private static readonly HttpClient SharedHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        private readonly IGoogleOAuthStore store;
        private readonly HttpClient http;
        private readonly ConcurrentDictionary<string, SemaphoreSlim> gates = new ConcurrentDictionary<string, SemaphoreSlim>();
        private readonly ConcurrentDictionary<string, CachedToken> accessTokens = new ConcurrentDictionary<string, CachedToken>();

        public static GoogleOAuth Default { get; } = new GoogleOAuth(new GoogleOAuthSecureStore());

        public GoogleOAuth(IGoogleOAuthStore store, HttpClient? http = null)
        {
            this.store = store ?? throw new ArgumentNullException(nameof(store));
            this.http = http ?? SharedHttp;
        }

        public GoogleOAuthClient ImportClient(string json) => GoogleOAuthClient.Parse(json);

        public GoogleOAuthClient ImportFile(string path, string baseDirectory) => ImportClient(GoogleOAuthClient.ReadFile(path, baseDirectory));

        public GoogleOAuthClient ResolveClient(GoogleAuthConfig auth, string baseDirectory)
        {
            if (!string.IsNullOrWhiteSpace(auth.OAuthClientFile))
            {
                if (auth.OAuthClient != null) throw new InvalidOperationException("Choose either an OAuth client file or saved OAuth settings, not both.");
                return ImportFile(auth.OAuthClientFile!, baseDirectory);
            }

            return auth.OAuthClient ?? throw new InvalidOperationException("Enter the team's Desktop OAuth client ID before signing in with Google.");
        }

        public GoogleOAuthStatus Status(GoogleAuthConfig auth, string baseDirectory)
        {
            GoogleOAuthClient client = ResolveClient(auth, baseDirectory);
            SavedToken? saved = ReadToken(client.ClientId);
            return new GoogleOAuthStatus(client.ClientId, saved?.Account, saved != null && HasScopes(saved.Scopes, GoogleSheetsSource.PushScopes));
        }

        public async Task<GoogleOAuthStatus> SignInAsync(GoogleAuthConfig auth, string baseDirectory, Action<string> openBrowser, CancellationToken cancellationToken = default)
        {
            GoogleOAuthClient client = ResolveClient(auth, baseDirectory);
            SemaphoreSlim gate = Gate(client.ClientId);
            if (!await gate.WaitAsync(0, cancellationToken).ConfigureAwait(false)) throw new InvalidOperationException("A Google account operation is already running. Wait for it to finish.");
            try
            {
                string verifier = RandomValue();
                string state = RandomValue();
                string scopes = "openid email " + (auth.OAuthWriteAccess ? GoogleSheetsSource.PushScopes : GoogleSheetsSource.ReadScopes);
                using var callback = new GoogleOAuthCallback();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromMinutes(3));
                var parameters = new Dictionary<string, string>
                {
                    ["client_id"] = client.ClientId, ["redirect_uri"] = callback.RedirectUri,
                    ["response_type"] = "code", ["scope"] = scopes, ["access_type"] = "offline",
                    ["prompt"] = "consent select_account", ["state"] = state,
                    ["code_challenge"] = Challenge(verifier), ["code_challenge_method"] = "S256"
                };
                openBrowser("https://accounts.google.com/o/oauth2/v2/auth?" + string.Join("&", parameters.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value))));
                string code;
                try { code = await callback.WaitAsync(state, timeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new InvalidOperationException("Google sign-in timed out. Click Sign in with Google to try again.");
                }

                var form = ClientForm(client);
                form["grant_type"] = "authorization_code";
                form["code"] = code;
                form["code_verifier"] = verifier;
                form["redirect_uri"] = callback.RedirectUri;
                Token token = await RequestTokenAsync(client.ClientId, form, scopes, timeout.Token).ConfigureAwait(false);
                if (token.RefreshToken == null) throw new InvalidOperationException("Google did not grant offline access. Sign in again and allow access.");
                if (!HasScopes(token.Scopes, scopes)) throw new InvalidOperationException("Google did not grant all the requested permissions. Sign in again and allow access to Sheets and Drive.");
                using var request = new HttpRequestMessage(HttpMethod.Get, UserInfoUrl);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
                using HttpResponseMessage response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Could not identify the Google account. Try signing in again.");
                JsonObject user = ParseResponse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                string? email = user.GetString("email");
                if (string.IsNullOrWhiteSpace(email) || email!.Length > 320) throw new InvalidOperationException("Google did not return the account's email address. Try signing in again.");
                cancellationToken.ThrowIfCancellationRequested();
                var saved = new SavedToken(token.RefreshToken, email, token.Scopes);
                store.Write(Key(client.ClientId, "token"), saved.ToJson());
                accessTokens[client.ClientId] = new CachedToken(token, saved.RefreshToken);
                return new GoogleOAuthStatus(client.ClientId, email, HasScopes(token.Scopes, GoogleSheetsSource.PushScopes));
            }
            finally { gate.Release(); }
        }

        public async Task<GoogleCredential> GetCredentialAsync(GoogleAuthConfig auth, string baseDirectory, string scopes, CancellationToken cancellationToken = default)
        {
            if (!auth.OAuthWriteAccess && !HasScopes(GoogleSheetsSource.ReadScopes, scopes))
                throw new InvalidOperationException("Enable Allow editing Google Sheets in the source's access settings before pushing changes.");
            GoogleOAuthClient client = ResolveClient(auth, baseDirectory);
            SemaphoreSlim gate = Gate(client.ClientId);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                SavedToken? saved = ReadToken(client.ClientId);
                if (saved == null) throw new InvalidOperationException("Sign in with Google in the source's access settings on this computer.");
                if (!HasScopes(saved.Scopes, scopes)) throw new InvalidOperationException("This Google connection lacks the requested access. Enable Allow editing Google Sheets and sign in again to push changes.");
                Token? token = accessTokens.TryGetValue(client.ClientId, out CachedToken? cached) && cached.RefreshToken == saved.RefreshToken ? cached.Token : null;
                if (token == null || token.ExpiresAt <= DateTimeOffset.UtcNow.AddSeconds(60))
                {
                    var form = ClientForm(client);
                    form["grant_type"] = "refresh_token";
                    form["refresh_token"] = saved.RefreshToken;
                    token = await RequestTokenAsync(client.ClientId, form, saved.Scopes, cancellationToken).ConfigureAwait(false);
                    if (!HasScopes(token.Scopes, scopes)) throw new InvalidOperationException("Google access has changed. Sign in again in the source's access settings.");
                    if (token.RefreshToken != null || token.Scopes != saved.Scopes)
                    {
                        saved = new SavedToken(token.RefreshToken ?? saved.RefreshToken, saved.Account, token.Scopes);
                        store.Write(Key(client.ClientId, "token"), saved.ToJson());
                    }

                    accessTokens[client.ClientId] = new CachedToken(token, saved.RefreshToken);
                }

                return GoogleCredential.FromAccessToken(token.AccessToken, saved.Account);
            }
            finally { gate.Release(); }
        }

        public async Task SignOutAsync(GoogleAuthConfig auth, string baseDirectory, CancellationToken cancellationToken = default)
        {
            GoogleOAuthClient client = ResolveClient(auth, baseDirectory);
            SemaphoreSlim gate = Gate(client.ClientId);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                SavedToken? saved = ReadToken(client.ClientId);
                store.Delete(Key(client.ClientId, "token"));
                accessTokens.TryRemove(client.ClientId, out _);
                if (saved == null) return;
                using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = saved.RefreshToken });
                try
                {
                    using HttpResponseMessage response = await http.PostAsync(RevokeUrl, content, cancellationToken).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.BadRequest) throw new HttpRequestException();
                }
                catch (Exception exception) when (exception is HttpRequestException || exception is OperationCanceledException)
                {
                    throw new InvalidOperationException("Signed out on this computer. Google could not revoke access; you can remove HolySheet from your Google account's third-party connections.");
                }
            }
            finally { gate.Release(); }
        }

        public static void OpenBrowser(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();

        private SemaphoreSlim Gate(string clientId) => gates.GetOrAdd(clientId, _ => new SemaphoreSlim(1, 1));

        private Dictionary<string, string> ClientForm(GoogleOAuthClient client)
        {
            var form = new Dictionary<string, string> { ["client_id"] = client.ClientId };
            if ((client.ClientSecret ?? store.Read(Key(client.ClientId, "client"))) is { } secret) form["client_secret"] = secret;
            return form;
        }

        private SavedToken? ReadToken(string clientId)
        {
            string? value = store.Read(Key(clientId, "token"));
            if (value == null) return null;
            try
            {
                JsonObject json = JsonValue.Parse(value).AsObject ?? throw new FormatException();
                string refresh = json.GetString("refresh_token") ?? throw new FormatException();
                string account = json.GetString("account") ?? throw new FormatException();
                string scopes = json.GetString("scope") ?? throw new FormatException();
                return new SavedToken(refresh, account, scopes);
            }
            catch (Exception exception) when (exception is JsonFormatException || exception is FormatException)
            {
                throw new InvalidOperationException("The saved Google connection cannot be read. Sign in with Google again.");
            }
        }

        private async Task<Token> RequestTokenAsync(string clientId, Dictionary<string, string> form, string scopes, CancellationToken cancellationToken)
        {
            using var content = new FormUrlEncodedContent(form);
            using HttpResponseMessage response = await http.PostAsync(TokenUrl, content, cancellationToken).ConfigureAwait(false);
            JsonObject json = ParseResponse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            if (!response.IsSuccessStatusCode || json.GetString("error") != null)
            {
                string? error = json.GetString("error");
                if (error == "invalid_grant" && form["grant_type"] == "refresh_token")
                {
                    store.Delete(Key(clientId, "token"));
                    accessTokens.TryRemove(clientId, out _);
                    throw new InvalidOperationException("Google access expired or was revoked. Sign in with Google again.");
                }

                if (error == "invalid_request" && json.GetString("error_description") is { } description
                    && description.IndexOf("client_secret", StringComparison.OrdinalIgnoreCase) >= 0
                    && description.IndexOf("missing", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    throw new InvalidOperationException("Google requires a client secret for this OAuth client (invalid_request: client_secret is missing). Open Import OAuth JSON and save the team's original Desktop OAuth JSON in this profile, then sign in again.");
                }

                string code = error is "invalid_request" or "invalid_client" or "unauthorized_client" or "invalid_grant"
                    or "invalid_scope" or "redirect_uri_mismatch" or "access_denied" or "unsupported_grant_type" ? error : "unknown_error";
                string hint = code switch
                {
                    "invalid_client" or "unauthorized_client" => "Check the team's Desktop OAuth client ID and save its original JSON in this profile, then sign in again.",
                    "invalid_grant" => "Google rejected the authorization code. Start a new sign-in and complete it in the browser that HolySheet opens.",
                    "invalid_scope" => "Google rejected the requested permissions. Check the OAuth app's Sheets and Drive access settings.",
                    "redirect_uri_mismatch" => "Use a Desktop app OAuth client for HolySheet's local sign-in callback.",
                    "access_denied" => "Check the OAuth app's allowed users and your organization's access policy.",
                    _ => "Google rejected the token request. Check the OAuth client configuration and start a new sign-in."
                };
                throw new InvalidOperationException("Google could not complete authentication (" + code + ", HTTP " + (int)response.StatusCode + "). " + hint);
            }

            string? access = json.GetString("access_token");
            double lifetime = json.GetNumber("expires_in") ?? 0;
            if (string.IsNullOrWhiteSpace(access) || double.IsNaN(lifetime) || lifetime <= 0 || lifetime > 86400)
                throw new InvalidOperationException("Google returned an invalid token response. Try signing in again.");
            return new Token(access!, json.GetString("refresh_token"), json.GetString("scope") ?? scopes, DateTimeOffset.UtcNow.AddSeconds(lifetime));
        }

        private static JsonObject ParseResponse(string text)
        {
            try { return JsonValue.Parse(text).AsObject ?? throw new FormatException(); }
            catch (Exception exception) when (exception is JsonFormatException || exception is FormatException)
            {
                throw new InvalidOperationException("Google returned an unreadable authentication response. Try again.");
            }
        }

        internal static bool HasScopes(string granted, string required)
        {
            var scopes = new HashSet<string>(granted.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
            if (scopes.Contains(GoogleSheetsSource.ScopePrefix + "spreadsheets")) scopes.Add(GoogleSheetsSource.ScopePrefix + "spreadsheets.readonly");
            if (scopes.Contains(GoogleSheetsSource.ScopePrefix + "drive")) scopes.Add(GoogleSheetsSource.ScopePrefix + "drive.readonly");
            if (scopes.Contains("https://www.googleapis.com/auth/userinfo.email")) scopes.Add("email");
            return required.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).All(scopes.Contains);
        }

        internal static string Key(string clientId, string kind)
        {
            using SHA256 sha = SHA256.Create();
            return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes("HolySheet.GoogleOAuth/" + kind + "/" + clientId)).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }

        private static string RandomValue()
        {
            byte[] bytes = new byte[32];
            using RandomNumberGenerator random = RandomNumberGenerator.Create();
            random.GetBytes(bytes);
            return Base64Url(bytes);
        }

        internal static string Challenge(string verifier)
        {
            using SHA256 sha = SHA256.Create();
            return Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
        }

        private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private sealed record Token(string AccessToken, string? RefreshToken, string Scopes, DateTimeOffset ExpiresAt);

        private sealed record CachedToken(Token Token, string RefreshToken);

        private sealed record SavedToken(string RefreshToken, string Account, string Scopes)
        {
            public string ToJson() => JsonValue.Object().Set("refresh_token", RefreshToken).Set("account", Account).Set("scope", Scopes).ToValue().ToJson(false);
        }
    }
}
