namespace KerkenezMusic.Core.Languages;

public abstract class BaseLanguage : ILanguage
{
    public abstract string Code { get; }
    public abstract string Name { get; }
    public abstract string EnglishName { get; }
    public virtual string FlagEmoji => "";

    protected readonly Dictionary<string, string> _translations = new(StringComparer.OrdinalIgnoreCase);

    protected BaseLanguage()
    {
        InitTranslations();
    }

    protected abstract void InitTranslations();

    protected void Set(string key, string value) => _translations[key] = value;

    public virtual string GetString(string key)
        => _translations.TryGetValue(key, out var val) ? val : key;

    public bool HasString(string key) => _translations.ContainsKey(key);

    public IReadOnlyDictionary<string, string> GetAllStrings() => _translations;

    public override string ToString() => $"{FlagEmoji} {Name} ({Code})".Trim();
}
