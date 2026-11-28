// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Resolves menu sign checksums through the original sprite-loading script and its selected PRE.</summary>
internal sealed class PspRemixParkSigns
{
    private readonly PspRemixParkSources _sources;
    private readonly Dictionary<uint, string> _paths;
    private readonly AssetSource? _package;
    private readonly byte[]? _bytes;
    private readonly IReadOnlyList<ArchiveEntry> _entries;

    private PspRemixParkSigns(PspRemixParkSources sources, Dictionary<uint, string> paths, AssetSource? package,
        byte[]? bytes, IReadOnlyList<ArchiveEntry> entries)
    {
        _sources = sources;
        _paths = paths;
        _package = package;
        _bytes = bytes;
        _entries = entries;
    }

    internal static PspRemixParkSigns? Read(PspRemixParkSources sources, CancellationToken token) =>
        Read(sources, "load_level_select_textures_to_main_memory", "Levelselect.pre", "LevelSelectSprites", token);

    internal static PspRemixParkSigns? ReadSkaterIcons(PspRemixParkSources sources, CancellationToken token) =>
        Read(sources, "load_select_skater_textures_to_main_memory", "MainmenuSprites.pre", "MainMenuSprites", token);

    private static PspRemixParkSigns? Read(PspRemixParkSources sources, string loader, string packageName,
        string spriteDirectory, CancellationToken token)
    {
        try
        {
            if (sources.ReadQb(PspRemixParkPaths.Sprites, token) is not { } qb ||
                new Thps3ProQb(qb, token).Function(QbChecksum.HashLower(loader)) is not { } body)
            {
                return null;
            }
            var commands = body.Span;
            var paths = new Dictionary<uint, string>();
            var sawPackage = false;
            var sawLoad = false;
            var sawTextures = false;
            for (var i = 0; i < commands.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                if (Thps3ProQb.Named(commands[i], "pre_file"))
                {
                    if (sawPackage || i + 2 >= commands.Length || !Thps3ProQb.Assigns(commands, i, "pre_file", QbTokenType.String) ||
                        !string.Equals(commands[i + 2].StringValue, packageName, StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }
                    sawPackage = true;
                }
                else if (Thps3ProQb.Named(commands[i], "load_array_of_textures"))
                {
                    sawLoad = true;
                }
                else if (Thps3ProQb.Named(commands[i], "textures"))
                {
                    if (sawTextures || i + 2 >= commands.Length || !Thps3ProQb.Assigns(commands, i, "textures", QbTokenType.StartArray))
                    {
                        return null;
                    }
                    sawTextures = true;
                    i += 3;
                    for (; i < commands.Length && commands[i].Type == QbTokenType.String; i++)
                    {
                        var path = commands[i].StringValue?.Replace('\\', '/');
                        var components = path?.Split('/');
                        if (components is not [var directory, var sign] || !directory.Equals(spriteDirectory, StringComparison.OrdinalIgnoreCase)
                            || sign.Length == 0 || !sign.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
                            || !paths.TryAdd(QbChecksum.HashLower(sign), $"images/{path}.img.psp"))
                        {
                            return null;
                        }
                    }
                    if (i >= commands.Length || commands[i].Type != QbTokenType.EndArray)
                    {
                        return null;
                    }
                }
            }
            if (!sawPackage || !sawLoad || !sawTextures)
            {
                return null;
            }

            var package = sources.FindFile("pre/" + packageName);
            if (package is null)
            {
                // A fully extracted data tree may retain just its logical image paths.
                return new(sources, paths, null, null, []);
            }
            var bytes = PspRemixParkSources.ReadSmall(package, token);
            if (!CompressedPreArchive.IsCompressedPre(bytes))
            {
                return null;
            }
            var entries = CompressedPreArchive.GetFileList(bytes);
            token.ThrowIfCancellationRequested();
            return new(sources, paths, package, bytes, entries);
        }
        catch (Exception error) when (PspRemixParkSources.OptionalFailure(error))
        {
            return null;
        }
    }

    internal AssetSource? Find(uint sign, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_paths.TryGetValue(sign, out var path))
        {
            return null;
        }
        if (_package is null)
        {
            return _sources.FindFile(path);
        }
        var matches = _entries.Where(e => e.FullName.Replace('\\', '/').Equals(path, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (matches is not [{ Size: > 0 and <= 1024 * 1024 } entry])
        {
            return null;
        }
        var storedSize = ArchiveEntryDecoder.GetStoredSize(ArchiveAssetType.CompressedPre, entry);
        var stored = _bytes!.AsSpan(checked((int)entry.Offset), checked((int)storedSize)).ToArray();
        var pixels = ArchiveEntryDecoder.Decode(ArchiveAssetType.CompressedPre, entry, stored);
        token.ThrowIfCancellationRequested();
        return new BufferedAssetSource($"{_package.DisplayName}::{entry.FullName}", entry.Name, pixels);
    }
}
