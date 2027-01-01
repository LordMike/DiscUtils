using System;
using System.Threading;

namespace CorpusTests;

/// <summary>Has only one large fixture worked on at a time: a listing in memory is several times its file.</summary>
internal static class LargeFixtures
{
    private const long LargeBytes = 32 << 20;

    private static readonly SemaphoreSlim Large = new(1);

    /// <summary>Waits for the turn of a large fixture. A small one has none to wait for. Disposing the result ends it.</summary>
    public static IDisposable? Wait(Fixture fixture)
    {
        if (fixture.ListingBytes < LargeBytes)
        {
            return null;
        }

        Large.Wait();
        return new Turn();
    }

    private sealed class Turn : IDisposable
    {
        public void Dispose()
        {
            // The collector would wait with what is left of it until the next one is in memory too.
            GC.Collect();
            Large.Release();
        }
    }
}
