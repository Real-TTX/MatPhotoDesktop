using System.Globalization;
using System.Runtime.CompilerServices;

namespace MatPhoto.Tests;

/// <summary>The tests read the German texts, on a German computer and on the English runners of CI alike (MatDesign docs/LANGUAGES.md, section 6).</summary>
internal static class GermanTexts
{
    [ModuleInitializer]
    internal static void Pin()
    {
        var german = CultureInfo.GetCultureInfo("de-DE");
        CultureInfo.DefaultThreadCurrentUICulture = german;
        CultureInfo.CurrentUICulture = german;
        // the formats of the tests are German too (a German program on a US system writes 29.99: the tests compare 29,99)
        CultureInfo.DefaultThreadCurrentCulture = german;
        CultureInfo.CurrentCulture = german;
    }

    /// <summary>The program in English until the end of the using (the core tests run one after the other): what an English program shows.</summary>
    internal static IDisposable English()
    {
        var english = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.DefaultThreadCurrentUICulture = english;
        CultureInfo.CurrentUICulture = english;
        return new Restore();
    }

    private sealed class Restore : IDisposable
    {
        public void Dispose() => Pin();
    }
}
