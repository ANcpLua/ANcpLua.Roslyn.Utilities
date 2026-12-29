#if !NETSTANDARD
using System;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace ANcpLua.Roslyn.Utilities.Async;

/// <summary>
///     Channel-based parallel fan-out for <see cref="IAsyncEnumerable{T}" />.
/// </summary>
#if ANCPLUA_ROSLYN_PUBLIC
public
#else
internal
#endif
    static class ParallelAsyncExtensions
{
    /// <summary>
    ///     Projects each element through <paramref name="selector" /> using
    ///     <paramref name="degreeOfParallelism" /> concurrent workers backed by channels.
    /// </summary>
    /// <remarks>
    ///     <para>Results arrive in <b>completion order</b>, not source order.</para>
    ///     <para>
    ///         The first exception from any worker is captured and re-thrown with its original
    ///         stack trace after the output channel drains.
    ///     </para>
    /// </remarks>
    public static IAsyncEnumerable<TResult> SelectParallel<TSource, TResult>(
        this IAsyncEnumerable<TSource> source,
        int degreeOfParallelism,
        Func<TSource, CancellationToken, ValueTask<TResult>> selector,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        Guard.NotNull(selector);
        Guard.Positive(degreeOfParallelism);

        return Core(source, degreeOfParallelism, selector, cancellationToken);

        static async IAsyncEnumerable<TResult> Core(
            IAsyncEnumerable<TSource> source,
            int degreeOfParallelism,
            Func<TSource, CancellationToken, ValueTask<TResult>> selector,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var capacity = degreeOfParallelism * 2;
            var input = Channel.CreateBounded<TSource>(new BoundedChannelOptions(capacity)
            {
                SingleWriter = true,
                SingleReader = false,
                FullMode = BoundedChannelFullMode.Wait
            });

            var output = Channel.CreateBounded<TResult>(new BoundedChannelOptions(capacity)
            {
                SingleWriter = false,
                SingleReader = true,
                FullMode = BoundedChannelFullMode.Wait
            });

            Exception? failure = null;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var token = cts.Token;

            void RecordFailure(Exception ex)
            {
                if (ex is OperationCanceledException && token.IsCancellationRequested)
                    return;

                if (Interlocked.CompareExchange(ref failure, ex, null) is null)
                    cts.Cancel();
            }

            var producer = Task.Run(
                async () =>
                {
                    try
                    {
                        await foreach (var item in source.WithCancellation(token).ConfigureAwait(false))
                            await input.Writer.WriteAsync(item, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                    }
                    catch (Exception ex)
                    {
                        RecordFailure(ex);
                    }
                    finally
                    {
                        input.Writer.TryComplete(failure);
                    }
                },
                token);

            var workers = new Task[degreeOfParallelism];
            for (var w = 0; w < degreeOfParallelism; w++)
            {
                workers[w] = Task.Run(
                    async () =>
                    {
                        try
                        {
                            while (await input.Reader.WaitToReadAsync(token).ConfigureAwait(false))
                            {
                                while (input.Reader.TryRead(out var item))
                                {
                                    var result = await selector(item, token).ConfigureAwait(false);
                                    await output.Writer.WriteAsync(result, token).ConfigureAwait(false);
                                }
                            }
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                        }
                        catch (Exception ex)
                        {
                            RecordFailure(ex);
                        }
                    },
                    token);
            }

            var completion = Task.Run(
                async () =>
                {
                    try
                    {
                        await producer.ConfigureAwait(false);
                        await Task.WhenAll(workers).ConfigureAwait(false);
                    }
                    finally
                    {
                        output.Writer.TryComplete(failure);
                    }
                },
                CancellationToken.None);

            // The output channel completes with the first failure, so the reader throws it once the channel is
            // drained. A consumer that disposes mid-stream leaves through the finally and never sees one.
            try
            {
                while (await output.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    while (output.Reader.TryRead(out var item))
                        yield return item;
                }
            }
            finally
            {
#pragma warning disable CA1849 // CancelAsync is unavailable on netstandard2.0
                cts.Cancel();
#pragma warning restore CA1849
                try
                {
                    await completion.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }
    }

    /// <summary>
    ///     Projects each element through <paramref name="selector" /> using
    ///     <paramref name="degreeOfParallelism" /> concurrent workers backed by channels,
    ///     yielding results in the <b>original source order</b>.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A result that finishes early waits for the ones before it. At most twice
    ///         <paramref name="degreeOfParallelism" /> elements are in work or waiting, so one slow element
    ///         stops the source instead of filling memory.
    ///     </para>
    ///     <para>Failures and cancellation behave as in <c>SelectParallel</c>.</para>
    /// </remarks>
    public static IAsyncEnumerable<TResult> SelectParallelOrdered<TSource, TResult>(
        this IAsyncEnumerable<TSource> source,
        int degreeOfParallelism,
        Func<TSource, CancellationToken, ValueTask<TResult>> selector,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        Guard.NotNull(selector);
        Guard.Positive(degreeOfParallelism);

        return CoreOrdered(source, degreeOfParallelism, selector, cancellationToken);

        static async IAsyncEnumerable<TResult> CoreOrdered(
            IAsyncEnumerable<TSource> source,
            int degreeOfParallelism,
            Func<TSource, CancellationToken, ValueTask<TResult>> selector,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            // An element takes a place when it is read and gives it back when its result is next in line.
            using var places = new SemaphoreSlim(degreeOfParallelism * 2);
            var finished = Numbered(source, places, cancellationToken).SelectParallel(
                degreeOfParallelism,
                async (entry, token) =>
                    (entry.Index, Result: await selector(entry.Item, token).ConfigureAwait(false)),
                cancellationToken);

            var waiting = new Dictionary<long, TResult>();
            var nextIndex = 0L;
            await foreach (var (index, result) in finished.ConfigureAwait(false))
            {
                waiting.Add(index, result);
                while (waiting.TryGetValue(nextIndex, out var next))
                {
                    waiting.Remove(nextIndex);
                    nextIndex++;
                    places.Release();
                    yield return next;
                }
            }
        }

        static async IAsyncEnumerable<(long Index, TSource Item)> Numbered(
            IAsyncEnumerable<TSource> source,
            SemaphoreSlim places,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var index = 0L;
            await foreach (var item in source.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                await places.WaitAsync(cancellationToken).ConfigureAwait(false);
                yield return (index, item);
                index++;
            }
        }
    }
}
#endif
