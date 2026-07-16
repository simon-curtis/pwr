namespace Pwr.Language.Text;

/// <summary>A byte range within UTF-8 source text.</summary>
public readonly record struct TextSpan(int Start, int Length)
{
    public int End => Start + Length;

    public static TextSpan FromBounds(int start, int end) => new(start, end - start);
}
