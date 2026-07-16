using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Statements;

/// <summary>
/// A structurally parsed PowerShell statement whose executable bound form has
/// not been implemented yet. Nested delimiter groups remain explicit nodes.
/// </summary>
public sealed class GenericStatementSyntax : StatementSyntax
{
    private readonly GreenNodeArena _arena;
    private readonly int _firstGroup;

    internal GenericStatementSyntax(TextSpan span, GreenNodeArena arena, int firstGroup)
    {
        Span = span;
        _arena = arena;
        _firstGroup = firstGroup;
    }

    public override SyntaxKind Kind => SyntaxKind.GenericStatement;

    public override TextSpan Span { get; }

    public IEnumerable<TokenGroupSyntax> Groups =>
        TokenGroupSyntax.EnumerateSiblings(_arena, _firstGroup);
}
