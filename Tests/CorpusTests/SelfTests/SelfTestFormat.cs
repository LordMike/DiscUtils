using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading;

namespace CorpusTests.SelfTests;

/// <summary>A reader that gives /a, /b and /c, and does with /b what the mount option <c>do</c> says.</summary>
internal sealed class SelfTestFormat : CorpusFormat<SelfTestReader>
{
    public override string Name => "selftest";

    public override IReadOnlyList<Gap> Gaps => [new("atime", "whole seconds", TimeSpan.FromSeconds(1)), new("nlink", "always 0", Defect: true),
        new("past-end", "always", Defect: true), new("serial", "always 0", Defect: true), new("mode_octal", "made up", Defect: true, Path: "/")];

    public override bool CanSee(JsonObject expectedLine) => expectedLine["hidden"] is null;

    public override Aside? Beside(Fixture fixture, ExpectCase known, JsonObject? volume) => (string?)volume?["aside"] switch
    {
        "wrong" when known.WholeVolume => new("aside", "it differs"),
        "not-tested" when known.WholeVolume => Aside.NotTested,
        _ => null,
    };

    public override bool CanAsk(Fixture fixture) => fixture.MountOption("do") != "what-the-api-cannot";

    protected override Func<SelfTestReader> Opening(Fixture fixture, FixtureDisks disks)
    {
        var what = fixture.NeedMountOption("do");
        return () =>
        {
            if (what == "hang-open")
            {
                Thread.Sleep(Timeout.Infinite);
            }

            return what == "refuse" ? throw new InvalidDataException("no volume") : new() { What = what };
        };
    }

    protected override void Observe(SelfTestReader reader, Fixture fixture, Observation into)
    {
        if (reader.What.StartsWith("stage-", StringComparison.Ordinal))
        {
            into.AddStage(new("extra", (own, _) => Do((SelfTestReader)own, [], into)));
        }

        foreach (var path in new[] { "/a", "/b", "/c" })
        {
            var line = into.Add(path);
            line["size"] = 1L;
            into.Content(line, reader, with =>
            {
                if (with.What == "hang-again" && path == "/b" && with != reader)
                {
                    Thread.Sleep(Timeout.Infinite);
                }

                return with.IsSpoilt ? throw new IOException("spoilt") : new MemoryStream([(byte)path[1]]);
            });
            if (path == "/b" && !reader.What.StartsWith("stage-", StringComparison.Ordinal))
            {
                into.Step("read", line, () => Do(reader, line, into));
            }
        }
    }

    private static void Do(SelfTestReader reader, JsonObject line, Observation into)
    {
        switch (reader.What)
        {
            case "stage-hangs":
            case "hang":
                Thread.Sleep(Timeout.Infinite);
                break;
            case "stage-dies":
            case "overflow":
                Overflow(0);
                break;
            case "memory":
                GC.KeepAlive(new byte[1 << 30]);
                break;
            case "stage-spoils-its-reader":
                reader.IsSpoilt = true;
                break;
            case "stage-throws":
                throw new IOException("not expected");
            case "stage-is-late":
                while (true)
                {
                    Thread.Sleep(50);
                    into.Progress();
                }

            case "slow":
                while (true)
                {
                    into.Step("lstat", line, () => Thread.Sleep(50));
                }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    private static int Overflow(int depth) => Overflow(depth + 1) + 1;
}

/// <summary>What <see cref="SelfTestFormat" /> opens.</summary>
internal sealed class SelfTestReader
{
    public required string What { get; init; }

    /// <summary>Whether it gives no file any more.</summary>
    public bool IsSpoilt { get; set; }
}
