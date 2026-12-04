#nullable enable
using System;
using System.IO;
using System.Linq;
using HolySheet.Core.Config;

namespace HolySheet.Core.Sources
{
    public sealed class GoogleOAuthClient
    {
        private readonly JsonObject installed;

        private GoogleOAuthClient(JsonObject installed) => this.installed = installed;

        public string ClientId => installed.GetString("client_id")!;
        public string? ClientSecret => installed.GetString("client_secret");

        public static GoogleOAuthClient FromClientId(string clientId) => new GoogleOAuthClient(JsonValue.Object().Set("client_id", ValidateClientId(clientId)));

        public static GoogleOAuthClient Parse(string json)
        {
            const string invalid = "Use the JSON downloaded for a Google Desktop app OAuth client.";
            JsonObject root;
            try
            {
                if (json.Length > 65536) throw new FormatException(invalid);
                root = JsonValue.Parse(json).AsObject ?? throw new FormatException(invalid);
            }
            catch (JsonFormatException)
            {
                throw new FormatException(invalid);
            }

            JsonObject installed = root.GetObject("installed") ?? throw new FormatException(invalid);
            if (root["web"] != null || root["type"] != null) throw new FormatException(invalid);
            JsonObject saved = JsonValue.Object().Set("client_id", ValidateClientId(installed.GetString("client_id") ?? ""));
            foreach (string field in new[] { "client_secret", "project_id", "auth_uri", "token_uri", "auth_provider_x509_cert_url" })
            {
                if (installed[field] is not { Kind: not JsonKind.Null } value) continue;
                string text = value.AsString ?? throw new FormatException(invalid);
                if (text.Length > 4096 || field == "client_secret" && text.Length > 1024) throw new FormatException(invalid);
                if (!string.IsNullOrWhiteSpace(text)) saved.Set(field, text);
            }
            if (installed["redirect_uris"] is { Kind: not JsonKind.Null } redirects)
            {
                if (redirects.AsArray == null || redirects.AsArray.Any(value => value.AsString == null)) throw new FormatException(invalid);
                saved.Set("redirect_uris", redirects.Clone());
            }
            return new GoogleOAuthClient(saved);
        }

        private static string ValidateClientId(string clientId)
        {
            string id = clientId.Trim();
            if (id.Length > 512 || !id.EndsWith(".apps.googleusercontent.com", StringComparison.Ordinal)
                || id.Length == ".apps.googleusercontent.com".Length
                || id.Any(c => !(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '.' || c == '-' || c == '_')))
            {
                throw new FormatException("Enter the client ID of a Google Desktop app OAuth client (ending in .apps.googleusercontent.com).");
            }
            return id;
        }

        public JsonValue ToJsonValue()
        {
            return JsonValue.Object().Set("installed", installed.Clone()).ToValue();
        }

        public string ToJson() => ToJsonValue().ToJson();

        internal static string ReadFile(string path, string baseDirectory)
        {
            string fullPath = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(baseDirectory, path));
            if (new FileInfo(fullPath).Length > 65536) throw new FormatException("The OAuth client JSON file is too large.");
            return File.ReadAllText(fullPath);
        }
    }
}
