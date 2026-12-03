// SPDX-License-Identifier: 0BSD
using System.Buffers;
using System.CommandLine;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.QbKey;

namespace NeversoftMultitool.CLI;

/// <summary>Exports the original node memberships selected by each PFX prefix.</summary>
internal static class QbNodePrefixCommand
{
    internal static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.QbPrefixes.Input") };
        var member = new Option<string?>("--entry") { Description = CliHelp.Get("CLI.QbPrefixes.Entry") };
        var output = new Option<string?>("-o", "--output") { Description = CliHelp.Get("CLI.QbPrefixes.Output") };
        var byteOrder = new Option<string?>("--byte-order") { Description = CliHelp.Get("CLI.QbPrefixes.ByteOrder") };
        var names = new Option<bool>("--resolve-names") { Description = CliHelp.Get("CLI.QbPrefixes.ResolveNames") };
        var command = new Command("prefixes", CliHelp.Get("CLI.QbPrefixes.Help")) { input, member, output, byteOrder, names };
        command.SetAction((result, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(member), result.GetValue(output),
                result.GetValue(byteOrder), result.GetValue(names), result.InvocationConfiguration, token));
        });
        return command;
    }

    private static int Execute(string input, string? member, string? output, string? byteOrder, bool resolveNames,
        InvocationConfiguration invocation, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(input);
            var platformOrder = ReadPlatformOrder(member ?? path);
            var order = byteOrder?.ToLowerInvariant() switch
            {
                null => platformOrder,
                "little" => false,
                "big" => true,
                _ => throw new ArgumentException(CliHelp.Get("CLI.QbPrefixes.ByteOrder"))
            };
            var index = member is null
                ? ReadIndex(new FileSystemAssetSource(path), order, token)
                : ReadArchiveMember(path, member, order, token);

            if (output is null)
            {
                var buffer = new ArrayBufferWriter<byte>();
                using var writer = new Utf8JsonWriter(buffer);
                Write(writer, index, resolveNames, token);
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
                    Write(writer, index, resolveNames, token);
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

    private static bool? ReadPlatformOrder(string name)
    {
        var suffix = Path.GetExtension(name).ToLowerInvariant();
        if (suffix == ".pfx")
        {
            return null;
        }
        if (!Path.GetFileNameWithoutExtension(name).EndsWith(".pfx", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(CliHelp.Get("CLI.QbPrefixes.Input"));
        }
        return suffix switch
        {
            ".wpc" or ".ps2" or ".psp" => false,
            ".ngc" or ".xen" or ".ps3" => true,
            _ => throw new ArgumentException(CliHelp.Get("CLI.QbPrefixes.Input"))
        };
    }

    private static QbNodePrefixIndex ReadArchiveMember(string path, string member, bool? order, CancellationToken token)
    {
        var archive = ArchiveAssetBackend.TryOpen(path);
        using var owner = archive?.FileSystem;
        if (archive is not { Type: ArchiveAssetType.Pak })
        {
            throw new InvalidDataException(CliHelp.Get("CLI.QbPrefixes.PakRequired"));
        }
        var normalized = member.Replace('\\', '/');
        var matches = archive.FindAllByName(Path.GetFileName(normalized))
            .Where(entry => entry.FullName.Replace('\\', '/').Equals(normalized, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (matches is not [var selected])
        {
            throw new InvalidDataException(CliHelp.Format("CLI.QbPrefixes.EntryNotUnique", member));
        }
        if (selected.Size > QbNodePrefixIndex.MaxBytes)
        {
            throw new InvalidDataException(CliHelp.Get("CLI.QbPrefixes.FileTooLarge"));
        }
        return ReadIndex(new ArchiveAssetSource(archive, selected), order, token);
    }

    private static QbNodePrefixIndex ReadIndex(AssetSource asset, bool? order, CancellationToken token)
    {
        using var source = asset.OpenRead(token);
        if (source.Length > QbNodePrefixIndex.MaxBytes)
        {
            throw new InvalidDataException(CliHelp.Get("CLI.QbPrefixes.FileTooLarge"));
        }
        var bytes = new byte[(int)source.Length];
        source.ReadExactly(bytes);
        return QbNodePrefixIndex.Read(bytes, order, token);
    }

    private static void Write(Utf8JsonWriter writer, QbNodePrefixIndex index, bool resolveNames, CancellationToken token)
    {
        writer.WriteStartObject();
        writer.WriteString("schema", "neversoft.qb.nodePrefixIndex");
        writer.WriteNumber("schemaVersion", 1);
        writer.WriteString("byteOrder", index.IsBigEndian ? "big" : "little");
        WriteKey(writer, "nodeArrayKey", index.NodeArrayKey, resolveNames);
        writer.WriteStartArray("entries");
        foreach (var entry in index.Entries)
        {
            token.ThrowIfCancellationRequested();
            writer.WriteStartObject();
            WriteKey(writer, "prefixKey", entry.Key, resolveNames);
            writer.WriteNumber("byteOffset", entry.ByteOffset);
            writer.WriteStartArray("nodeIndices");
            foreach (var nodeIndex in entry.NodeIndices.Span)
            {
                writer.WriteNumberValue(nodeIndex);
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
    }

    private static void WriteKey(Utf8JsonWriter writer, string property, uint key, bool resolveNames)
    {
        writer.WriteString(property, $"0x{key:X8}");
        if (resolveNames && QbKey.TryResolve(key) is { } name)
        {
            writer.WriteString(property + "Name", name);
        }
    }
}
