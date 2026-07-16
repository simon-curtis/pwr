using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Statements;

/// <summary>A function or control-flow statement containing structural groups.</summary>
public sealed class CompoundStatementSyntax : StatementSyntax
{
    private readonly GreenNodeArena _arena;
    private readonly int _firstGroup;

    internal CompoundStatementSyntax(TextSpan span, GreenNodeArena arena, int firstGroup)
    {
        Span = span;
        _arena = arena;
        _firstGroup = firstGroup;
    }

    public override SyntaxKind Kind => SyntaxKind.CompoundStatement;

    public override TextSpan Span { get; }

    public IEnumerable<TokenGroupSyntax> Groups =>
        TokenGroupSyntax.EnumerateSiblings(_arena, _firstGroup);
}
