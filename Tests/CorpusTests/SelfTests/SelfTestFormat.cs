using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;

namespace CorpusTests.SelfTests;

/// <summary>A reader that gives /a, /b and /c, and does with /b what the mount option <c>do</c> says.</summary>
internal sealed class SelfTestFormat : CorpusFormat<SelfTestReader>
{
    /// <summary>Milliseconds that are longer than any limit of the self-tests. After it the thread ends, as one that is stuck keeps others from being read.</summary>
    private const int Long = 6_000;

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
                Hang();
            }

            return what == "refuse" ? throw new InvalidDataException("no volume") : new() { What = what };
        };
    }

    protected override void Observe(SelfTestReader reader, Fixture fixture, Observation into)
    {
        foreach (var path in new[] { "/a", "/b", "/c" })
        {
            var line = into.Add(path);
            line["size"] = 1L;
            into.Content(line, reader, with =>
            {
                // The second reader is the one of the other orders. In turns it opens the file for the second time.
                if (path == "/b" && with != reader && (with.What == "hang-again" || with.What == "hang-in-turns" && ++with.Opened == 2))
                {
                    Hang();
                }

                return new MemoryStream([(byte)path[1]]);
            });
            if (path == "/b")
            {
                into.Step("read", line, () => Do(reader, line, into));
            }
        }
    }

    private static void Hang() => Thread.Sleep(Long);

    private static void Do(SelfTestReader reader, JsonObject line, Observation into)
    {
        switch (reader.What)
        {
            case "hang":
                Hang();
                break;
            case "hang-busy":
                for (var start = Environment.TickCount64; Environment.TickCount64 - start < Long;)
                {
                }

                break;
            case "memory":
                throw new OutOfMemoryException();
            case "waits":
                Thread.Sleep(1200);
                break;
            case "much-memory":
                GC.KeepAlive(new byte[300 << 20]);
                break;
            case "much-in-parts":
                for (var i = 0; i < 300; i++)
                {
                    GC.KeepAlive(new byte[1 << 20]);
                    into.Progress();
                }

                break;
            case "slow":
                while (true)
                {
                    into.Step("lstat", line, () => Thread.Sleep(50));
                }
        }
    }
}

/// <summary>What <see cref="SelfTestFormat" /> opens.</summary>
internal sealed class SelfTestReader
{
    public required string What { get; init; }

    /// <summary>How often it opened /b.</summary>
    public int Opened { get; set; }
}
