// SPDX-License-Identifier: 0BSD
using System.Buffers;
using System.CommandLine;
using System.Numerics;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Script;

namespace NeversoftMultitool.CLI;

/// <summary>Exports the stored geometry of one Neversoft NAV asset as JSON.</summary>
internal static class QbNavigationCommand
{
    internal static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.QbNav.Input") };
        var member = new Option<string?>("--entry") { Description = CliHelp.Get("CLI.QbNav.Entry") };
        var output = new Option<string?>("-o", "--output") { Description = CliHelp.Get("CLI.QbNav.Output") };
        var command = new Command("nav", CliHelp.Get("CLI.QbNav.Help")) { input, member, output };
        command.SetAction((result, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(member), result.GetValue(output),
                result.InvocationConfiguration, token));
        });
        return command;
    }

    private static int Execute(string input, string? member, string? output, InvocationConfiguration invocation,
        CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(input);
            if (!QbNavigationMesh.IsCandidateFileName(member ?? path))
            {
                throw new ArgumentException(CliHelp.Get("CLI.QbNav.InvalidInput"));
            }

            var mesh = member is null
                ? QbNavigationMesh.Read(new FileSystemAssetSource(path), token)
                : ReadMember(path, member, token);
            if (output is null)
            {
                var buffer = new ArrayBufferWriter<byte>();
                using var writer = new Utf8JsonWriter(buffer);
                Write(writer, mesh, token);
                invocation.Output.WriteLine(Encoding.UTF8.GetString(buffer.WrittenSpan));
            }
            else
            {
                var destination = Path.GetFullPath(output);
                var protectedPaths = member is null ? new[] { path } : PakArchive.GetProtectedSourcePaths(path);
                SourceSafeOutputFile.WriteTransactionally(destination, protectedPaths, temporary =>
                {
                    using var stream = File.Create(temporary);
                    using var writer = new Utf8JsonWriter(stream);
                    Write(writer, mesh, token);
                }, token);
                invocation.Output.WriteLine(destination);
            }
            return 0;
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or IOException or
                                      UnauthorizedAccessException or NotSupportedException)
        {
            invocation.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static QbNavigationMesh ReadMember(string path, string selector, CancellationToken token)
    {
        var member = AssetSource.NormalizeRelativeCompanionPath(selector);
        if (member is null)
        {
            throw new ArgumentException(CliHelp.Get("CLI.QbNav.InvalidInput"));
        }
        var archive = ArchiveAssetBackend.TryOpen(path);
        using var owner = archive?.FileSystem;
        if (archive is not { Type: ArchiveAssetType.Pak })
        {
            throw new InvalidDataException(CliHelp.Get("CLI.QbNav.PakRequired"));
        }
        var matches = archive.FindAllByName(Path.GetFileName(member))
            .Where(entry => entry.FullName.Replace('\\', '/').Equals(member, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (matches is not [var selected] || selected.PakTypeHash != QbNavigationMesh.PakTypeHash)
        {
            throw new InvalidDataException(CliHelp.Format("CLI.QbNav.EntryNotUnique", selector));
        }
        if (selected.Size > QbNavigationMesh.MaxBytes)
        {
            throw new InvalidDataException(CliHelp.Get("CLI.QbNav.FileTooLarge"));
        }
        return QbNavigationMesh.Read(new ArchiveAssetSource(archive, selected), token);
    }

    private static void Write(Utf8JsonWriter writer, QbNavigationMesh mesh, CancellationToken token)
    {
        writer.WriteStartObject();
        writer.WriteString("schema", "neversoft.qb.navigationMesh");
        writer.WriteNumber("schemaVersion", 1);
        writer.WriteString("byteOrder", mesh.IsBigEndian ? "big" : "little");
        writer.WriteStartArray("positions");
        foreach (var position in mesh.Positions)
        {
            token.ThrowIfCancellationRequested();
            WriteVector(writer, position);
        }
        writer.WriteEndArray();
        writer.WriteStartArray("triangles");
        foreach (var triangle in mesh.Triangles)
        {
            token.ThrowIfCancellationRequested();
            writer.WriteStartObject();
            writer.WriteStartArray("indices");
            writer.WriteNumberValue(triangle.A);
            writer.WriteNumberValue(triangle.B);
            writer.WriteNumberValue(triangle.C);
            writer.WriteEndArray();
            writer.WritePropertyName("center");
            WriteVector(writer, triangle.Center);
            writer.WriteStartArray("neighbors");
            WriteNeighbor(writer, triangle.NeighborAB);
            WriteNeighbor(writer, triangle.NeighborBC);
            WriteNeighbor(writer, triangle.NeighborCA);
            writer.WriteEndArray();
            writer.WriteStartArray("unknownWords");
            writer.WriteNumberValue(triangle.Word00);
            writer.WriteNumberValue(triangle.Word02);
            writer.WriteNumberValue(triangle.Word04);
            writer.WriteNumberValue(triangle.Word06);
            writer.WriteNumberValue(triangle.Word08);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        WriteSpatial(writer, mesh.Spatial, token);
        writer.WriteEndObject();
        writer.Flush();
    }

    private static void WriteVector(Utf8JsonWriter writer, Vector3 value)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(value.X);
        writer.WriteNumberValue(value.Y);
        writer.WriteNumberValue(value.Z);
        writer.WriteEndArray();
    }

    private static void WriteNeighbor(Utf8JsonWriter writer, ushort? neighbor)
    {
        if (neighbor is { } index)
        {
            writer.WriteNumberValue(index);
        }
        else
        {
            writer.WriteNullValue();
        }
    }

    private static void WriteSpatial(Utf8JsonWriter writer, QbNavigationMesh.SpatialIndex? spatial, CancellationToken token)
    {
        if (spatial is null)
        {
            writer.WriteNull("spatialIndex");
            return;
        }
        writer.WriteStartObject("spatialIndex");
        writer.WriteNumber("minX", spatial.MinX);
        writer.WriteNumber("maxX", spatial.MaxX);
        writer.WriteNumber("minZ", spatial.MinZ);
        writer.WriteNumber("maxZ", spatial.MaxZ);
        writer.WriteNumber("word14", spatial.Word14);
        writer.WriteNumber("word18", spatial.Word18);
        WriteNumbers(writer, "triangleReferences", spatial.TriangleReferences, token);
        WriteNumbers(writer, "rangeOffsets", spatial.RangeOffsets, token);
        writer.WriteEndObject();
    }

    private static void WriteNumbers(Utf8JsonWriter writer, string name, ushort[] values, CancellationToken token)
    {
        writer.WriteStartArray(name);
        foreach (var value in values)
        {
            token.ThrowIfCancellationRequested();
            writer.WriteNumberValue(value);
        }
        writer.WriteEndArray();
    }
}
