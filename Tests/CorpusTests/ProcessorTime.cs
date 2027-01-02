using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CorpusTests;

/// <summary>
/// The processor time that a thread has used, which another thread can ask for. Other work on the computer makes a reader wait, and the clock counts
/// that. This does not. Only Windows gives it here: elsewhere the clock alone counts.
/// </summary>
internal sealed class ProcessorTime
{
    private const uint QueryLimitedInformation = 0x0800;

    private readonly SafeWaitHandle _thread;

    private ProcessorTime(SafeWaitHandle thread) => _thread = thread;

    /// <summary>That of the thread that calls this. Null: the system does not give it.</summary>
    public static ProcessorTime? OfThisThread()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var thread = OpenThread(QueryLimitedInformation, false, GetCurrentThreadId());
        return thread.IsInvalid ? null : new(thread);
    }

    /// <summary>What the thread has used until now, also when it has ended.</summary>
    public TimeSpan Now => GetThreadTimes(_thread, out _, out _, out var kernel, out var user)
        ? TimeSpan.FromTicks(kernel + user)
        : throw new InvalidOperationException($"GetThreadTimes gives error {Marshal.GetLastPInvokeError()}.");

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeWaitHandle OpenThread(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(SafeWaitHandle thread, out long created, out long ended, out long kernel, out long user);
}

/// <summary>What the reading of a disk took.</summary>
/// <param name="Took">The time by the clock.</param>
/// <param name="Used">The processor time of the reader. Where the system does not give it, the time by the clock.</param>
/// <param name="MostIdle">The longest processor time in which the reader did not get on, to a tenth of a second.</param>
/// <param name="MostAllocated">The most bytes that were allocated between two signs that the reader gets on.</param>
public sealed record Measures(TimeSpan Took, TimeSpan Used, TimeSpan MostIdle, long MostAllocated);
