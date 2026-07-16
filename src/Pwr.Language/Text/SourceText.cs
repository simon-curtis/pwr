using System.Buffers;
using System.Text;

namespace Pwr.Language.Text;

/// <summary>Owns UTF-8 source bytes; all spans are byte offsets.</summary>
public sealed class SourceText
{
    private readonly byte[] _utf8;

    private SourceText(byte[] utf8, string? filePath)
    {
        _utf8 = utf8;
        FilePath = filePath;
    }

    public int Length => _utf8.Length;

    public string? FilePath { get; }

    public ReadOnlySpan<byte> AsUtf8Span() => _utf8;

    public ReadOnlySpan<byte> AsUtf8Span(TextSpan span) =>
        _utf8.AsSpan(span.Start, span.Length);

    public string GetText(TextSpan span) => Encoding.UTF8.GetString(AsUtf8Span(span));

    public LinePosition GetLinePosition(int byteOffset)
    {
        var source = _utf8.AsSpan(0, Math.Clamp(byteOffset, 0, _utf8.Length));
        var line = 1;
        var column = 1;
        var position = 0;
        while (position < source.Length)
        {
            var current = source[position];
            if (current == (byte)'\n')
            {
                line++;
                column = 1;
                position++;
                continue;
            }

            if (current < 0x80)
            {
                column++;
                position++;
                continue;
            }

            var status = Rune.DecodeFromUtf8(source[position..], out _, out var consumed);
            position += status == OperationStatus.Done ? consumed : 1;
            column++;
        }

        return new LinePosition(line, column);
    }

    /// <summary>
    /// Converts a UTF-8 byte offset to the zero-based UTF-16 position used by LSP.
    /// </summary>
    public LinePosition GetLspPosition(int byteOffset)
    {
        var source = _utf8.AsSpan(0, Math.Clamp(byteOffset, 0, _utf8.Length));
        var line = 0;
        var character = 0;
        var position = 0;
        while (position < source.Length)
        {
            var current = source[position];
            if (current is (byte)'\r' or (byte)'\n')
            {
                line++;
                character = 0;
                position += current == (byte)'\r' && position + 1 < source.Length &&
                    source[position + 1] == (byte)'\n'
                    ? 2
                    : 1;
                continue;
            }

            if (current < 0x80)
            {
                character++;
                position++;
                continue;
            }

            var status = Rune.DecodeFromUtf8(source[position..], out var rune, out var consumed);
            if (status == OperationStatus.Done)
            {
                position += consumed;
                character += rune.Utf16SequenceLength;
            }
            else
            {
                position++;
                character++;
            }
        }

        return new LinePosition(line, character);
    }

    public static SourceText From(string text, string? filePath = null) =>
        new(Encoding.UTF8.GetBytes(text), filePath);

    /// <summary>Takes ownership of the supplied UTF-8 byte array without copying it.</summary>
    public static SourceText FromUtf8(byte[] utf8, string? filePath = null) => new(utf8, filePath);

    public override string ToString() => Encoding.UTF8.GetString(_utf8);
}
