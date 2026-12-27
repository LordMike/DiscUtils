using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace CorpusTests.SelfTests;

/// <summary>A set made for a test, in a temporary folder. JSON is written with ' for ".</summary>
internal sealed class TemporarySet : IDisposable
{
    public const string Volume = "{'volume':{'format':'x','label':'L'}}";

    public string Folder { get; } = Directory.CreateTempSubdirectory("corpus-").FullName;

    public CorpusSet Set(string format = "selftest", string? images = null, params string[] only) => new(format, Folder, images, only);

    /// <summary>Writes a manifest without images, and its listing.</summary>
    public Fixture Add(string name, string expect, string[] listing, string mount = "")
    {
        Manifest(name, expect, mount);
        File.WriteAllLines(Path.Combine(Folder, name + ".jsonl"), listing.Select(line => line.Replace('\'', '"')));
        return Set().Load(name);
    }

    public void Manifest(string name, string expect = "{'open':'ok','cases':[]}", string mount = "", params string[] images)
    {
        var files = string.Join(',', images.Select(image => $"{{'file':'{image}','role':'image'}}"));
        File.WriteAllText(Path.Combine(Folder, name + ".manifest.json"),
            $"{{'images':[{files}],'views':[{{'file':'{name}.jsonl','mount':[{mount}]}}],'expect':{expect}}}".Replace('\'', '"'));
    }

    public void Dispose() => Directory.Delete(Folder, true);

    public static JsonObject Json(string text) => JsonNode.Parse(text.Replace('\'', '"'))!.AsObject();
}
