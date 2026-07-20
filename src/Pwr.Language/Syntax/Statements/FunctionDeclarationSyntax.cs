using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Statements;

public sealed class TypeConstraintSyntax(
    SyntaxToken openBracket,
    SyntaxToken name,
    SyntaxToken closeBracket) : SyntaxNode
{
    public override SyntaxKind Kind => SyntaxKind.TypeConstraint;

    public override TextSpan Span => TextSpan.FromBounds(OpenBracket.Span.Start, CloseBracket.Span.End);

    public SyntaxToken OpenBracket { get; } = openBracket;

    public SyntaxToken Name { get; } = name;

    public SyntaxToken CloseBracket { get; } = closeBracket;
}

public sealed class ParameterSyntax(
    IReadOnlyList<AttributeSyntax> attributes,
    TypeConstraintSyntax? typeConstraint,
    SyntaxToken variable,
    SyntaxToken? equalsToken,
    ExpressionSyntax? defaultValue) : SyntaxNode
{
    public override SyntaxKind Kind => SyntaxKind.Parameter;

    public override TextSpan Span => TextSpan.FromBounds(
        Attributes.Count > 0 ? Attributes[0].Span.Start : TypeConstraint?.Span.Start ?? Variable.Span.Start,
        DefaultValue?.Span.End ?? Variable.Span.End);

    public IReadOnlyList<AttributeSyntax> Attributes { get; } = attributes;

    public TypeConstraintSyntax? TypeConstraint { get; } = typeConstraint;

    public SyntaxToken Variable { get; } = variable;

    public SyntaxToken? EqualsToken { get; } = equalsToken;

    public ExpressionSyntax? DefaultValue { get; } = defaultValue;
}

public sealed class ParamBlockSyntax(
    SyntaxToken paramKeyword,
    SyntaxToken openParenthesis,
    IReadOnlyList<ParameterSyntax> parameters,
    SyntaxToken closeParenthesis) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.ParamBlock;

    public override TextSpan Span => TextSpan.FromBounds(ParamKeyword.Span.Start, CloseParenthesis.Span.End);

    public SyntaxToken ParamKeyword { get; } = paramKeyword;

    public SyntaxToken OpenParenthesis { get; } = openParenthesis;

    public IReadOnlyList<ParameterSyntax> Parameters { get; } = parameters;

    public SyntaxToken CloseParenthesis { get; } = closeParenthesis;
}

public sealed class BlockStatementSyntax(
    SyntaxToken openBrace,
    IReadOnlyList<StatementSyntax> statements,
    SyntaxToken closeBrace) : SyntaxNode
{
    public override SyntaxKind Kind => SyntaxKind.BlockStatement;

    public override TextSpan Span => TextSpan.FromBounds(OpenBrace.Span.Start, CloseBrace.Span.End);

    public SyntaxToken OpenBrace { get; } = openBrace;

    public IReadOnlyList<StatementSyntax> Statements { get; } = statements;

    public SyntaxToken CloseBrace { get; } = closeBrace;
}

public sealed class FunctionDeclarationSyntax(
    SyntaxToken functionKeyword,
    SyntaxToken name,
    SyntaxToken? openParenthesis,
    IReadOnlyList<ParameterSyntax> parameters,
    SyntaxToken? closeParenthesis,
    BlockStatementSyntax body) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.FunctionDeclaration;

    public override TextSpan Span => TextSpan.FromBounds(FunctionKeyword.Span.Start, Body.Span.End);

    public SyntaxToken FunctionKeyword { get; } = functionKeyword;

    public SyntaxToken Name { get; } = name;

    public SyntaxToken? OpenParenthesis { get; } = openParenthesis;

    public IReadOnlyList<ParameterSyntax> Parameters { get; } = parameters;

    public SyntaxToken? CloseParenthesis { get; } = closeParenthesis;

    public BlockStatementSyntax Body { get; } = body;
}
