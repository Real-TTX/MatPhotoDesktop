using System.Globalization;
using System.Runtime.CompilerServices;

namespace MatPhoto.UiTests;

/// <summary>
/// The windows of the tests speak German, on a German computer and on the English runners of CI alike (MatDesign docs/LANGUAGES.md, section 6): the language is applied here and
/// again by App.Initialize when the test app starts, which would otherwise follow the system. <c>MATPHOTO_TEST_SYSTEM_CULTURE=en-US</c> plays an English runner on any computer.
/// LanguageTests switches on its own.
/// </summary>
internal static class GermanTexts
{
    [ModuleInitializer]
    internal static void Pin()
    {
        if (Environment.GetEnvironmentVariable("MATPHOTO_TEST_SYSTEM_CULTURE") is { Length: > 0 } system)
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(system);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(system);
        }

        App.LanguageForTests = "de";
        App.ApplyLanguage("de");
    }
}
