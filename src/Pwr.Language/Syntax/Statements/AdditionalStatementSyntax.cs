using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Statements;

public sealed class UsingStatementSyntax(
    SyntaxToken usingKeyword,
    SyntaxToken? directiveKind,
    SyntaxToken name) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.UsingStatement;
    public override TextSpan Span => TextSpan.FromBounds(UsingKeyword.Span.Start, Name.Span.End);
    public SyntaxToken UsingKeyword { get; } = usingKeyword;
    public SyntaxToken? DirectiveKind { get; } = directiveKind;
    public SyntaxToken Name { get; } = name;
}

public sealed class NamedBlockStatementSyntax(SyntaxToken keyword, BlockStatementSyntax body) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.NamedBlockStatement;
    public override TextSpan Span => TextSpan.FromBounds(Keyword.Span.Start, Body.Span.End);
    public SyntaxToken Keyword { get; } = keyword;
    public BlockStatementSyntax Body { get; } = body;
}

public sealed class TrapStatementSyntax(
    SyntaxToken trapKeyword,
    TypeConstraintSyntax? typeConstraint,
    BlockStatementSyntax body) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.TrapStatement;
    public override TextSpan Span => TextSpan.FromBounds(TrapKeyword.Span.Start, Body.Span.End);
    public SyntaxToken TrapKeyword { get; } = trapKeyword;
    public TypeConstraintSyntax? TypeConstraint { get; } = typeConstraint;
    public BlockStatementSyntax Body { get; } = body;
}
