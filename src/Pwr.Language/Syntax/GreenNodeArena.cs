using System.Buffers;
using System.Runtime.CompilerServices;

namespace Pwr.Language.Syntax;

/// <summary>Inline-first arena for compact structural syntax nodes.</summary>
internal sealed class GreenNodeArena : IDisposable
{
    internal const int None = -1;
    private const int InlineCapacity = 32;

    private InlineGreenStorage _inline;
    private GreenNode[]? _overflow;
    private int _count;
    private bool _disposed;

    public GreenNodeArena(int expectedCapacity)
    {
        _overflow = expectedCapacity > InlineCapacity
            ? ArrayPool<GreenNode>.Shared.Rent(expectedCapacity)
            : null;
    }

    public int Count => _count;

    public int Add(GreenNode node)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureCapacity();
        var index = _count++;
        if (_overflow is null)
        {
            _inline[index] = node;
        }
        else
        {
            _overflow[index] = node;
        }

        return index;
    }

    public GreenNode Get(int index)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)index >= (uint)_count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        return _overflow is null ? _inline[index] : _overflow[index];
    }

    public void SetNextSibling(int index, int nextSibling)
    {
        var node = Get(index);
        var replacement = node with { NextSibling = nextSibling };
        if (_overflow is null)
        {
            _inline[index] = replacement;
        }
        else
        {
            _overflow[index] = replacement;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_overflow is not null)
        {
            ArrayPool<GreenNode>.Shared.Return(_overflow, clearArray: false);
            _overflow = null;
        }

        _disposed = true;
    }

    private void EnsureCapacity()
    {
        if (_overflow is null && _count < InlineCapacity)
        {
            return;
        }

        if (_overflow is null)
        {
            _overflow = ArrayPool<GreenNode>.Shared.Rent(InlineCapacity * 2);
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

        var replacement = ArrayPool<GreenNode>.Shared.Rent(_overflow.Length * 2);
        _overflow.AsSpan(0, _count).CopyTo(replacement);
        ArrayPool<GreenNode>.Shared.Return(_overflow, clearArray: false);
        _overflow = replacement;
    }

    [InlineArray(InlineCapacity)]
    private struct InlineGreenStorage
    {
        private GreenNode _element0;
    }
}
