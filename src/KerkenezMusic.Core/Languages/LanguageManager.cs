using System.Reflection;

namespace KerkenezMusic.Core.Languages;

public sealed class LanguageChangedEventArgs : EventArgs
{
    public ILanguage Language { get; }
    public LanguageChangedEventArgs(ILanguage language) => Language = language;
}

public sealed class LanguageManager
{
    private static readonly Lazy<LanguageManager> _lazy = new(() => new LanguageManager());
    public static LanguageManager Instance => _lazy.Value;

    private readonly Dictionary<string, ILanguage> _languages = new(StringComparer.OrdinalIgnoreCase);
    private ILanguage _current = null!;
    private ILanguage _fallback = null!;

    public event EventHandler<LanguageChangedEventArgs>? LanguageChanged;

    private LanguageManager()
    {
        DiscoverLanguages();
    }

    private void DiscoverLanguages()
    {
        var iface = typeof(ILanguage);
        var asm = Assembly.GetExecutingAssembly();
        try
        {
            foreach (var t in asm.GetTypes().Where(t => iface.IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract))
            {
                try
                {
                    if (Activator.CreateInstance(t) is ILanguage lang && !string.IsNullOrWhiteSpace(lang.Code))
                    {
                        _languages[lang.Code] = lang;
                    }
                }
                catch { }
            }
        }
        catch { }

        if (!_languages.ContainsKey("en"))
            _languages["en"] = new EnglishLanguage();

        _fallback = _languages["en"];
        _current = _fallback;
    }

    public IReadOnlyList<ILanguage> AvailableLanguages => _languages.Values.OrderBy(l => l.Name).ToList();
    public ILanguage CurrentLanguage => _current;

    public void InitializeFromCultureOrConfig(string? configuredCode)
    {
        string code = configuredCode ?? "";
        if (string.IsNullOrWhiteSpace(code))
        {
            string sys = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            code = _languages.ContainsKey(sys) ? sys : "en";
        }
        SetLanguage(code);
    }

    public void SetLanguage(string? code)
    {
        ILanguage target = !string.IsNullOrWhiteSpace(code) && _languages.TryGetValue(code, out var found)
            ? found
            : _fallback;

        if (_current.Code != target.Code)
        {
            _current = target;
            LanguageChanged?.Invoke(this, new LanguageChangedEventArgs(target));
        }
    }

    public string Get(string key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        if (_current.HasString(key)) return _current.GetString(key);
        if (_fallback.HasString(key)) return _fallback.GetString(key);
        return key;
    }

    public string Format(string key, params object[] args)
    {
        string fmt = Get(key);
        try { return string.Format(fmt, args); }
        catch { return fmt; }
    }
}
