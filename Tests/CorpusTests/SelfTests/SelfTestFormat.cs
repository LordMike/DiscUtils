using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading;

namespace CorpusTests.SelfTests;

/// <summary>A reader that gives /a, /b and /c, and does with /b what the mount option <c>do</c> says.</summary>
internal sealed class SelfTestFormat : CorpusFormat<string>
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

    protected override Func<string> Opening(Fixture fixture, FixtureDisks disks)
    {
        var what = fixture.NeedMountOption("do");
        return () =>
        {
            if (what == "hang-open")
            {
                Thread.Sleep(Timeout.Infinite);
            }

            return what == "refuse" ? throw new InvalidDataException("no volume") : what;
        };
    }

    protected override void Observe(string reader, Fixture fixture, Observation into)
    {
        foreach (var path in new[] { "/a", "/b", "/c" })
        {
            var line = into.Add(path);
            line["size"] = 1L;
            var isOpened = false;
            into.Content(line, () =>
            {
                if (reader == "hang-again" && path == "/b" && isOpened)
                {
                    Thread.Sleep(Timeout.Infinite);
                }

                isOpened = true;
                return new MemoryStream([(byte)path[1]]);
            });
            if (path == "/b")
            {
                into.Step("read", line, () => Do(reader, line, into));
            }
        }
    }

    private static void Do(string what, JsonObject line, Observation into)
    {
        switch (what)
        {
            case "hang":
                Thread.Sleep(Timeout.Infinite);
                break;
            case "overflow":
                Overflow(0);
                break;
            case "memory":
                GC.KeepAlive(new byte[1 << 30]);
                break;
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
