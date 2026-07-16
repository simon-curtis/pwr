using System.Buffers;
using System.Runtime.CompilerServices;

namespace Pwr.Language.Syntax.Lexing;

/// <summary>Inline-first token staging with pooled overflow for large scripts.</summary>
internal ref struct TokenBuffer
{
    private const int InlineCapacity = 64;
    private InlineTokenStorage _inline;
    private LexedToken[]? _overflow;
    private int _count;

    public TokenBuffer(int expectedCapacity)
    {
        _inline = default;
        _overflow = expectedCapacity > InlineCapacity
            ? ArrayPool<LexedToken>.Shared.Rent(expectedCapacity)
            : null;
        _count = 0;
    }

    public void Add(LexedToken token)
    {
        if (_overflow is null && _count < InlineCapacity)
        {
            _inline[_count++] = token;
            return;
        }

        EnsureOverflowCapacity();
        _overflow![_count++] = token;
    }

    public LexedToken[] Detach(out int count)
    {
        count = _count;
        if (_overflow is null)
        {
            _overflow = ArrayPool<LexedToken>.Shared.Rent(Math.Max(InlineCapacity, _count));
            for (var index = 0; index < _count; index++)
            {
                _overflow[index] = _inline[index];
            }
        }

        var result = _overflow;
        _overflow = null;
        _count = 0;
        return result;
    }

    public void Dispose()
    {
        if (_overflow is not null)
        {
            ArrayPool<LexedToken>.Shared.Return(_overflow, clearArray: false);
            _overflow = null;
        }
    }

    private void EnsureOverflowCapacity()
    {
        if (_overflow is null)
        {
            _overflow = ArrayPool<LexedToken>.Shared.Rent(InlineCapacity * 2);
            for (var index = 0; index < _count; index++)
            {
                _overflow[index] = _inline[index];
            }

            return;
        }

        if (_count < _overflow.Length)
        {
            return;
        }

        var replacement = ArrayPool<LexedToken>.Shared.Rent(_overflow.Length * 2);
        _overflow.AsSpan(0, _count).CopyTo(replacement);
        ArrayPool<LexedToken>.Shared.Return(_overflow, clearArray: false);
        _overflow = replacement;
    }

    [InlineArray(InlineCapacity)]
    private struct InlineTokenStorage
    {
        private LexedToken _element0;
    }
}
