using System.Runtime.CompilerServices;
using ANcpLua.Roslyn.Utilities.Async;
using AwesomeAssertions;
using Xunit;

namespace ANcpLua.Roslyn.Utilities.Testing.Tests;

public sealed class ParallelAsyncExtensionsTests
{
    [Fact]
    public async Task SelectParallelOrdered_YieldsResultsInSourceOrder_WhenWorkCompletesOutOfOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var results = await WithTimeout(CollectAsync(Range(16, ct).SelectParallelOrdered(
            4,
            async (item, ct) =>
            {
                await Task.Delay((16 - item) * 2, ct);
                return item;
            },
            ct), ct));

        results.Should().Equal(Enumerable.Range(0, 16));
    }

    [Fact]
    public async Task SelectParallel_SelectorFailureCancelsSiblingsAndRethrows()
    {
        // Siblings wait forever unless the failure cancels them through the linked token.
        var ct = TestContext.Current.CancellationToken;
        var act = () => WithTimeout(CollectAsync(Range(32, ct).SelectParallel(
            4,
            async (item, ct) =>
            {
                if (item == 0)
                    throw new InvalidOperationException("parallel boom");

                await Task.Delay(Timeout.Infinite, ct);
                return item;
            },
            ct), ct));

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*parallel boom*");
    }

    [Fact]
    public async Task SelectParallel_DisposeStopsProducerAndWorkers_WhenConsumerStopsEarly()
    {
        var ct = TestContext.Current.CancellationToken;
        var producerStopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enumerator = Endless(producerStopped, ct).SelectParallel(
                4,
                async (item, ct) =>
                {
                    await Task.Delay(5, ct);
                    return item;
                },
                ct)
            .GetAsyncEnumerator(ct);

        try
        {
            var moved = await WithTimeout(enumerator.MoveNextAsync().AsTask());
            moved.Should().BeTrue();
        }
        finally
        {
            await WithTimeout(enumerator.DisposeAsync().AsTask());
        }

        producerStopped.Task.IsCompleted.Should().BeTrue();
    }

    [Fact]
    public async Task SelectParallelOrdered_DisposeDoesNotTreatPendingResultsAsCorruption()
    {
        var ct = TestContext.Current.CancellationToken;
        var enumerator = Range(32, ct).SelectParallelOrdered(
                4,
                async (item, ct) =>
                {
                    await Task.Delay((32 - item) * 2, ct);
                    return item;
                },
                ct)
            .GetAsyncEnumerator(ct);

        try
        {
            var moved = await WithTimeout(enumerator.MoveNextAsync().AsTask());
            moved.Should().BeTrue();
            enumerator.Current.Should().Be(0);
        }
        finally
        {
            await WithTimeout(enumerator.DisposeAsync().AsTask());
        }
    }

    [Fact]
    public async Task SelectParallelOrdered_StopsReadingTheSource_WhileTheNextResultIsStillPending()
    {
        // Every later item is done at once, so only a bound on unread results can stop the source.
        const int degreeOfParallelism = 4;
        const int count = 10_000;
        var ct = TestContext.Current.CancellationToken;
        var firstItem = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exhausted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = 0;

        var collecting = CollectAsync(Source().SelectParallelOrdered(
            degreeOfParallelism,
            async (item, ct) =>
            {
                if (item == 0)
                    await firstItem.Task.WaitAsync(ct);

                return item;
            },
            ct), ct);

        await Task.WhenAny(exhausted.Task, Task.Delay(TimeSpan.FromSeconds(1), ct));
        var readWhileBlocked = Volatile.Read(ref read);
        firstItem.SetResult();
        var results = await WithTimeout(collecting);

        readWhileBlocked.Should().BeLessThanOrEqualTo(degreeOfParallelism * 2 + 1);
        results.Should().Equal(Enumerable.Range(0, count));

        async IAsyncEnumerable<int> Source()
        {
            for (var i = 0; i < count; i++)
            {
                Interlocked.Increment(ref read);
                yield return i;
            }

            await Task.Yield();
            exhausted.SetResult();
        }
    }

    [Fact]
    public async Task SelectParallelOrdered_LaterFailureReachesAConsumerThatWaitsForAnEarlierItem()
    {
        var ct = TestContext.Current.CancellationToken;
        var act = () => WithTimeout(CollectAsync(Range(32, ct).SelectParallelOrdered(
            4,
            async (item, ct) =>
            {
                if (item == 3)
                    throw new InvalidOperationException("ordered boom");

                await Task.Delay(Timeout.Infinite, ct);
                return item;
            },
            ct), ct));

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*ordered boom*");
    }

    private static async Task<List<T>> CollectAsync<T>(
        IAsyncEnumerable<T> source,
        CancellationToken cancellationToken = default)
    {
        var result = new List<T>();
        await foreach (var item in source.WithCancellation(cancellationToken))
            result.Add(item);
        return result;
    }

    private static async Task<T> WithTimeout<T>(Task<T> task)
    {
        return await task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }

    private static async Task WithTimeout(Task task)
    {
        await task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }

    private static async IAsyncEnumerable<int> Range(
        int count,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return i;
            await Task.Yield();
        }
    }

    private static async IAsyncEnumerable<int> Endless(
        TaskCompletionSource stopped,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        try
        {
            var i = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return i++;
                await Task.Delay(1, cancellationToken);
            }
        }
        finally
        {
            // Cancellation resumes this iterator inline; stopping asynchronously means only a DisposeAsync
            // that waits for the producer sees it finished.
            await Task.Delay(20, CancellationToken.None);
            stopped.TrySetResult();
        }
    }
}
