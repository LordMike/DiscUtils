using System;
using System.Threading;
using System.Threading.Tasks;

namespace CorpusTests;

/// <summary>
/// Limits how much this process does at a time. A listing in memory is several times its file, which is up to 1.7 GB, so of the large ones
/// only one is worked on.
/// </summary>
internal static class Room
{
    private const long LargeBytes = 64 << 20;

    private static readonly SemaphoreSlim Large = new(1);

    /// <summary>How many fixtures are worked on at a time: <c>DISCUTILS_CORPUS_PARALLEL</c>, or half the processors.</summary>
    public static int Parallel { get; } =
        int.TryParse(Environment.GetEnvironmentVariable("DISCUTILS_CORPUS_PARALLEL"), out var asked) && asked > 0
            ? asked
            : Math.Max(1, Environment.ProcessorCount / 2);

    /// <summary>Waits until there is room for a fixture. It is given back by disposing the result.</summary>
    public static async Task<IDisposable?> For(Fixture fixture, CancellationToken cancel = default)
    {
        if (fixture.ListingBytes < LargeBytes)
        {
            return null;
        }

        await Large.WaitAsync(cancel).ConfigureAwait(false);
        return new Place();
    }

    private sealed class Place : IDisposable
    {
        public void Dispose() => Large.Release();
    }
}
