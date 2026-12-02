using System;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Security;

namespace TokenMonitor;

enum UiLanguage { System, English, Russian }

static class UiText
{
    private static readonly ResourceManager Strings = new("TokenMonitor.Strings", typeof(UiText).Assembly);
    private static readonly string PreferenceFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Codex Live Monitor", "language.txt");
    private static readonly CultureInfo SystemCulture = CultureInfo.CurrentUICulture;
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    public static UiLanguage LanguageChoice { get; private set; }
    public static CultureInfo FormattingCulture => LanguageChoice switch
    {
        UiLanguage.English => English,
        UiLanguage.Russian => Russian,
        _ => SystemCulture.TwoLetterISOLanguageName == "ru" ? Russian : English
    };

    public static void Initialize(string? previewLanguage)
    {
        if (previewLanguage is not null)
        {
            LanguageChoice = Parse(previewLanguage);
            return;
        }

        try { LanguageChoice = Parse(File.ReadAllText(PreferenceFile).Trim()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { }
    }

    public static void SetLanguage(UiLanguage language)
    {
        LanguageChoice = language;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PreferenceFile)!);
            File.WriteAllText(PreferenceFile, language switch
            {
                UiLanguage.English => "en",
                UiLanguage.Russian => "ru",
                _ => "system"
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { }
    }

    private static UiLanguage Parse(string value) => value switch
    {
        "en" => UiLanguage.English,
        "ru" => UiLanguage.Russian,
        _ => UiLanguage.System
    };

    public static string T(string key) => Strings.GetString(key, FormattingCulture)
        ?? throw new MissingManifestResourceException(key);

    public static string T(string key, params object[] arguments) =>
        string.Format(FormattingCulture, T(key), arguments);

    public static string AlertText(UsageAlert? alert) => alert switch
    {
        UsageAlert.AwaitingUsage => T("AwaitingUsage"),
        UsageAlert.HighQuotaUsage => T("HighQuotaUsage"),
        UsageAlert.HighContext => T("HighContext"),
        UsageAlert.InputSpike => T("InputSpike"),
        _ => ""
    };
}
