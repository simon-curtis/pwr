using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Expressions;

/// <summary>
/// Represents an expression omitted from otherwise recognizable syntax. The
/// zero-width node lets later statements remain structurally independent.
/// </summary>
public sealed class MissingExpressionSyntax(TextSpan span) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.MissingExpression;

    public override TextSpan Span { get; } = span;
}
