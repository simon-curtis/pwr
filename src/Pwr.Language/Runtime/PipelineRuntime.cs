using System.Collections;
using System.Runtime.ExceptionServices;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Pwr.Language.Runtime;

/// <summary>Inputs supplied to an asynchronously registered session command.</summary>
public sealed record AsyncCommandContext(
    IReadOnlyList<object?> Arguments,
    IReadOnlyDictionary<string, object?> BoundParameters,
    IAsyncEnumerable<object?> PipelineInput,
    bool HasPipelineInput,
    CancellationToken CancellationToken,
    string? ParameterSetName = null);

/// <summary>Asynchronous success and error output produced by a session command.</summary>
public sealed record AsyncCommandResult(
    IAsyncEnumerable<object?> Output,
    IReadOnlyList<string> Errors,
    int ExitCode = 0,
    CommandStreamOutput? Streams = null)
{
    public static AsyncCommandResult FromOutput(IAsyncEnumerable<object?> output) => new(output, []);

    public static AsyncCommandResult FromOutput(params object?[] output) => new(Enumerate(output), []);

    private static async IAsyncEnumerable<object?> Enumerate(IEnumerable<object?> output)
    {
        foreach (var value in output) yield return value;
        await Task.CompletedTask.ConfigureAwait(false);
    }
}

/// <summary>Implements an asynchronous command registered in an evaluation session.</summary>
public delegate ValueTask<AsyncCommandResult> AsyncCommandHandler(AsyncCommandContext context);

/// <summary>Immutable completion metrics for the most recently drained asynchronous pipeline.</summary>
public sealed record PipelineExecutionMetrics(
    int Capacity,
    int StageCount,
    int MaximumBufferedRecords,
    int LiveStages,
    bool WasCanceled,
    IReadOnlyList<PipelineStageMetrics> Stages);

/// <summary>Terminal state of one named asynchronous pipeline stage.</summary>
public enum PipelineStageState : byte
{
    Pending,
    Running,
    Completed,
    Canceled,
    Faulted,
}

/// <summary>Identity and terminal completion state for one pipeline stage.</summary>
public sealed record PipelineStageMetrics(
    string Identity,
    PipelineStageState State,
    string? Error);

internal sealed record PipelineRecordEnvelope(long Sequence, object? Value, Exception? Failure = null);

internal sealed class PipelineExecutionPlan : IDisposable
{
    public const int DefaultCapacity = 32;

    private readonly object _gate = new();
    private readonly CancellationTokenSource _cancellation;
    private readonly List<Task> _stages = [];
    private readonly List<PipelineStageTracker> _stageTrackers = [];
    private readonly Action<PipelineExecutionMetrics> _onCompleted;
    private int _maximumBufferedRecords;
    private int _liveStages;
    private int _stageCount;
    private int _disposed;

    public PipelineExecutionPlan(
        int capacity,
        Action<PipelineExecutionMetrics> onCompleted,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _onCompleted = onCompleted;
    }

    public int Capacity { get; }

    public CancellationToken CancellationToken => _cancellation.Token;

    public PipelinePort AddSource(IEnumerable<object?> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var channel = CreateChannel();
        AddStage("source", async cancellationToken =>
        {
            long sequence = 0;
            try
            {
                foreach (var value in source)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await WriteAsync(channel.Writer, channel.Reader,
                        new PipelineRecordEnvelope(sequence++, value), cancellationToken).ConfigureAwait(false);
                }
                channel.Writer.TryComplete();
            }
            catch (Exception exception)
            {
                await CompleteWithFailureAsync(channel, exception).ConfigureAwait(false);
                throw;
            }
        });
        return new PipelinePort(this, channel.Reader);
    }

    public PipelinePort AddStage(
        string identity,
        PipelinePort input,
        Func<PipelineRecordEnvelope, CancellationToken, IAsyncEnumerable<PipelineRecordEnvelope>> transform)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        ArgumentNullException.ThrowIfNull(transform);
        EnsureOwner(input);
        var channel = CreateChannel();
        AddStage(identity, async cancellationToken =>
        {
            try
            {
                await foreach (var record in ReadAllAsync(input.Reader, cancellationToken).ConfigureAwait(false))
                {
                    await foreach (var output in transform(record, cancellationToken)
                        .WithCancellation(cancellationToken).ConfigureAwait(false))
                    {
                        await WriteAsync(channel.Writer, channel.Reader, output, cancellationToken)
                            .ConfigureAwait(false);
                    }
                }
                channel.Writer.TryComplete();
            }
            catch (Exception exception)
            {
                await CompleteWithFailureAsync(channel, exception).ConfigureAwait(false);
                throw;
            }
        });
        return new PipelinePort(this, channel.Reader);
    }

    public PipelinePort AddSingleInvocationStage(
        string identity,
        PipelinePort input,
        Func<IAsyncEnumerable<object?>, CancellationToken, ValueTask<AsyncCommandResult>> handler,
        Action<AsyncCommandResult> complete)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(complete);
        EnsureOwner(input);
        var channel = CreateChannel();
        AddStage(identity, async cancellationToken =>
        {
            try
            {
                var result = await handler(ReadValuesAsync(input.Reader, cancellationToken), cancellationToken)
                    .ConfigureAwait(false);
                long sequence = 0;
                await foreach (var value in result.Output.WithCancellation(cancellationToken).ConfigureAwait(false))
                {
                    await WriteAsync(channel.Writer, channel.Reader,
                        new PipelineRecordEnvelope(sequence++, value), cancellationToken).ConfigureAwait(false);
                }
                complete(result);
                channel.Writer.TryComplete();
            }
            catch (Exception exception)
            {
                await CompleteWithFailureAsync(channel, exception).ConfigureAwait(false);
                throw;
            }
        });
        return new PipelinePort(this, channel.Reader);
    }

    public PipelinePort AddStreamingStage(
        string identity,
        PipelinePort input,
        Func<IAsyncEnumerable<object?>, Func<object?, ValueTask>, CancellationToken, Task> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        ArgumentNullException.ThrowIfNull(handler);
        EnsureOwner(input);
        var channel = CreateChannel();
        AddStage(identity, async cancellationToken =>
        {
            try
            {
                long sequence = 0;
                await handler(
                    ReadValuesAsync(input.Reader, cancellationToken),
                    async value =>
                    {
                        await WriteAsync(
                            channel.Writer,
                            channel.Reader,
                            new PipelineRecordEnvelope(sequence++, value),
                            cancellationToken).ConfigureAwait(false);
                    },
                    cancellationToken).ConfigureAwait(false);
                channel.Writer.TryComplete();
            }
            catch (Exception exception)
            {
                await CompleteWithFailureAsync(channel, exception).ConfigureAwait(false);
                throw;
            }
        });
        return new PipelinePort(this, channel.Reader);
    }

    public PipelineEnumerable CreateEnumerable(PipelinePort output)
    {
        EnsureOwner(output);
        return new PipelineEnumerable(this, output.Reader);
    }

    public void Cancel() => _cancellation.Cancel();

    public Task Completion
    {
        get
        {
            lock (_gate) return Task.WhenAll([.. _stages]);
        }
    }

    public void Dispose()
    {
        Finish(cancel: true, suppressStageErrors: false);
    }

    internal void Complete()
    {
        Finish(cancel: false, suppressStageErrors: false);
    }

    internal void AbortAfterFailure()
    {
        Finish(cancel: true, suppressStageErrors: true);
    }

    private void Finish(bool cancel, bool suppressStageErrors)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (cancel) _cancellation.Cancel();
        Task[] stages;
        lock (_gate) stages = [.. _stages];
        try
        {
            Task.WhenAll(stages).GetAwaiter().GetResult();
        }
        catch (Exception exception) when (
            suppressStageErrors || exception is OperationCanceledException or ChannelClosedException)
        {
        }
        finally
        {
            _onCompleted(new PipelineExecutionMetrics(
                Capacity,
                Volatile.Read(ref _stageCount),
                Volatile.Read(ref _maximumBufferedRecords),
                Volatile.Read(ref _liveStages),
                _cancellation.IsCancellationRequested,
                SnapshotStages()));
            _cancellation.Dispose();
        }
    }

    internal static async IAsyncEnumerable<PipelineRecordEnvelope> ReadAllAsync(
        ChannelReader<PipelineRecordEnvelope> reader,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
        {
            while (reader.TryRead(out var record))
            {
                if (record.Failure is not null)
                {
                    ExceptionDispatchInfo.Capture(record.Failure).Throw();
                }
                yield return record;
            }
        }
    }

    private static async IAsyncEnumerable<object?> ReadValuesAsync(
        ChannelReader<PipelineRecordEnvelope> reader,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var record in ReadAllAsync(reader, cancellationToken).ConfigureAwait(false))
        {
            yield return record.Value;
        }
    }

    private Channel<PipelineRecordEnvelope> CreateChannel() => Channel.CreateBounded<PipelineRecordEnvelope>(
        new BoundedChannelOptions(Capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = true,
            AllowSynchronousContinuations = false,
        });

    private async Task CompleteWithFailureAsync(
        Channel<PipelineRecordEnvelope> channel,
        Exception exception)
    {
        if (exception is not OperationCanceledException && !_cancellation.IsCancellationRequested)
        {
            await WriteAsync(
                channel.Writer,
                channel.Reader,
                new PipelineRecordEnvelope(long.MaxValue, null, exception),
                _cancellation.Token).ConfigureAwait(false);
        }
        channel.Writer.TryComplete();
    }

    private async ValueTask WriteAsync(
        ChannelWriter<PipelineRecordEnvelope> writer,
        ChannelReader<PipelineRecordEnvelope> reader,
        PipelineRecordEnvelope record,
        CancellationToken cancellationToken)
    {
        await writer.WriteAsync(record, cancellationToken).ConfigureAwait(false);
        UpdateMaximum(reader.CanCount ? reader.Count : 0);
    }

    private void AddStage(string identity, Func<CancellationToken, Task> body)
    {
        var tracker = new PipelineStageTracker(identity);
        Interlocked.Increment(ref _stageCount);
        var task = Task.Run(async () =>
        {
            tracker.State = PipelineStageState.Running;
            Interlocked.Increment(ref _liveStages);
            try
            {
                await body(_cancellation.Token).ConfigureAwait(false);
                tracker.State = PipelineStageState.Completed;
            }
            catch (OperationCanceledException)
            {
                tracker.State = PipelineStageState.Canceled;
                _cancellation.Cancel();
                throw;
            }
            catch (Exception exception)
            {
                tracker.State = PipelineStageState.Faulted;
                tracker.Error = exception.Message;
                throw;
            }
            finally
            {
                Interlocked.Decrement(ref _liveStages);
            }
        }, CancellationToken.None);
        lock (_gate)
        {
            _stageTrackers.Add(tracker);
            _stages.Add(task);
        }
    }

    private void EnsureOwner(PipelinePort port)
    {
        if (!ReferenceEquals(port.Plan, this))
        {
            throw new ArgumentException("A pipeline port belongs to another execution plan.", nameof(port));
        }
    }

    private void UpdateMaximum(int occupancy)
    {
        var current = Volatile.Read(ref _maximumBufferedRecords);
        while (occupancy > current)
        {
            var observed = Interlocked.CompareExchange(ref _maximumBufferedRecords, occupancy, current);
            if (observed == current) return;
            current = observed;
        }
    }

    private PipelineStageMetrics[] SnapshotStages()
    {
        lock (_gate)
        {
            return _stageTrackers.Select(tracker => new PipelineStageMetrics(
                tracker.Identity, tracker.State, tracker.Error)).ToArray();
        }
    }

    private sealed class PipelineStageTracker(string identity)
    {
        public string Identity { get; } = identity;
        public PipelineStageState State { get; set; }
        public string? Error { get; set; }
    }
}

internal readonly record struct PipelinePort(
    PipelineExecutionPlan Plan,
    ChannelReader<PipelineRecordEnvelope> Reader);

internal sealed class PipelineEnumerable(
    PipelineExecutionPlan plan,
    ChannelReader<PipelineRecordEnvelope> reader) : IEnumerable<object?>
{
    public PipelineExecutionPlan Plan { get; } = plan;

    public PipelinePort Port { get; } = new(plan, reader);

    public IEnumerator<object?> GetEnumerator() => Enumerate().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private IEnumerable<object?> Enumerate()
    {
        var enumerator = PipelineExecutionPlan.ReadAllAsync(Port.Reader, Plan.CancellationToken)
            .GetAsyncEnumerator();
        var completed = false;
        try
        {
            while (enumerator.MoveNextAsync().AsTask().GetAwaiter().GetResult())
            {
                yield return enumerator.Current.Value;
            }
            completed = true;
        }
        finally
        {
            try
            {
                enumerator.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            finally
            {
                if (completed) Plan.Complete();
                else Plan.AbortAfterFailure();
            }
        }
    }
}

internal static class AsyncEnumerableAdapter
{
    public static async IAsyncEnumerable<object?> Single(
        object? value,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        yield return value;
        await Task.CompletedTask.ConfigureAwait(false);
    }
}
