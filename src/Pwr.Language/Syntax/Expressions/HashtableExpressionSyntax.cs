using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Expressions;

public sealed record HashtableEntrySyntax(SyntaxToken Key, SyntaxToken EqualsToken, ExpressionSyntax Value);

public sealed class HashtableExpressionSyntax(
    SyntaxToken openToken,
    IReadOnlyList<HashtableEntrySyntax> entries,
    SyntaxToken closeToken) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.HashtableExpression;

    public override TextSpan Span => TextSpan.FromBounds(OpenToken.Span.Start, CloseToken.Span.End);

    public SyntaxToken OpenToken { get; } = openToken;

    public IReadOnlyList<HashtableEntrySyntax> Entries { get; } = entries;

    public SyntaxToken CloseToken { get; } = closeToken;
}
