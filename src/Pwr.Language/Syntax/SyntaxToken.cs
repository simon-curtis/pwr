using Pwr.Language.Text;

namespace Pwr.Language.Syntax;

public sealed class SyntaxToken(
    SyntaxKind kind,
    SourceText source,
    TextSpan span,
    object? value = null) : SyntaxNode
{
    public override SyntaxKind Kind { get; } = kind;

    public override TextSpan Span { get; } = span;

    public object? Value { get; } = value;

    public string Text => Source.GetText(Span);

    internal SourceText Source { get; } = source;
}
