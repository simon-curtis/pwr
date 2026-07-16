namespace Pwr.Language.Syntax;

internal static class SyntaxFacts
{
    public static int GetUnaryPrecedence(SyntaxKind kind) => kind switch
    {
        SyntaxKind.PlusToken or SyntaxKind.MinusToken => 3,
        _ => 0,
    };

    public static int GetBinaryPrecedence(SyntaxKind kind) => kind switch
    {
        SyntaxKind.StarToken or SyntaxKind.SlashToken => 2,
        SyntaxKind.PlusToken or SyntaxKind.MinusToken => 1,
        _ => 0,
    };
}
