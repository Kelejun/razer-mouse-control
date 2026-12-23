using System.Globalization;
using System.Text.Json;

namespace RazerMouseControl.Services;

public sealed record LanguageOption(string Code, string DisplayName);

public sealed class LocalizationService
{
    private readonly string _localesDir;
    private readonly Dictionary<string, Dictionary<string, string>> _packs = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _active = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _fallback = new(StringComparer.OrdinalIgnoreCase);

    public event Action? LanguageChanged;

    public string ActiveLanguageCode { get; private set; } = "en";
    public string ConfiguredLanguage { get; private set; } = "auto";

    public LocalizationService(string? localesDirectory = null)
    {
        _localesDir = localesDirectory ?? Path.Combine(AppContext.BaseDirectory, "Locales");
        LoadAllPacks();
    }

    public IReadOnlyList<LanguageOption> GetAvailableLanguages()
    {
        var list = new List<LanguageOption>(_packs.Count);
        foreach (var (code, dict) in _packs.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            var name = dict.TryGetValue("meta.name", out var n) && !string.IsNullOrWhiteSpace(n) ? n : code;
            list.Add(new LanguageOption(code, name));
        }
        return list;
    }

    public void ApplyLanguage(string? configuredCode)
    {
        ConfiguredLanguage = string.IsNullOrWhiteSpace(configuredCode) ? "auto" : configuredCode.Trim();
        var resolved = ResolveCode(ConfiguredLanguage);
        ActiveLanguageCode = resolved;
        _active = _packs.TryGetValue(resolved, out var pack) ? pack : _fallback;
        LanguageChanged?.Invoke();
    }

    public string Get(string key)
    {
        if (_active.TryGetValue(key, out var val))
            return val;
        if (_fallback.TryGetValue(key, out var fb))
            return fb;
        return key;
    }

    public string Format(string key, params object[] args)
    {
        var template = Get(key);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    private void LoadAllPacks()
    {
        _packs.Clear();
        if (!Directory.Exists(_localesDir))
            return;

        foreach (var file in Directory.EnumerateFiles(_localesDir, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var code = Path.GetFileNameWithoutExtension(file);
                var json = File.ReadAllText(file);
                var data = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                if (data is { Count: > 0 })
                {
                    _packs[code] = new Dictionary<string, string>(data, StringComparer.OrdinalIgnoreCase);
                }
            }
            catch
            {
                // Ignore malformed drop-in locale files; keep valid packs usable.
            }
        }

        if (_packs.TryGetValue("en", out var en))
            _fallback = en;
        else if (_packs.Count > 0)
            _fallback = _packs.Values.First();
    }

    private string ResolveCode(string configured)
    {
        if (!string.Equals(configured, "auto", StringComparison.OrdinalIgnoreCase))
        {
            var matched = MatchPack(configured);
            if (matched != null)
                return matched;
        }

        var ui = CultureInfo.CurrentUICulture;
        return MatchPack(ui.Name)
            ?? MatchPack(ui.TwoLetterISOLanguageName)
            ?? (_packs.ContainsKey("en") ? "en" : (_packs.Keys.FirstOrDefault() ?? "en"));
    }

    private string? MatchPack(string candidate)
    {
        if (_packs.ContainsKey(candidate))
            return _packs.Keys.First(k => string.Equals(k, candidate, StringComparison.OrdinalIgnoreCase));

        var prefix = candidate.Split('-')[0];
        if (string.Equals(prefix, "zh", StringComparison.OrdinalIgnoreCase))
        {
            if (_packs.ContainsKey("zh-CN"))
                return "zh-CN";
        }

        return _packs.Keys.FirstOrDefault(k =>
            k.StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(k, prefix, StringComparison.OrdinalIgnoreCase));
    }
}
