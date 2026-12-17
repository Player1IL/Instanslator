namespace Instanslator.Core.Text;

/// <summary>Facts about languages that layout and display depend on.</summary>
public static class LanguageInfo
{
    private static readonly HashSet<string> RightToLeft = new(StringComparer.OrdinalIgnoreCase) { "he", "ar", "fa", "ur", "yi", "ps", "sd", "ug" };

    public static bool IsRightToLeft(string language) => RightToLeft.Contains(language);
}
