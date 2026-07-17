using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Statements;

public sealed class CatchClauseSyntax(
    SyntaxToken catchKeyword,
    IReadOnlyList<TypeConstraintSyntax> types,
    BlockStatementSyntax body) : SyntaxNode
{
    public override SyntaxKind Kind => SyntaxKind.CatchClause;
    public override TextSpan Span => TextSpan.FromBounds(CatchKeyword.Span.Start, Body.Span.End);
    public SyntaxToken CatchKeyword { get; } = catchKeyword;
    public IReadOnlyList<TypeConstraintSyntax> Types { get; } = types;
    public BlockStatementSyntax Body { get; } = body;
}

public sealed class FinallyClauseSyntax(SyntaxToken finallyKeyword, BlockStatementSyntax body) : SyntaxNode
{
    public override SyntaxKind Kind => SyntaxKind.FinallyClause;
    public override TextSpan Span => TextSpan.FromBounds(FinallyKeyword.Span.Start, Body.Span.End);
    public SyntaxToken FinallyKeyword { get; } = finallyKeyword;
    public BlockStatementSyntax Body { get; } = body;
}

public sealed class TryStatementSyntax(
    SyntaxToken tryKeyword,
    BlockStatementSyntax body,
    IReadOnlyList<CatchClauseSyntax> catches,
    FinallyClauseSyntax? finallyClause) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.TryStatement;
    public override TextSpan Span => TextSpan.FromBounds(TryKeyword.Span.Start,
        FinallyClause?.Span.End ?? (Catches.Count == 0 ? Body.Span.End : Catches[^1].Span.End));
    public SyntaxToken TryKeyword { get; } = tryKeyword;
    public BlockStatementSyntax Body { get; } = body;
    public IReadOnlyList<CatchClauseSyntax> Catches { get; } = catches;
    public FinallyClauseSyntax? FinallyClause { get; } = finallyClause;
}
