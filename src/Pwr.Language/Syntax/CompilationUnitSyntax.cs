using Pwr.Language.Syntax.Statements;
using Pwr.Language.Text;

namespace Pwr.Language.Syntax;

public sealed class CompilationUnitSyntax(
    IReadOnlyList<StatementSyntax> statements,
    SyntaxToken endOfFileToken) : SyntaxNode
{
    public override SyntaxKind Kind => SyntaxKind.CompilationUnit;

    public override TextSpan Span => Statements.Count == 0
        ? EndOfFileToken.Span
        : TextSpan.FromBounds(Statements[0].Span.Start, EndOfFileToken.Span.End);

    public IReadOnlyList<StatementSyntax> Statements { get; } = statements;
    public SyntaxToken EndOfFileToken { get; } = endOfFileToken;
}
