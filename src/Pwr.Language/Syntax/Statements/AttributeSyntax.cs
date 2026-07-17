using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Statements;

public sealed class AttributeSyntax(
    SyntaxToken openBracket, SyntaxToken name,
    SyntaxToken? openParenthesis, IReadOnlyList<ExpressionSyntax> arguments,
    SyntaxToken? closeParenthesis, SyntaxToken closeBracket) : SyntaxNode
{
    public override SyntaxKind Kind => SyntaxKind.Attribute;
    public override TextSpan Span => TextSpan.FromBounds(OpenBracket.Span.Start, CloseBracket.Span.End);
    public SyntaxToken OpenBracket { get; } = openBracket;
    public SyntaxToken Name { get; } = name;
    public SyntaxToken? OpenParenthesis { get; } = openParenthesis;
    public IReadOnlyList<ExpressionSyntax> Arguments { get; } = arguments;
    public SyntaxToken? CloseParenthesis { get; } = closeParenthesis;
    public SyntaxToken CloseBracket { get; } = closeBracket;
}

public sealed class AttributeStatementSyntax(AttributeSyntax attribute) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.AttributeStatement;
    public override TextSpan Span => Attribute.Span;
    public AttributeSyntax Attribute { get; } = attribute;
}
