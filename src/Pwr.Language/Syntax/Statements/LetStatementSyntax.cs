using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Statements;

public sealed class LetStatementSyntax(
    SyntaxToken letKeyword,
    SyntaxToken variable,
    SyntaxToken colon,
    SyntaxToken type,
    SyntaxToken equals,
    ExpressionSyntax initializer) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.LetStatement;

    public override TextSpan Span => TextSpan.FromBounds(LetKeyword.Span.Start, Initializer.Span.End);

    public SyntaxToken LetKeyword { get; } = letKeyword;
    public SyntaxToken Variable { get; } = variable;
    public SyntaxToken Colon { get; } = colon;
    public SyntaxToken Type { get; } = type;
    public SyntaxToken EqualsToken { get; } = equals;
    public ExpressionSyntax Initializer { get; } = initializer;
}
