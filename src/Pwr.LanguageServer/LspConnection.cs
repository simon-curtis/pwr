using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Pwr.LanguageServer;

public sealed class LspConnection(Stream input, Stream output) : IAsyncDisposable
{
    private const int MaximumHeaderBytes = 16 * 1024;
    private const int MaximumMessageBytes = 64 * 1024 * 1024;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly byte[] _readBuffer = new byte[8 * 1024];
    private int _readStart;
    private int _readEnd;

    public async ValueTask<IncomingMessage?> ReadAsync(CancellationToken cancellationToken)
    {
        var header = new ArrayBufferWriter<byte>(256);
        var matched = 0;
        while (header.WrittenCount < MaximumHeaderBytes)
        {
            var value = await ReadByteAsync(cancellationToken).ConfigureAwait(false);
            if (value >= 0)
            {
                var destination = header.GetSpan(1);
                destination[0] = (byte)value;
                header.Advance(1);
            }

            if (value < 0)
            {
                return null;
            }

            matched = (matched, value) switch
            {
                (0, (byte)'\r') => 1,
                (1, (byte)'\n') => 2,
                (2, (byte)'\r') => 3,
                (3, (byte)'\n') => 4,
                (_, (byte)'\r') => 1,
                _ => 0,
            };
            if (matched == 4)
            {
                break;
            }
        }

        if (matched != 4)
        {
            throw new InvalidDataException("LSP header exceeded the safety limit.");
        }

        var headerText = Encoding.ASCII.GetString(header.WrittenSpan);
        var contentLength = ParseContentLength(headerText);
        if (contentLength is < 0 or > MaximumMessageBytes)
        {
            throw new InvalidDataException("LSP Content-Length is outside the safety limit.");
        }

        var body = ArrayPool<byte>.Shared.Rent(contentLength);
        try
        {
            var offset = 0;
            if (_readStart < _readEnd)
            {
                var buffered = Math.Min(contentLength, _readEnd - _readStart);
                _readBuffer.AsSpan(_readStart, buffered).CopyTo(body);
                _readStart += buffered;
                offset = buffered;
            }

            while (offset < contentLength)
            {
                var read = await input.ReadAsync(body.AsMemory(offset, contentLength - offset), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new EndOfStreamException("LSP message ended before Content-Length bytes were received.");
                }

                offset += read;
            }

            return IncomingMessage.Parse(body.AsSpan(0, contentLength));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(body);
        }
    }

    public async ValueTask WriteAsync(Action<Utf8JsonWriter> writePayload, CancellationToken cancellationToken)
    {
        var body = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(body))
        {
            writePayload(writer);
        }

        var header = Encoding.ASCII.GetBytes(
            string.Create(CultureInfo.InvariantCulture, $"Content-Length: {body.WrittenCount}\r\n\r\n"));
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            await output.WriteAsync(body.WrittenMemory, cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        _writeLock.Dispose();
        return ValueTask.CompletedTask;
    }

    private static int ParseContentLength(string header)
    {
        foreach (var line in header.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
        {
            const string name = "Content-Length:";
            if (line.StartsWith(name, StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(line.AsSpan(name.Length).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var length))
            {
                return length;
            }
        }

        throw new InvalidDataException("LSP message has no valid Content-Length header.");
    }

    private async ValueTask<int> ReadByteAsync(CancellationToken cancellationToken)
    {
        if (_readStart == _readEnd)
        {
            _readStart = 0;
            _readEnd = await input.ReadAsync(_readBuffer, cancellationToken).ConfigureAwait(false);
            if (_readEnd == 0)
            {
                return -1;
            }
        }

        return _readBuffer[_readStart++];
    }
}
