// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Texture.Psp;
using Slfx77.Multitool.Core.Media;
using Key = NeversoftMultitool.Core.QbKey.QbKey;
using Actor = NeversoftMultitool.Core.Formats.Mesh.Psp.PspRemixSkaterPortraits.Actor;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Fixed Project 8 PSP profiles with individual icons from the original main-menu zone.</summary>
internal static class PspProject8SkaterPortraits
{
    private const string Profile = "scripts/game/skater/skater_profile.qb.psp";
    private const string Menu = "scripts/game/menu/skateshop.qb.psp";
    private const string Zone = "worlds/worldzones/z_mainmenu/z_mainmenu.pak.psp";
    private const int IconBytes = 32 + 128 * 64 * 4;

    internal static bool IsInstallMarker(string fileName) =>
        fileName.Equals("qb.pak.psp", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals("levels.qb.psp", StringComparison.OrdinalIgnoreCase);

    internal static string? FindData(string input)
    {
        var script = PspRemixParkPaths.FindLooseSource(input);
        if (script is null || !script.EndsWith(".psp", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return PspRemixParkPaths.DataForManifest(script);
    }

    internal static IReadOnlyList<Actor> ReadInstall(string input, CancellationToken token, bool includePosedPortrait = false)
    {
        token.ThrowIfCancellationRequested();
        if (FindData(input) is { } data)
        {
            var actors = Read(new PspRemixParkSources(data), data, token, includePosedPortrait ? data : null);
            if (actors.Count != 0)
            {
                return actors;
            }
        }

        // Retry the whole disc owner only where the original input permits it; explicit loose selections stay scoped.
        if (PspRemixParkPaths.FindDisc(input) is not { } disc ||
            ArchiveAssetBackend.TryOpen(disc) is not { } archive)
        {
            return [];
        }

        using (archive.FileSystem)
        {
            return ReadArchive(archive, token, includePosedPortrait);
        }
    }

    internal static IReadOnlyList<Actor> ReadArchive(ArchiveAssetBackend archive, CancellationToken token,
        bool includePosedPortrait = false) =>
        PspRemixParkSources.IsDisc(archive)
            ? Read(new PspRemixParkSources(archive), Path.ChangeExtension(archive.ArchivePath, null), token,
                includePosedPortrait ? archive.ArchivePath : null)
            : [];

    internal static IReadOnlyList<Actor> Read(PspRemixParkSources sources, string data, CancellationToken token,
        string? modelOwner = null)
    {
        try
        {
            if (sources.FindFile(Zone) is not { } zone ||
                PspProject8ParkPackage.ReadScripts(sources, token, Profile, Menu) is not { } scripts)
            {
                return [];
            }

            var menu = new Thps3ProQb(scripts.Menu, token);
            if (!UsesSelectIcons(menu))
            {
                return [];
            }

            var profiles = new Thps3ProQb(scripts.Manifest, token).RequireGlobal("master_skater_list");
            var rows = new List<Actor>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var imageType = Key.HashLower(".img");
            var generic = Key.HashLower("sel_secskater");
            var readModel = modelOwner is null ? null : PspProject8SkaterSelection.Reader(sources, modelOwner, token);
            return PspProject8ParkPackage.ReadPackage(zone, package =>
            {
                var images = package.Entries.ToLookup(entry => entry.PakAssetChecksum);
                foreach (var row in profiles.Elements())
                {
                    token.ThrowIfCancellationRequested();
                    if (!row.Flag("is_pro") || row.Flag("not_in_frontend") || row.Field("select_icon") is not { } icon ||
                        icon.Key == generic)
                    {
                        continue;
                    }

                    if (images[icon.Key].Take(2).ToArray() is not [{ Size: IconBytes, InCompanion: false } image] ||
                        image.PakTypeHash != imageType)
                    {
                        continue;
                    }

                    using var stream = package.OpenRead(image, token);
                    var bytes = new byte[IconBytes];
                    stream.ReadExactly(bytes);
                    if (!IsPortrait(bytes))
                    {
                        continue;
                    }

                    var identity = row.Require("name");
                    var id = identity.Name;
                    if (!id.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                    {
                        id = $"0x{identity.Key:x8}";
                    }

                    id = id.ToLowerInvariant();
                    if (!ids.Add(id))
                    {
                        throw new InvalidDataException("Ambiguous Project 8 skater identity.");
                    }

                    var name = row.Require("display_name").Text;
                    if (name.StartsWith(@"\L", StringComparison.Ordinal))
                    {
                        name = name[2..];
                    }

                    var art = new BufferedAssetSource($"{zone.DisplayName}::{image.FullName} [0x{icon.Key:X8}]",
                        image.Name, bytes);
                    var model = readModel?.Invoke(identity.Key);
                    rows.Add(new Actor(id, name, art, data) { IsProject8 = true, Project8PortraitModel = model });
                }

                return rows;
            }, token) ?? [];
        }
        catch (Exception error) when (PspRemixParkSources.OptionalFailure(error))
        {
            return [];
        }
    }

    private static bool UsesSelectIcons(Thps3ProQb menu)
    {
        const string addItem = "select_skater_menu_add_hmenu_items";
        if (menu.Function(Key.HashLower("create_select_skater_vmenu")) is not { } list ||
            menu.Function(Key.HashLower(addItem)) is not { } item)
        {
            return false;
        }

        var calls = list.Span;
        var enumeratesProfiles = false;
        for (var i = 0; i + 2 < calls.Length; i++)
        {
            if (Thps3ProQb.Named(calls[i], addItem) && calls[i + 1].Type == QbTokenType.OpenParenth &&
                Thps3ProQb.Named(calls[i + 2], "master_skater_list"))
            {
                enumeratesProfiles = true;
                break;
            }
        }
        if (!enumeratesProfiles)
        {
            return false;
        }

        var body = item.Span;
        for (var i = 0; i + 3 < body.Length; i++)
        {
            if (Thps3ProQb.Assigns(body, i, "icon", QbTokenType.Arg) && Thps3ProQb.Named(body[i + 3], "select_icon"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPortrait(byte[] bytes) =>
        bytes.Length == IconBytes && PspImgFile.IsPspImg(bytes) && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == 4 &&
        BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)) == 7 &&
        BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12)) == 6 &&
        BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(28)) == 128 &&
        BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(30)) == 64;

    internal static DecodedImage ReadImage(AssetSource source, CancellationToken token)
    {
        var bytes = PspRemixParkSources.ReadSmall(source, token);
        if (!IsPortrait(bytes) || PspImgFile.Parse(bytes).Textures is not [{ Width: 128, Height: 64, Pixels: { } pixels }])
        {
            throw new InvalidDataException($"Invalid Project 8 skater portrait '{source.DisplayName}'.");
        }

        return new DecodedImage(128, 64, pixels);
    }
}
