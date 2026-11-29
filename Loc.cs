global using static FileCommander.Loc;

using System.Globalization;

namespace FileCommander;

/// <summary>
/// UI language support. The English text is the lookup key, so untranslated text simply stays English.
/// German strings live in LocStrings.cs (generated from the translation table).
/// </summary>
public static class Loc
{
    /// <summary>"en" or "de". Set once at startup (the language change takes effect after a restart).</summary>
    public static string Language { get; set; } = "en";

    public static bool German => Language == "de";

    /// <summary>Translates an English UI string.</summary>
    public static string Tr(string en) =>
        German && LocStrings.De.TryGetValue(en, out var de) ? de : en;

    /// <summary>Translates a format string and fills its {0}, {1}, ... placeholders.</summary>
    public static string Fmt(string en, params object[] args) => string.Format(Tr(en), args);

    /// <summary>"de" when Windows runs in German, otherwise "en".</summary>
    public static string Detect() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? "de" : "en";
}
