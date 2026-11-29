#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HolySheet.Core.Config
{
    public sealed class ProfileConfig
    {
        public List<SourceConfig> Sources { get; } = new();
    }

    public sealed class LocalProfiles
    {
        public const string RelativeDirectory = ".holysheet/local";

        public const string RelativePath = RelativeDirectory + "/profiles.json";

        public string? Selected { get; set; }

        public SortedDictionary<string, ProfileConfig> Profiles { get; } = new(StringComparer.Ordinal);

        public static LocalProfiles Load(string baseDirectory)
        {
            var result = new LocalProfiles();
            string path = PathIn(baseDirectory);
            if (!File.Exists(path))
            {
                return result;
            }

            try
            {
                JsonObject root = JsonValue.Parse(File.ReadAllText(path)).AsObject ?? throw new JsonFormatException("the file must be a JSON object");
                result.Selected = root.GetString("profile");
                if (root.GetObject("profiles") is { } profiles)
                {
                    foreach (KeyValuePair<string, JsonValue> member in profiles.Members)
                    {
                        JsonObject profile = member.Value.AsObject ?? throw new JsonFormatException($"the profile \"{member.Key}\" must be an object like {{ \"sources\": [] }}");
                        var parsed = new ProfileConfig();
                        parsed.Sources.AddRange(HolySheetConfig.ParseSources(profile.GetArray("sources")));
                        result.Profiles[member.Key] = parsed;
                    }
                }
            }
            catch (JsonFormatException exception)
            {
                throw new JsonFormatException($"{path}: {exception.Message}");
            }

            return result;
        }

        public void Save(string baseDirectory)
        {
            string path = PathIn(baseDirectory);
            EnsureDirectory(baseDirectory);

            JsonObject root = JsonValue.Object();
            if (Selected != null)
            {
                root.Set("profile", Selected);
            }

            JsonObject profiles = JsonValue.Object();
            foreach (KeyValuePair<string, ProfileConfig> profile in Profiles)
            {
                profiles.Set(profile.Key, JsonValue.Object().Set("sources", HolySheetConfig.SourcesToJson(profile.Value.Sources)));
            }

            root.Set("profiles", profiles);
            File.WriteAllText(path, root.ToValue().ToJson());
        }

        public static string EnsureDirectory(string baseDirectory)
        {
            string directory = Path.GetFullPath(Path.Combine(baseDirectory, RelativeDirectory));
            Directory.CreateDirectory(directory);
            string ignore = Path.Combine(directory, ".gitignore");
            if (!File.Exists(ignore))
            {
                File.WriteAllText(ignore, "*\n");
            }

            return directory;
        }

        private static string PathIn(string baseDirectory) => Path.GetFullPath(Path.Combine(baseDirectory, RelativePath));
    }

    public enum ProfileSelectedBy
    {
        None,

        Flag,

        Environment,

        LocalFile,

        ConfigDefault
    }

    public sealed class ProfileChoice
    {
        public ProfileChoice(string? name, bool isLocal, ProfileSelectedBy selectedBy, IReadOnlyList<SourceConfig> sources)
        {
            Name = name;
            IsLocal = isLocal;
            SelectedBy = selectedBy;
            Sources = sources;
        }

        public string? Name { get; }

        public bool IsLocal { get; }

        public ProfileSelectedBy SelectedBy { get; }

        public IReadOnlyList<SourceConfig> Sources { get; }
    }

    public static class ProfileSelection
    {
        public const string EnvironmentVariable = "HOLYSHEET_PROFILE";

        public const string NameRule = "Use letters, digits, '-', '_' and '.'.";

        public static bool IsValidName(string name) =>
            name.Length > 0 && name.All(character => char.IsLetterOrDigit(character) || character is '-' or '_' or '.');

        public static ProfileChoice Choose(HolySheetConfig config, LocalProfiles local, string? requested, DiagnosticBag diagnostics) =>
            Choose(config, local, requested, System.Environment.GetEnvironmentVariable(EnvironmentVariable), diagnostics);

        public static ProfileChoice Choose(HolySheetConfig config, LocalProfiles local, string? requested, string? environment, DiagnosticBag diagnostics)
        {
            (string? name, ProfileSelectedBy by) = Pick(config, local, requested, environment);
            if (string.IsNullOrEmpty(name))
            {
                return new ProfileChoice(null, false, by, config.Sources);
            }

            bool isLocal = local.Profiles.TryGetValue(name, out ProfileConfig? profile);
            if (!isLocal && !config.Profiles.TryGetValue(name, out profile))
            {
                diagnostics.AddError("config", $"The profile '{name}' does not exist. {Describe(config, local)}", "Pick one with --profile <name>, or run 'holysheet profile use <name>'.");
                return new ProfileChoice(null, false, ProfileSelectedBy.None, config.Sources);
            }

            if (profile!.Sources.Count == 0)
            {
                diagnostics.AddError("config", $"The profile '{name}' has no source.", "Add an entry to the profile's \"sources\", or remove the profile.");
                return new ProfileChoice(null, false, ProfileSelectedBy.None, config.Sources);
            }

            return new ProfileChoice(name, isLocal, by, profile.Sources);
        }

        public static IReadOnlyList<string> Names(HolySheetConfig config, LocalProfiles local) =>
            local.Profiles.Keys.Concat(config.Profiles.Keys).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToList();

        private static string Describe(HolySheetConfig config, LocalProfiles local)
        {
            IReadOnlyList<string> names = Names(config, local);
            return names.Count == 0 ? "No profile is defined." : "Available profiles: " + string.Join(", ", names) + ".";
        }

        private static (string? Name, ProfileSelectedBy By) Pick(HolySheetConfig config, LocalProfiles local, string? requested, string? environment)
        {
            if (!string.IsNullOrWhiteSpace(requested))
            {
                return (requested!.Trim(), ProfileSelectedBy.Flag);
            }

            if (!string.IsNullOrWhiteSpace(environment))
            {
                return (environment!.Trim(), ProfileSelectedBy.Environment);
            }

            if (local.Selected != null)
            {
                return (local.Selected.Trim(), ProfileSelectedBy.LocalFile);
            }

            if (!string.IsNullOrWhiteSpace(config.DefaultProfile))
            {
                return (config.DefaultProfile!.Trim(), ProfileSelectedBy.ConfigDefault);
            }

            return (null, ProfileSelectedBy.None);
        }
    }
}
