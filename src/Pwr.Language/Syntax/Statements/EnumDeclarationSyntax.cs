using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Statements;

public sealed class EnumMemberSyntax(
    SyntaxToken name,
    SyntaxToken? equalsToken,
    ExpressionSyntax? value) : SyntaxNode
{
    public override SyntaxKind Kind => SyntaxKind.EnumMember;
    public override TextSpan Span => TextSpan.FromBounds(Name.Span.Start, Value?.Span.End ?? Name.Span.End);
    public SyntaxToken Name { get; } = name;
    public SyntaxToken? EqualsToken { get; } = equalsToken;
    public ExpressionSyntax? Value { get; } = value;
}

public sealed class EnumDeclarationSyntax(
    SyntaxToken enumKeyword,
    SyntaxToken name,
    SyntaxToken? colonToken,
    SyntaxToken? underlyingType,
    SyntaxToken openBrace,
    IReadOnlyList<EnumMemberSyntax> members,
    SyntaxToken closeBrace) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.EnumDeclaration;
    public override TextSpan Span => TextSpan.FromBounds(EnumKeyword.Span.Start, CloseBrace.Span.End);
    public SyntaxToken EnumKeyword { get; } = enumKeyword;
    public SyntaxToken Name { get; } = name;
    public SyntaxToken? ColonToken { get; } = colonToken;
    public SyntaxToken? UnderlyingType { get; } = underlyingType;
    public SyntaxToken OpenBrace { get; } = openBrace;
    public IReadOnlyList<EnumMemberSyntax> Members { get; } = members;
    public SyntaxToken CloseBrace { get; } = closeBrace;
}
