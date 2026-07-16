using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Expressions;

public sealed class NameExpressionSyntax(SyntaxToken identifier) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.NameExpression;

    public override TextSpan Span => Identifier.Span;

    public SyntaxToken Identifier { get; } = identifier;
}
