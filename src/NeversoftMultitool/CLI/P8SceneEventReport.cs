using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record P8SceneEventReport(string Source, IReadOnlyList<P8LevelEventReport> Levels)
{
    internal static int Write(string source, string output, IReadOnlyList<P8Level> levels,
        CancellationToken token)
    {
        var paths = SourceSafeOutputFile.PrepareSources([source], token);
        var destination = Path.Combine(output, "route-events.json");
        paths.RejectAliases(destination);
        var report = new P8SceneEventReport(Path.GetFullPath(source), levels.Select(level =>
        {
            token.ThrowIfCancellationRequested();
            return new P8LevelEventReport(level.Index, level.ResourceId, level.Strips.Select(strip =>
                new P8StripEventReport(strip.Index, strip.Events.Select(ReadEvent).ToArray())).ToArray());
        }).ToArray());
        SourceSafeOutputFile.WriteTransactionally(destination, paths, temporary =>
        {
            using var stream = File.Create(temporary);
            JsonSerializer.Serialize(stream, report, P8SceneJsonContext.Default.P8SceneEventReport);
        }, token);
        return report.Levels.Sum(level => level.Strips.Sum(strip => strip.Events.Count));
    }

    private static P8RouteEventReport ReadEvent(P8PathEvent item)
    {
        if (item.Kind is not (4 or 5))
        {
            return new P8RouteEventReport(item);
        }

        var bytes = Convert.FromHexString(item.PayloadHex);
        return item.Kind == 4
            ? new P8RouteEventReport(item, ReadChoices(bytes))
            : new P8RouteEventReport(item, DestinationDistance: BinaryPrimitives.ReadUInt16BigEndian(bytes) * 50);
    }

    private static P8RouteChoice[]? ReadChoices(ReadOnlySpan<byte> bytes)
    {
        if (bytes is [2, > 0 and < 128 and var mask, var routeByte])
        {
            return [Choice(null, mask, routeByte)];
        }

        // These are the section tags used by the retail route evaluator. Keep any other record as raw source bytes.
        return bytes is [14, (byte)'E', (byte)':', var eMask, var eRoute, (byte)'/',
                          (byte)'M', (byte)':', var mMask, var mRoute, (byte)'/',
                          (byte)'H', (byte)':', var hMask, var hRoute] &&
               eMask is > 0 and < 128 && mMask is > 0 and < 128 && hMask is > 0 and < 128
            ? [Choice('E', eMask, eRoute), Choice('M', mMask, mRoute), Choice('H', hMask, hRoute)]
            : null;
    }

    private static P8RouteChoice Choice(char? selector, byte mask, byte routeByte) =>
        new(selector, Enumerable.Range(0, 8).Where(index => (mask & 1 << index) != 0).ToArray(), routeByte);
}

internal sealed record P8LevelEventReport(int Index, int ResourceId, IReadOnlyList<P8StripEventReport> Strips);

internal sealed record P8StripEventReport(int Index, IReadOnlyList<P8RouteEventReport> Events);

internal sealed record P8RouteEventReport(P8PathEvent Source,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] P8RouteChoice[]? Choices = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DestinationDistance = null);

internal sealed record P8RouteChoice(char? Selector, IReadOnlyList<int> SetBits, byte RouteByte);
