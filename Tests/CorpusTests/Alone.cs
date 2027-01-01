using System;
using System.Threading;

namespace CorpusTests;

/// <summary>
/// Repeats a row by itself when it ran out of memory or time. Others run at the same time as it, and none may be blamed for what they took.
/// </summary>
internal static class Alone
{
    private static readonly ReaderWriterLockSlim Rows = new();

    /// <summary>Whether the row of this thread runs by itself, so that what it says of time and memory counts.</summary>
    public static bool IsAlone => Rows.IsWriteLockHeld;

    /// <summary>Runs a row, and once more without others when it asks for that or memory ran out.</summary>
    public static void IfNeeded(Action row)
    {
        Rows.EnterReadLock();
        try
        {
            row();
            return;
        }
        catch (Exception e) when (e is AgainException || IsNoMemory(e))
        {
        }
        finally
        {
            Rows.ExitReadLock();
        }

        Rows.EnterWriteLock();
        try
        {
            // What the others took goes back first. An ordinary collection keeps memory for later, and it counts for the limit of the process.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            row();
        }
        finally
        {
            Rows.ExitWriteLock();
        }
    }

    /// <summary>Whether memory ran out, also below another exception.</summary>
    public static bool IsNoMemory(Exception e) => e.GetBaseException() is OutOfMemoryException;
}

/// <summary>Asks for the row to be run alone.</summary>
internal sealed class AgainException : Exception;
