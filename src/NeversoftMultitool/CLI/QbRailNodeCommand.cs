// SPDX-License-Identifier: 0BSD
using System.Buffers;
using System.CommandLine;
using System.Numerics;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.QbKey;

namespace NeversoftMultitool.CLI;

/// <summary>Inspects the recorded rail nodes in one loose or exactly-selected RNB table.</summary>
internal static class QbRailNodeCommand
{
    internal static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.QbRails.Input") };
        var member = new Option<string?>("--entry") { Description = CliHelp.Get("CLI.QbRails.Entry") };
        var output = new Option<string?>("-o", "--output") { Description = CliHelp.Get("CLI.QbRails.Output") };
        var names = new Option<bool>("--resolve-names") { Description = CliHelp.Get("CLI.QbRails.ResolveNames") };
        var command = new Command("rails", CliHelp.Get("CLI.QbRails.Help")) { input, member, output, names };
        command.SetAction((result, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(member), result.GetValue(output),
                result.GetValue(names), result.InvocationConfiguration, token));
        });
        return command;
    }

    private static int Execute(string input, string? member, string? output, bool names,
        InvocationConfiguration invocation, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(input);
            if (!HasRailSuffix(member ?? path))
            {
                throw new ArgumentException(CliHelp.Get("CLI.QbRails.InvalidInput"));
            }
            var table = member is null ? ReadTable(new FileSystemAssetSource(path), token) : ReadMember(path, member, token);

            if (output is null)
            {
                var buffer = new ArrayBufferWriter<byte>();
                using var writer = new Utf8JsonWriter(buffer);
                Write(writer, table, names, token);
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
                    Write(writer, table, names, token);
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

    private static bool HasRailSuffix(string name)
    {
        static bool IsRail(string suffix) => suffix is ".rnb" or ".rnb_lvl" or ".rnb_mdl";

        var suffix = Path.GetExtension(name).ToLowerInvariant();
        return IsRail(suffix) || (suffix is ".ps2" or ".wpc" or ".psp" or ".ps3" or ".xen" or ".ngc" or ".wii" &&
                                  IsRail(Path.GetExtension(Path.GetFileNameWithoutExtension(name)).ToLowerInvariant()));
    }

    private static QbRailNodeTable ReadMember(string path, string member, CancellationToken token)
    {
        var archive = ArchiveAssetBackend.TryOpen(path);
        using var owner = archive?.FileSystem;
        if (archive is not { Type: ArchiveAssetType.Pak })
        {
            throw new InvalidDataException(CliHelp.Get("CLI.QbRails.PakRequired"));
        }
        var normalized = member.Replace('\\', '/');
        var matches = archive.FindAllByName(Path.GetFileName(normalized))
            .Where(entry => entry.FullName.Replace('\\', '/').Equals(normalized, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (matches is not [var selected] || selected.PakTypeHash is not (0x91E1028D or 0x33180544 or 0x4A2E1FA0))
        {
            throw new InvalidDataException(CliHelp.Format("CLI.QbRails.EntryNotUnique", member));
        }
        if (selected.Size > QbRailNodeTable.MaxBytes)
        {
            throw new InvalidDataException(CliHelp.Get("CLI.QbRails.FileTooLarge"));
        }
        return ReadTable(new ArchiveAssetSource(archive, selected), token);
    }

    private static QbRailNodeTable ReadTable(AssetSource asset, CancellationToken token)
    {
        using var source = asset.OpenRead(token);
        if (source.Length > QbRailNodeTable.MaxBytes)
        {
            throw new InvalidDataException(CliHelp.Get("CLI.QbRails.FileTooLarge"));
        }
        var bytes = new byte[(int)source.Length];
        source.ReadExactly(bytes);
        return QbRailNodeTable.Read(bytes, token);
    }

    private static void Write(Utf8JsonWriter writer, QbRailNodeTable table, bool names, CancellationToken token)
    {
        writer.WriteStartObject();
        writer.WriteString("schema", "neversoft.qb.railNodes");
        writer.WriteNumber("schemaVersion", 1);
        writer.WriteString("byteOrder", "little");
        WriteOptionalWord(writer, "headerWord04", table.HeaderWord04);
        writer.WriteStartArray("entries");
        for (var index = 0; index < table.Entries.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var entry = table.Entries[index];
            writer.WriteStartObject();
            writer.WriteNumber("index", index);
            WriteVector(writer, "vector00", entry.Vector00);
            WriteVector(writer, "vector10", entry.Vector10);
            WriteVector(writer, "vector20", entry.Vector20);
            WriteVector(writer, "vector30", entry.Vector30);
            writer.WriteString("flags", $"0x{entry.Flags:X8}");
            WriteKey(writer, "nameKey", "nodeName", entry.NameKey, names);
            WriteKey(writer, "terrainKey", "terrainName", entry.TerrainKey, names);
            writer.WriteString("word4C", $"0x{entry.Word4C:X8}");
            writer.WriteNumber("word50", entry.Word50);
            writer.WriteNumber("word54", entry.Word54);
            WriteOptionalWord(writer, "link50", entry.Link50);
            WriteOptionalWord(writer, "link54", entry.Link54);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteString("trailerHex", Convert.ToHexString(table.Trailer.Span));
        writer.WriteEndObject();
        writer.Flush();
    }

    private static void WriteOptionalWord(Utf8JsonWriter writer, string label, uint? word)
    {
        if (word is { } value)
        {
            writer.WriteNumber(label, value);
        }
        else
        {
            writer.WriteNull(label);
        }
    }

    private static void WriteVector(Utf8JsonWriter writer, string label, Vector4 value)
    {
        writer.WriteStartArray(label);
        writer.WriteNumberValue(value.X);
        writer.WriteNumberValue(value.Y);
        writer.WriteNumberValue(value.Z);
        writer.WriteNumberValue(value.W);
        writer.WriteEndArray();
    }

    private static void WriteKey(Utf8JsonWriter writer, string keyLabel, string nameLabel, uint key, bool names)
    {
        writer.WriteString(keyLabel, $"0x{key:X8}");
        if (names && QbKey.TryResolve(key) is { } name)
        {
            writer.WriteString(nameLabel, name);
        }
    }
}
