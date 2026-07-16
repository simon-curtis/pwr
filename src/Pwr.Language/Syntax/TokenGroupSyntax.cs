using Pwr.Language.Text;

namespace Pwr.Language.Syntax;

/// <summary>Lazy red projection of a recursively balanced green delimiter group.</summary>
public sealed class TokenGroupSyntax : SyntaxNode
{
    private readonly GreenNodeArena _arena;
    private readonly int _index;

    internal TokenGroupSyntax(GreenNodeArena arena, int index)
    {
        _arena = arena;
        _index = index;
    }

    private GreenNode Green => _arena.Get(_index);

    public override SyntaxKind Kind => SyntaxKind.TokenGroup;

    public override TextSpan Span
    {
        get
        {
            var green = Green;
            return TextSpan.FromBounds(green.OpenSpan.Start, green.CloseSpan.End);
        }
    }

    public SyntaxKind OpenKind => Green.OpenKind;
    public TextSpan OpenSpan => Green.OpenSpan;
    public IEnumerable<TokenGroupSyntax> Groups => EnumerateSiblings(_arena, Green.FirstChild);
    public SyntaxKind CloseKind => Green.CloseKind;
    public TextSpan CloseSpan => Green.CloseSpan;

    internal static IEnumerable<TokenGroupSyntax> EnumerateSiblings(GreenNodeArena arena, int first)
    {
        for (var index = first; index != GreenNodeArena.None; index = arena.Get(index).NextSibling)
        {
            yield return new TokenGroupSyntax(arena, index);
        }
    }
}
