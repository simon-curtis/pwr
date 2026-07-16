namespace Pwr.Language;

public sealed record LanguageOptions(LanguageMode Mode)
{
    public static LanguageOptions PowerShell { get; } = new(LanguageMode.PowerShell);

    public static LanguageOptions Typed { get; } = new(LanguageMode.TypedPwr);
}
