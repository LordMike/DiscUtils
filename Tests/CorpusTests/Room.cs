using System;
using System.Threading;

namespace CorpusTests;

/// <summary>Has only one large fixture worked on at a time: a listing in memory is several times its file.</summary>
internal static class Room
{
    private const long LargeBytes = 32 << 20;

    private static readonly SemaphoreSlim Large = new(1);

    /// <summary>Waits until there is room for a fixture. It is given back by disposing the result.</summary>
    public static IDisposable? For(Fixture fixture)
    {
        if (fixture.ListingBytes < LargeBytes)
        {
            return null;
        }

        Large.Wait();
        return new Place();
    }

    private sealed class Place : IDisposable
    {
        public void Dispose()
        {
            // The collector would wait with what is left of it until the next one is in memory too.
            GC.Collect();
            Large.Release();
        }
    }
}
