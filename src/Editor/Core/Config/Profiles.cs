#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HolySheet.Core.Sources;

namespace HolySheet.Core.Config
{
    public sealed class ProfileConfig
    {
        public const string SourcesSection = "sources";

        public static readonly IReadOnlyList<string> SectionNames = new[] { SourcesSection, "output", "codegen", "sheet", "csv", "signing", "build" };

        public ProfileConfig(JsonObject sections)
        {
            Sections = sections;
        }

        public JsonObject Sections { get; }

        internal JsonValue ToJsonValue()
        {
            JsonObject sections = Sections.Clone();
            if (sections.GetArray(SourcesSection) is { } sources)
            {
                foreach (JsonValue source in sources)
                {
                    JsonObject? auth = source.AsObject?.GetObject("auth");
                    if (auth?["oauthClient"] is { Kind: not JsonKind.Null } client)
                        auth.Set("oauthClient", GoogleOAuthClient.Parse(client.ToJson(false)).ToJsonValue());
                }
            }
            return sections.ToValue();
        }

        public static ProfileConfig FromSources(IEnumerable<SourceConfig> sources) =>
            new(JsonValue.Object().Set(SourcesSection, HolySheetConfig.SourcesToJson(sources)));

        public static ProfileConfig FromSettings(HolySheetConfig settings) => new(settings.ToSections(keepEmptySigning: true));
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
                        result.Profiles[member.Key] = new ProfileConfig(profile);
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
                profiles.Set(profile.Key, profile.Value.ToJsonValue());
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
        public ProfileChoice(string? name, bool isLocal, ProfileSelectedBy selectedBy, HolySheetConfig settings)
        {
            Name = name;
            IsLocal = isLocal;
            SelectedBy = selectedBy;
            Settings = settings;
        }

        public string? Name { get; }

        public bool IsLocal { get; }

        public ProfileSelectedBy SelectedBy { get; }

        public HolySheetConfig Settings { get; }
    }

    public sealed class ProfileEntry
    {
        public ProfileEntry(string name, bool isLocal, ProfileConfig profile, HolySheetConfig? settings, string? error)
        {
            Name = name;
            IsLocal = isLocal;
            Profile = profile;
            Settings = settings;
            Error = error;
        }

        public string Name { get; }

        public bool IsLocal { get; }

        public ProfileConfig Profile { get; }

        public ProfileReference Reference => new(IsLocal ? "local" : "shared", Name);

        public HolySheetConfig? Settings { get; }

        public string? Error { get; }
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

        public const string ReservedName = "Default";

        public const string NewNamePrefix = "Profile";

        public static bool IsValidName(string name) =>
            name.Length > 0 && name.All(character => char.IsLetterOrDigit(character) || character is '-' or '_' or '.');

        public static ProfileChoice Choose(HolySheetConfig config, LocalProfiles local, string? requested, DiagnosticBag diagnostics) =>
            Choose(config, local, requested, System.Environment.GetEnvironmentVariable(EnvironmentVariable), diagnostics);

        public static ProfileChoice Choose(HolySheetConfig config, LocalProfiles local, string? requested, string? environment, DiagnosticBag diagnostics)
        {
            (string? name, ProfileSelectedBy by) = Pick(config, local, requested, environment);
            if (string.IsNullOrEmpty(name))
            {
                return new ProfileChoice(null, false, by, config);
            }

            bool isLocal = local.Profiles.TryGetValue(name, out ProfileConfig? profile);
            if (!isLocal && !config.Profiles.TryGetValue(name, out profile))
            {
                diagnostics.AddError("config", $"The profile '{name}' does not exist. {Describe(config, local)}", "Pick one with --profile <name>, or run 'holysheet profile use <name>'.");
                return new ProfileChoice(null, false, ProfileSelectedBy.None, config);
            }

            HolySheetConfig? settings = Read(config, local, new ProfileReference(isLocal ? "local" : "shared", name), out string? unreadable);
            if (settings == null)
            {
                diagnostics.AddError("config", unreadable!, UnreadableHint);
                return new ProfileChoice(null, false, ProfileSelectedBy.None, config);
            }

            if (settings.Sources.Count == 0)
            {
                diagnostics.AddError("config", $"The profile '{name}' has no source.", "Add an entry to the profile's \"sources\", or remove the profile.");
                return new ProfileChoice(null, false, ProfileSelectedBy.None, config);
            }

            return new ProfileChoice(name, isLocal, by, settings);
        }

        public static IReadOnlyList<string> Names(HolySheetConfig config, LocalProfiles local) =>
            local.Profiles.Keys.Concat(config.Profiles.Keys).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToList();

        public static string FreeName(HolySheetConfig config, LocalProfiles local)
        {
            IReadOnlyList<string> taken = Names(config, local);
            int number = 1;
            while (taken.Contains(NewNamePrefix + number))
            {
                number++;
            }

            return NewNamePrefix + number;
        }

        public static ProfileListing List(HolySheetConfig config, LocalProfiles local) =>
            List(config, local, System.Environment.GetEnvironmentVariable(EnvironmentVariable));

        public static ProfileListing ListAll(HolySheetConfig config, LocalProfiles local) =>
            List(config, local, System.Environment.GetEnvironmentVariable(EnvironmentVariable), includeShadowed: true);

        public static ProfileListing List(HolySheetConfig config, LocalProfiles local, string? environment, bool includeShadowed = false)
        {
            var diagnostics = new DiagnosticBag();
            ProfileChoice choice = Choose(config, local, null, environment, diagnostics);
            string? error = diagnostics.Items.Count > 0 ? diagnostics.Items[0].Message : null;
            var entries = new List<ProfileEntry>();
            foreach (ProfileReference reference in ProfileInheritance.References(config, local).OrderBy(item => item.Name, StringComparer.Ordinal).ThenBy(item => item.Scope))
            {
                if (!includeShadowed && !reference.IsLocal && local.Profiles.ContainsKey(reference.Name!)) continue;
                ProfileConfig profile = ProfileInheritance.Get(config, local, reference);
                HolySheetConfig? settings = Read(config, local, reference, out string? unreadable);
                entries.Add(new ProfileEntry(reference.Name!, reference.IsLocal, profile, settings, unreadable));
            }

            return new ProfileListing(choice.Name, choice.SelectedBy, error, entries);
        }

        public static HolySheetConfig? SettingsOf(HolySheetConfig config, LocalProfiles local, string? name, DiagnosticBag diagnostics)
        {
            if (name == null)
            {
                return config;
            }

            ProfileReference reference = ProfileInheritance.ReferenceOf(config, local, name);
            if (!(reference.IsLocal ? local.Profiles : config.Profiles).ContainsKey(reference.Name!))
            {
                diagnostics.AddError("config", $"The profile '{reference.Name}' does not exist. {Describe(config, local)}", "Pick one of the listed profiles.");
                return null;
            }
            HolySheetConfig? settings = Read(config, local, reference, out string? unreadable);
            if (settings == null)
            {
                diagnostics.AddError("config", unreadable!, UnreadableHint);
            }

            return settings;
        }

        public static bool IsReserved(string name) => string.Equals(name, ReservedName, StringComparison.OrdinalIgnoreCase);

        internal const string UnreadableHint = "Fix the profile's sections in holysheet.json or .holysheet/local/profiles.json, or remove the profile.";

        internal static HolySheetConfig? Read(HolySheetConfig config, string name, ProfileConfig profile, out string? error) =>
            Read(config, new LocalProfiles(), new ProfileReference("shared", name), out error);

        internal static HolySheetConfig? Read(HolySheetConfig config, LocalProfiles local, ProfileReference reference, out string? error)
        {
            try
            {
                error = null;
                return ProfileInheritance.Resolve(config, local, reference);
            }
            catch (JsonFormatException exception)
            {
                error = $"The profile '{reference.Name}' cannot be read: {exception.Message}";
                return null;
            }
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

            ProfileReference target = ProfileInheritance.ReferenceOf(config, local, name);
            if (target.Scope == "shared" && local.Profiles.ContainsKey(target.Name!))
            {
                diagnostics.AddError("config", $"The shared profile '{target.Name}' is shadowed by a local profile.", "Rename the local profile to use the shared profile directly.");
                return false;
            }
            name = target.Name!;

            if (!ProfileSelection.Names(config, local).Contains(name))
            {
                diagnostics.AddError("config", $"The profile '{name}' does not exist. {ProfileSelection.Describe(config, local)}", "Pick one of the listed profiles.");
                return false;
            }

            local.Selected = name;
            return true;
        }

        public static bool Add(HolySheetConfig config, LocalProfiles local, string name, bool isLocal, ProfileConfig sections, DiagnosticBag diagnostics)
        {
            if (!CheckNewName(config, local, name, diagnostics))
            {
                return false;
            }

            var profile = new ProfileConfig(sections.Sections.Clone());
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

        public static bool Replace(HolySheetConfig config, LocalProfiles local, string name, HolySheetConfig settings, DiagnosticBag diagnostics)
        {
            ProfileReference target = ProfileInheritance.ReferenceOf(config, local, name);
            name = target.Name!;
            bool isLocal = target.IsLocal;
            if (!(isLocal ? local.Profiles : config.Profiles).TryGetValue(name, out ProfileConfig? existing))
            {
                diagnostics.AddError("config", $"The profile '{name}' does not exist. {ProfileSelection.Describe(config, local)}", "Pick one of the listed profiles.");
                return false;
            }

            var reference = new ProfileReference(isLocal ? "local" : "shared", name);
            if (ProfileInheritance.Get(config, local, reference).Sections[ProfileInheritance.ParentKey] != null)
                return ProfileInheritance.UpdateSettings(config, local, reference, settings, diagnostics);

            ProfileConfig profile = ProfileConfig.FromSettings(settings);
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

        public static bool Rename(HolySheetConfig config, LocalProfiles local, string name, string newName, DiagnosticBag diagnostics)
        {
            ProfileReference target = ProfileInheritance.ReferenceOf(config, local, name);
            name = target.Name!;
            bool isLocal = target.IsLocal;
            if (!(isLocal ? local.Profiles : config.Profiles).TryGetValue(name, out ProfileConfig? existing))
            {
                diagnostics.AddError("config", $"The profile '{name}' does not exist. {ProfileSelection.Describe(config, local)}", "Pick one of the listed profiles.");
                return false;
            }

            if (!CheckNewName(config, local, newName, diagnostics))
            {
                return false;
            }

            SortedDictionary<string, ProfileConfig> store = isLocal ? local.Profiles : config.Profiles;
            store.Remove(name);
            store[newName] = existing!;
            ProfileInheritance.RenameReferences(config, local,
                new ProfileReference(isLocal ? "local" : "shared", name), new ProfileReference(isLocal ? "local" : "shared", newName));
            if (local.Selected == name && (isLocal || !local.Profiles.ContainsKey(name)))
            {
                local.Selected = newName;
            }

            if (!isLocal && config.DefaultProfile == name)
            {
                config.DefaultProfile = newName;
            }

            return true;
        }

        private static bool CheckNewName(HolySheetConfig config, LocalProfiles local, string name, DiagnosticBag diagnostics)
        {
            if (!ProfileSelection.IsValidName(name))
            {
                diagnostics.AddError("config", $"The profile name '{name}' is not valid. {ProfileSelection.NameRule}", "Pick another name.");
                return false;
            }

            if (ProfileSelection.IsReserved(name))
            {
                diagnostics.AddError("config", $"The profile name '{name}' is reserved: the top level of holysheet.json is the Default profile.", "Pick another name.");
                return false;
            }

            if (local.Profiles.ContainsKey(name) || config.Profiles.ContainsKey(name))
            {
                diagnostics.AddError("config", $"The profile '{name}' already exists. Remove it first, or pick another name.", "Pick another name.");
                return false;
            }

            return true;
        }

        public static bool Remove(HolySheetConfig config, LocalProfiles local, string name, DiagnosticBag diagnostics)
        {
            ProfileReference reference = ProfileInheritance.ReferenceOf(config, local, name);
            name = reference.Name!;
            List<ProfileReference> children = ProfileInheritance.Children(config, local, reference).ToList();
            if (children.Count > 0)
            {
                diagnostics.AddError("config", $"The profile '{name}' is inherited by {string.Join(", ", children.Select(child => child.Key))}.", "Change or detach the child profiles before removing their parent.");
                return false;
            }

            bool wasLocal = reference.IsLocal;
            if (!(wasLocal ? local.Profiles : config.Profiles).Remove(name))
            {
                diagnostics.AddError("config", $"The profile '{name}' does not exist. {ProfileSelection.Describe(config, local)}", "Pick one of the listed profiles.");
                return false;
            }

            if (local.Selected == name && (wasLocal || !local.Profiles.ContainsKey(name)))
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
