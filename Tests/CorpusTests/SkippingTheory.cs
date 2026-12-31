using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace CorpusTests;

/// <summary>Ends a row of a <see cref="CorpusTheoryAttribute" /> as skipped, with the message as the reason: xunit 2 itself can skip only before a test runs.</summary>
public sealed class NotJudgedException(string why) : Exception(why);

/// <summary>Makes the test cases of <see cref="CorpusTheoryAttribute" />. Found by its name.</summary>
public sealed class SkippingTheoryDiscoverer(IMessageSink diagnostics) : TheoryDiscoverer(diagnostics)
{
    /// <inheritdoc />
    protected override IEnumerable<IXunitTestCase> CreateTestCasesForTheory(
        ITestFrameworkDiscoveryOptions discoveryOptions, ITestMethod testMethod, IAttributeInfo theoryAttribute) =>
        [new SkippingTheory(DiagnosticMessageSink, discoveryOptions.MethodDisplayOrDefault(), discoveryOptions.MethodDisplayOptionsOrDefault(), testMethod)];
}

/// <summary>A theory whose rows count as skipped when they end with a <see cref="NotJudgedException" />.</summary>
public sealed class SkippingTheory : XunitTheoryTestCase
{
    /// <summary>For the deserializer of xunit.</summary>
    [Obsolete("For the deserializer of xunit."), EditorBrowsable(EditorBrowsableState.Never)]
    public SkippingTheory()
    {
    }

    internal SkippingTheory(IMessageSink diagnostics, TestMethodDisplay display, TestMethodDisplayOptions options, ITestMethod method)
        : base(diagnostics, display, options, method)
    {
    }

    /// <inheritdoc />
    public override async Task<RunSummary> RunAsync(
        IMessageSink diagnosticMessageSink, IMessageBus messageBus, object[] constructorArguments, ExceptionAggregator aggregator, CancellationTokenSource cancellationTokenSource)
    {
        var bus = new Bus(messageBus);
        var summary = await base.RunAsync(diagnosticMessageSink, bus, constructorArguments, aggregator, cancellationTokenSource).ConfigureAwait(false);
        summary.Failed -= bus.Skipped;
        summary.Skipped += bus.Skipped;
        return summary;
    }

    // The outer bus is xunit's own, which it disposes.
    private sealed class Bus(IMessageBus outer) : IMessageBus
    {
        private int _skipped;

        public int Skipped => _skipped;

        public bool QueueMessage(IMessageSinkMessage message)
        {
            if (message is ITestFailed failed && failed.ExceptionTypes.FirstOrDefault() == typeof(NotJudgedException).FullName)
            {
                Interlocked.Increment(ref _skipped);
                return outer.QueueMessage(new TestSkipped(failed.Test, failed.Messages[0]));
            }

            return outer.QueueMessage(message);
        }

        public void Dispose()
        {
        }
    }
}
