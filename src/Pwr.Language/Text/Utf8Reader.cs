using System.Buffers;
using System.Text;

namespace Pwr.Language.Text;

/// <summary>Stack-only cursor over UTF-8 source bytes.</summary>
internal ref struct Utf8Reader
{
    private readonly ReadOnlySpan<byte> _source;

    public Utf8Reader(ReadOnlySpan<byte> source)
    {
        _source = source;
        Position = source.Length >= 3 && source[0] == 0xEF && source[1] == 0xBB && source[2] == 0xBF
            ? 3
            : 0;
    }

    public int Position { get; private set; }

    public bool IsAtEnd => Position >= _source.Length;

    public byte Current => Peek(0);

    public ReadOnlySpan<byte> Remaining => _source[Position..];

    public byte Peek(int offset)
    {
        var index = Position + offset;
        return (uint)index < (uint)_source.Length ? _source[index] : (byte)0;
    }

    public void Advance(int count = 1) => Position = Math.Min(Position + count, _source.Length);

    public bool TryReadRune(out Rune rune, out int byteCount)
    {
        if (Rune.DecodeFromUtf8(Remaining, out rune, out byteCount) == OperationStatus.Done)
        {
            return true;
        }

        rune = Rune.ReplacementChar;
        byteCount = IsAtEnd ? 0 : 1;
        return false;
    }
}
