// SPDX-License-Identifier: 0BSD
using System.Buffers;
using System.CommandLine;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

namespace NeversoftMultitool.CLI;

internal static class Ps2ShadowPacketCommand
{
    internal static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Ps2ShadowPacket.Input") };
        var member = new Option<string?>("--entry") { Description = CliHelp.Get("CLI.Ps2ShadowPacket.Entry") };
        var records = new Option<bool>("--records") { Description = CliHelp.Get("CLI.Ps2ShadowPacket.Records") };
        var output = new Option<string?>("-o", "--output") { Description = CliHelp.Get("CLI.Ps2ShadowPacket.Output") };
        var command = new Command("shadow-packet", CliHelp.Get("CLI.Ps2ShadowPacket.Help")) { input, member, records, output };
        command.SetAction((result, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(member), result.GetValue(output),
                result.GetValue(records), result.InvocationConfiguration, token));
        });
        return command;
    }

    private static int Execute(string input, string? member, string? output, bool records,
        InvocationConfiguration configuration, CancellationToken token)
    {
        try
        {
            var path = Path.GetFullPath(input);
            var packet = Read(path, member, token);
            if (output is null)
            {
                var buffer = new ArrayBufferWriter<byte>();
                using var json = new Utf8JsonWriter(buffer);
                Write(json, packet, records, token);
                configuration.Output.WriteLine(Encoding.UTF8.GetString(buffer.WrittenSpan));
            }
            else
            {
                var destination = Path.GetFullPath(output);
                var protectedPaths = member is null ? new[] { path } : PakArchive.GetProtectedSourcePaths(path);
                SourceSafeOutputFile.WriteTransactionally(destination, protectedPaths, temporaryFile =>
                {
                    using var stream = File.Create(temporaryFile);
                    using var json = new Utf8JsonWriter(stream);
                    Write(json, packet, records, token);
                }, token);
                configuration.Output.WriteLine(destination);
            }
            return 0;
        }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidDataException or
                                      UnauthorizedAccessException or NotSupportedException)
        {
            configuration.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static Ps2ShadowPacket Read(string path, string? member, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (member is null)
        {
            using var input = File.OpenRead(path);
            return Ps2ShadowPacket.Read(input, token);
        }

        var normalized = AssetSource.NormalizeRelativeCompanionPath(member) ??
                         throw new ArgumentException(CliHelp.Format("CLI.Ps2ShadowPacket.EntryInvalid", member));
        var archive = ArchiveAssetBackend.TryOpen(path);
        using var owner = archive?.FileSystem;
        if (archive is not { Type: ArchiveAssetType.Pak })
        {
            throw new InvalidDataException(CliHelp.Get("CLI.Ps2ShadowPacket.PakRequired"));
        }
        var matches = archive.FindAllByName(Path.GetFileName(normalized))
            .Where(entry => entry.FullName.Replace('\\', '/').Equals(normalized, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (matches is not [var selected] || selected.PakTypeHash != 0x2F1A6A09 ||
            selected.Size > Ps2ShadowPacket.MaximumBytes)
        {
            throw new InvalidDataException(CliHelp.Format("CLI.Ps2ShadowPacket.EntryInvalid", member));
        }

        using var packet = new ArchiveAssetSource(archive, selected).OpenRead(token);
        return Ps2ShadowPacket.Read(packet, token);
    }

    private static void Write(Utf8JsonWriter json, Ps2ShadowPacket packet, bool records, CancellationToken token)
    {
        json.WriteStartObject();
        json.WriteString("schema", "neversoft.ps2.shadowPacket");
        json.WriteNumber("version", 1);
        json.WriteString("dmaTag", packet.DmaTag.ToString("X8", CultureInfo.InvariantCulture));
        json.WriteString("tagWord14", packet.TagWord14.ToString("X8", CultureInfo.InvariantCulture));
        json.WriteString("unpack", packet.LaneBytes == 2 ? "V4_16" : "V4_32");
        json.WriteNumber("trailingPaddingBytes", packet.PaddingBytes);
        json.WriteNumber("recordCount", packet.Batches.Sum(batch => batch.RecordCount));
        var geometry = records ? new InputGeometrySummary() : null;
        json.WriteStartArray("batches");
        foreach (var batch in packet.Batches)
        {
            token.ThrowIfCancellationRequested();
            json.WriteStartObject();
            json.WriteNumber("commandOffset", batch.CommandOffset);
            json.WriteNumber("recordCount", batch.RecordCount);
            if (geometry is not null)
            {
                WriteRecords(json, batch.Records.Span, packet.LaneBytes, geometry);
            }
            json.WriteEndObject();
        }
        json.WriteEndArray();
        geometry?.Write(json, packet.LaneBytes);
        json.WriteEndObject();
        json.Flush();
    }

    private static void WriteRecords(Utf8JsonWriter json, ReadOnlySpan<byte> bytes, int laneBytes,
        InputGeometrySummary geometry)
    {
        json.WriteStartArray("records");
        for (var offset = 0; offset < bytes.Length; offset += laneBytes * 4)
        {
            var record = Ps2ShadowRecord.Read(bytes[offset..], laneBytes);
            geometry.Add(record);
            json.WriteStartArray();
            json.WriteNumberValue(record.X);
            json.WriteNumberValue(record.Y);
            json.WriteNumberValue(record.Z);
            json.WriteNumberValue(record.W);
            json.WriteEndArray();
        }
        json.WriteEndArray();
    }

    private sealed class InputGeometrySummary
    {
        private Vector3 _min = new(float.PositiveInfinity);
        private Vector3 _max = new(float.NegativeInfinity);
        private readonly SortedSet<int> _matrixBases = [];
        private int _nonfinitePositions;

        internal void Add(Ps2ShadowRecord record)
        {
            var point = record.Position;
            if (float.IsFinite(point.X) && float.IsFinite(point.Y) && float.IsFinite(point.Z))
            {
                _min = Vector3.Min(_min, point);
                _max = Vector3.Max(_max, point);
            }
            else
            {
                _nonfinitePositions++;
            }

            if (record.MatrixBase is { } address)
            {
                _matrixBases.Add(address);
            }
        }

        internal void Write(Utf8JsonWriter json, int laneBytes)
        {
            json.WriteStartObject("thawPs2InputGeometry");
            json.WriteString("positionEncoding", laneBytes == 2 ? "signed16DividedBy16" : "float32");
            json.WriteNumber("nonfinitePositionCount", _nonfinitePositions);
            if (float.IsFinite(_min.X))
            {
                WriteVector(json, "min", _min);
                WriteVector(json, "max", _max);
            }

            if (laneBytes == 2)
            {
                json.WriteStartArray("matrixBaseQwords");
                foreach (var address in _matrixBases)
                {
                    json.WriteNumberValue(address);
                }
                json.WriteEndArray();
            }

            json.WriteEndObject();
        }

        private static void WriteVector(Utf8JsonWriter json, string name, Vector3 point)
        {
            json.WriteStartArray(name);
            json.WriteNumberValue(point.X);
            json.WriteNumberValue(point.Y);
            json.WriteNumberValue(point.Z);
            json.WriteEndArray();
        }
    }
}
