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

        public string ToJson()
        {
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
            return root.ToValue().ToJson();
        }

        public void Save(string baseDirectory)
        {
            string path = PathIn(baseDirectory);
            EnsureDirectory(baseDirectory);
            File.WriteAllText(path, ToJson());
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

    public sealed class ProfileEntry
    {
        public ProfileEntry(string name, bool isLocal, ProfileConfig profile)
        {
            Name = name;
            IsLocal = isLocal;
            Profile = profile;
        }

        public string Name { get; }

        public bool IsLocal { get; }

        public ProfileConfig Profile { get; }
    }

    public sealed class ProfileListing
    {
        public ProfileListing(string? active, ProfileSelectedBy selectedBy, string? error, IReadOnlyList<ProfileEntry> entries)
        {
            Active = active;
            SelectedBy = selectedBy;
            Error = error;
            Entries = entries;
        }

        public string? Active { get; }

        public ProfileSelectedBy SelectedBy { get; }

        public string? Error { get; }

        public IReadOnlyList<ProfileEntry> Entries { get; }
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

        public static ProfileListing List(HolySheetConfig config, LocalProfiles local) =>
            List(config, local, System.Environment.GetEnvironmentVariable(EnvironmentVariable));

        public static ProfileListing List(HolySheetConfig config, LocalProfiles local, string? environment)
        {
            var diagnostics = new DiagnosticBag();
            ProfileChoice choice = Choose(config, local, null, environment, diagnostics);
            string? error = diagnostics.Items.Count > 0 ? diagnostics.Items[0].Message : null;
            var entries = new List<ProfileEntry>();
            foreach (string name in Names(config, local))
            {
                bool isLocal = local.Profiles.TryGetValue(name, out ProfileConfig? profile);
                if (!isLocal)
                {
                    profile = config.Profiles[name];
                }

                entries.Add(new ProfileEntry(name, isLocal, profile!));
            }

            return new ProfileListing(choice.Name, choice.SelectedBy, error, entries);
        }

        internal static string Describe(HolySheetConfig config, LocalProfiles local)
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

    public static class ProfileEdits
    {
        public static bool Use(HolySheetConfig config, LocalProfiles local, string? name, DiagnosticBag diagnostics)
        {
            if (name == null)
            {
                local.Selected = "";
                return true;
            }

            if (!ProfileSelection.Names(config, local).Contains(name))
            {
                diagnostics.AddError("config", $"The profile '{name}' does not exist. {ProfileSelection.Describe(config, local)}", "Pick one of the listed profiles.");
                return false;
            }

            local.Selected = name;
            return true;
        }

        public static bool Add(HolySheetConfig config, LocalProfiles local, string name, bool isLocal, IEnumerable<SourceConfig> sources, DiagnosticBag diagnostics)
        {
            if (!ProfileSelection.IsValidName(name))
            {
                diagnostics.AddError("config", $"The profile name '{name}' is not valid. {ProfileSelection.NameRule}", "Pick another name.");
                return false;
            }

            if (local.Profiles.ContainsKey(name) || config.Profiles.ContainsKey(name))
            {
                diagnostics.AddError("config", $"The profile '{name}' already exists. Remove it first, or pick another name.", "Pick another name.");
                return false;
            }

            var profile = new ProfileConfig();
            profile.Sources.AddRange(sources.Select(source => source.Clone()));
            if (isLocal)
            {
                local.Profiles[name] = profile;
            }
            else
            {
                config.Profiles[name] = profile;
            }

            return true;
        }

        public static bool SetSources(HolySheetConfig config, LocalProfiles local, string name, IEnumerable<SourceConfig> sources, DiagnosticBag diagnostics)
        {
            if (!local.Profiles.TryGetValue(name, out ProfileConfig? profile) && !config.Profiles.TryGetValue(name, out profile))
            {
                diagnostics.AddError("config", $"The profile '{name}' does not exist. {ProfileSelection.Describe(config, local)}", "Pick one of the listed profiles.");
                return false;
            }

            List<SourceConfig> copies = sources.Select(source => source.Clone()).ToList();
            profile!.Sources.Clear();
            profile.Sources.AddRange(copies);
            return true;
        }

        public static bool Remove(HolySheetConfig config, LocalProfiles local, string name, DiagnosticBag diagnostics)
        {
            bool wasLocal = local.Profiles.Remove(name);
            if (!wasLocal && !config.Profiles.Remove(name))
            {
                diagnostics.AddError("config", $"The profile '{name}' does not exist. {ProfileSelection.Describe(config, local)}", "Pick one of the listed profiles.");
                return false;
            }

            if (local.Selected == name)
            {
                local.Selected = null;
            }

            if (!wasLocal && config.DefaultProfile == name)
            {
                config.DefaultProfile = null;
            }

            return true;
        }
    }
}
