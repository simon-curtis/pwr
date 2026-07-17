namespace Pwr.Language.Syntax;

internal static class SyntaxFacts
{
    public static int GetUnaryPrecedence(SyntaxKind kind) => kind switch
    {
        SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.NotToken or
            SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken => 6,
        _ => 0,
    };

    public static int GetBinaryPrecedence(SyntaxKind kind) => kind switch
    {
        SyntaxKind.StarToken or SyntaxKind.SlashToken => 5,
        SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.RangeToken or
            SyntaxKind.JoinToken or SyntaxKind.FormatToken => 4,
        SyntaxKind.EqualsEqualsToken or SyntaxKind.NotEqualsToken or
            SyntaxKind.LessToken or SyntaxKind.LessOrEqualsToken or
            SyntaxKind.GreaterToken or SyntaxKind.GreaterOrEqualsToken or
            SyntaxKind.MatchToken or SyntaxKind.InToken or SyntaxKind.AsToken => 3,
        SyntaxKind.AndToken => 2,
        SyntaxKind.OrToken => 1,
        _ => 0,
    };
}
