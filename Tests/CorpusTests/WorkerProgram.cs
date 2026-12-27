namespace CorpusTests;

/// <summary>The entry point of a corpus test assembly: reads one fixture, see <see cref="CorpusWorker" />.</summary>
internal static class Program
{
    private static int Main(string[] args) => CorpusWorker.Run(args, typeof(Program).Assembly);
}
