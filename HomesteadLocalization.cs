using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace Homestead;

internal static class HomesteadLocalization
{
    private static bool _loaded;
    private static string _currentLanguage = "English";
    internal static string CurrentLanguage => _currentLanguage;
    private static ManualLogSource? _logger;
    private static readonly Dictionary<string, Dictionary<string, string>> LoadedTranslations = new(StringComparer.OrdinalIgnoreCase);

    public static void Load(ManualLogSource logger)
    {
        _logger = logger;
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        AddEmbeddedYaml("English");
        AddEmbeddedYaml("Korean");
        AddExternalYamlFiles();
        if (Localization.m_instance != null) Apply(Localization.m_instance, Localization.m_instance.GetSelectedLanguage());
    }

    internal static string ConfigId(string value) =>
        new string(value.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    // Read literal text so prefab tokens such as $piece_forge survive in tooltips.
    internal static string ConfigText(string key, string fallback)
    {
        if (TryGetLoadedText(_currentLanguage, key, out string text) && !string.IsNullOrWhiteSpace(text))
            return text;
        return TryGetLoadedText("English", key, out text) && !string.IsNullOrWhiteSpace(text) ? text : fallback;
    }

    public static string Token(string key)
    {
        return key.StartsWith("$", StringComparison.Ordinal) ? key : "$" + key;
    }

    public static string Text(string key)
    {
        string token = Token(key);
        return Localization.m_instance != null ? Localization.m_instance.Localize(token) : GetLoadedText(key, token);
    }

    public static string Format(string key, params object[] args)
    {
        string template = Text(key);
        try
        {
            return string.Format(CultureInfo.InvariantCulture, template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    public static string MaybeLocalize(string value)
    {
        return Localization.m_instance != null ? Localization.m_instance.Localize(value) : GetLoadedText(value, value);
    }

    private static void AddEmbeddedYaml(string language)
    {
        string resourceSuffix = ".translations." + language + ".yml";
        Assembly assembly = Assembly.GetExecutingAssembly();
        string? resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith(resourceSuffix, StringComparison.Ordinal));
        if (resourceName == null)
        {
            _logger?.LogWarning($"Homestead localization resource not found: translations/{language}.yml");
            return;
        }

        using Stream? stream = assembly.GetManifestResourceStream(resourceName);
        if (stream == null)
        {
            _logger?.LogWarning($"Homestead localization resource could not be opened: {resourceName}");
            return;
        }

        using StreamReader reader = new(stream, Encoding.UTF8);
        AddYamlTranslations(language, reader.ReadToEnd(), $"embedded translations/{language}.yml");
    }

    private static void AddExternalYamlFiles()
    {
        // Load each translation layer once. A partial personal file only replaces its own keys.
        string config = Paths.ConfigPath;
        string? bundled = Path.GetDirectoryName(typeof(HomesteadPlugin).Assembly.Location);
        var files = new List<(string path, string language, int priority)>();
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(Paths.BepInExRootPath));
        while (pending.Count > 0)
        {
            DirectoryInfo directory = pending.Pop();
            try
            {
                string dir = directory.FullName;
                bool inConfig = dir.Equals(config, StringComparison.OrdinalIgnoreCase) ||
                                dir.StartsWith(config + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                int priority = inConfig ? 2 : dir.Equals(bundled, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                foreach (FileSystemInfo entry in directory.EnumerateFileSystemInfos())
                {
                    if (entry is DirectoryInfo child)
                    {
                        // Profiles may link plugins/config or their immediate packages. Avoid deeper link cycles.
                        if ((child.Attributes & FileAttributes.ReparsePoint) == 0 ||
                            child.FullName.Equals(config, StringComparison.OrdinalIgnoreCase) ||
                            child.FullName.Equals(Paths.PluginPath, StringComparison.OrdinalIgnoreCase) ||
                            dir.Equals(config, StringComparison.OrdinalIgnoreCase) ||
                            dir.Equals(Paths.PluginPath, StringComparison.OrdinalIgnoreCase))
                            pending.Push(child);
                    }
                    else if (TryGetExternalLanguage(entry.Name, out string language))
                        files.Add((entry.FullName, language, priority));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger?.LogWarning($"Could not scan '{directory.FullName}' for translations: {ex.Message}");
            }
        }

        foreach (var (file, language, _) in files.OrderBy(item => item.priority).ThenBy(item => item.path, StringComparer.Ordinal))
        {
            try
            {
                AddYamlTranslations(language, File.ReadAllText(file, Encoding.UTF8), file);
                _logger?.LogInfo($"Loaded external Homestead localization '{language}' from {file}");
            }
            catch (Exception ex)
            {
                _logger?.LogWarning($"Failed to load external Homestead localization '{file}': {ex.Message}");
            }
        }
    }

    private static bool TryGetExternalLanguage(string file, out string language)
    {
        language = "";
        string prefix = HomesteadPlugin.ModName + ".";
        if (!file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !(file.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        string fileName = Path.GetFileNameWithoutExtension(file);
        if (fileName.Length <= prefix.Length) return false;
        language = fileName.Substring(prefix.Length).Trim();
        return !string.IsNullOrWhiteSpace(language);
    }

    private static void AddYamlTranslations(string language, string yaml, string source)
    {
        Dictionary<string, string> translations = HomesteadYaml.Deserialize<Dictionary<string, string>>(yaml);
        Dictionary<string, string> validTranslations = new(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> pair in translations)
        {
            string key = pair.Key.TrimStart('$');
            if (string.IsNullOrWhiteSpace(key) || pair.Value == null ||
                (key.StartsWith("hs_cfg_", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(pair.Value)))
            {
                continue;
            }

            validTranslations[key] = pair.Value;
        }

        if (validTranslations.Count == 0)
        {
            _logger?.LogWarning($"Homestead localization '{source}' did not contain any valid translations.");
            return;
        }

        if (!LoadedTranslations.TryGetValue(language, out Dictionary<string, string> loaded))
        {
            loaded = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            LoadedTranslations[language] = loaded;
        }

        foreach (KeyValuePair<string, string> pair in validTranslations)
        {
            loaded[pair.Key] = pair.Value;
        }
    }

    private static string GetLoadedText(string keyOrToken, string fallback)
    {
        string key = keyOrToken.TrimStart('$');
        string language = UnityEngine.PlayerPrefs.GetString("language", "English");
        if (TryGetLoadedText(language, key, out string text) ||
            !language.Equals("English", StringComparison.OrdinalIgnoreCase) &&
            TryGetLoadedText("English", key, out text))
        {
            return text;
        }

        return fallback;
    }

    private static readonly AccessTools.FieldRef<Localization, Dictionary<string, string>> Words =
        AccessTools.FieldRefAccess<Localization, Dictionary<string, string>>("m_translations");

    private static void Apply(Localization localization, string language)
    {
        _currentLanguage = language;
        Dictionary<string, string> words = Words(localization);
        if (LoadedTranslations.TryGetValue("English", out var english))
            foreach (var pair in english) words[pair.Key] = pair.Value;
        if (LoadedTranslations.TryGetValue(language, out var selected))
            foreach (var pair in selected) words[pair.Key] = pair.Value;
        foreach (string name in LoadedTranslations.Keys)
            if (!localization.GetLanguages().Contains(name)) localization.GetLanguages().Add(name);
    }

    [HarmonyPatch(typeof(Localization), nameof(Localization.SetupLanguage))]
    private static class LanguagePatch
    {
        private static void Postfix(Localization __instance, string language) => Apply(__instance, language);
    }

    private static bool TryGetLoadedText(string language, string key, out string text)
    {
        text = "";
        return LoadedTranslations.TryGetValue(language, out Dictionary<string, string> translations) &&
               translations.TryGetValue(key, out text);
    }
}
