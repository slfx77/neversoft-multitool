// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Joins the playable THAW Xbox 360 profiles to their stock, source-declared shop appearances.</summary>
internal sealed record ThawXenSkaterCatalog(string ProfilePath, IReadOnlyList<ThawXenSkaterCatalog.Entry> Entries)
{
    internal sealed record Artwork(string Replace, string ImagePath);
    internal sealed record Part(string Slot, string SkinPath, string TexturePath, IReadOnlyList<Artwork> Artwork);
    internal sealed record Entry(string Id, string DisplayName, IReadOnlyList<Part> Parts, Vector3 Scale,
        AssetSource Skeleton, AssetSource Idle, string IdleName, string RotationTablePath, string TranslationTablePath);

    internal Entry? FindEntry(string name) => Entries.FirstOrDefault(entry =>
        entry.Id.Equals(name, StringComparison.OrdinalIgnoreCase) || entry.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase));

    internal static string? FindProfilePath(string input, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        return ThawXenSkaterSources.InstallRoot(input) is { } root
            && FileSystemAssetSource.FindRelativeFile(root, ThawXenSkaterSources.CasPackage) is not null
            ? FileSystemAssetSource.FindRelativeFile(root, ThawXenSkaterSources.ProfilePackage) : null;
    }

    internal static ThawXenSkaterCatalog? Find(string input, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var root = ThawXenSkaterSources.InstallRoot(input);
        if (root is null || FileSystemAssetSource.FindRelativeFile(root, ThawXenSkaterSources.CasPackage) is null)
        {
            return null;
        }
        using var profiles = ThawXenSkaterSources.Open(root, ThawXenSkaterSources.ProfilePackage, token);
        return profiles is null ? null : Read(root, profiles, token);
    }

    internal static ThawXenSkaterCatalog? ReadArchive(ArchiveAssetBackend backend, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var source = backend.FileSystem;
        return source.NestingDepth == 0 && FindProfilePath(source.ContainerPath, token) is not null
            && ThawXenSkaterSources.InstallRoot(source.ContainerPath) is { } root ? Read(root, source, token) : null;
    }

    private static ThawXenSkaterCatalog? Read(string root, ArchiveFs.IArchiveFileSystem profiles, CancellationToken token)
    {
        var roster = ReadQb(ThawXenSkaterSources.Read(profiles, "scripts/game/skater/skater_profile.qb.xen",
            Key.HashLower(".qb"), 0x790AAFCF, token), token);
        var shop = ReadQb(ThawXenSkaterSources.Read(profiles, "scripts/game/menu/skateshop.qb.xen",
            Key.HashLower(".qb"), 0x1FB4C0C9, token), token);
        if (roster is null || shop is null || ShopIdle(shop) is not { } idleName)
        {
            return null;
        }

        using var options = ThawXenSkaterSources.Open(root, ThawXenSkaterSources.CasPackage, token);
        var cas = ReadQb(ThawXenSkaterSources.Read(options, "pak/cas/cas_xen_scripts.qb.xen",
            Key.HashLower(".sqb"), 0x7434C29D, token), token);
        using var global = ThawXenSkaterSources.Open(root, ThawXenSkaterSources.GlobalPackage, token);
        var skeleton = ThawXenSkaterSources.Read(global, "thps7_human.ske.xen", Key.HashLower(".ske"), 0x39937D56, token);
        using var menu = ThawXenSkaterSources.Open(root, ThawXenSkaterSources.MenuPackage, token);
        var idle = ThawXenSkaterSources.Read(menu, $"anims/thps7_skaterselect/{idleName}.ska.ska.xen",
            Key.HashLower(".ska"), 0x5395A803, token);
        var rotations = FileSystemAssetSource.FindRelativeFile(root, "data/anims/standardkeyQ.bin");
        var translations = FileSystemAssetSource.FindRelativeFile(root, "data/anims/standardkeyT.bin");
        if (cas is null || skeleton is null || idle is null || rotations is null || translations is null)
        {
            return null;
        }

        var optionsBySlot = new Dictionary<string, ILookup<uint, Thps3ProQb.Value>>(StringComparer.Ordinal);
        foreach (var slot in new[] { "body", "board", "griptape", "deck_graphic" })
        {
            var values = cas.RequireGlobal(slot).Elements().Where(value => value.Kind == QbTokenType.StartStruct);
            optionsBySlot.Add(slot, values.ToLookup(value => value.Require("desc_id").Key));
        }
        var entries = new List<Entry>();
        var files = new Dictionary<(string Source, string Extension), string?>();
        foreach (var profile in roster.RequireGlobal("master_skater_list").Elements())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (profile.Kind != QbTokenType.StartStruct || !profile.Flag("is_pro")
                    || cas.Global(profile.Require("default_appearance").Key) is not { } appearance)
                {
                    continue;
                }
                var parts = ReadParts(cas, appearance, optionsBySlot, Resolve);
                var scale = appearance.Field("scale")?.Vector ?? Vector3.One;
                var id = profile.Require("name").Name;
                var display = profile.Require("display_name").Text;
                if (parts is null || !ValidScale(scale) || !ValidId(id) || string.IsNullOrWhiteSpace(display))
                {
                    continue;
                }
                entries.Add(new(id, display, parts, scale, skeleton, idle, idleName, rotations, translations));
            }
            catch (InvalidDataException)
            {
                // One incomplete or nonliteral profile cannot supply a fixed appearance.
            }
        }
        var ids = entries.ToLookup(entry => entry.Id, StringComparer.OrdinalIgnoreCase);
        return new(profiles.ContainerPath, entries.Where(entry => ids[entry.Id].Count() == 1).ToArray());

        string? Resolve(string source, string extension)
        {
            token.ThrowIfCancellationRequested();
            if (!files.TryGetValue((source, extension), out var path))
            {
                path = ThawXenSkaterSources.DataAsset(root, source, extension == ".img.xen" ? ".png" : ".skin", extension);
                files.Add((source, extension), path);
            }
            return path;
        }
    }

    private static Thps3ProQb? ReadQb(AssetSource? source, CancellationToken token)
    {
        if (source is null)
        {
            return null;
        }
        using var input = source.OpenRead(token);
        return new Thps3ProQb(QbFile.Parse(input, source.EntryName, token), token);
    }

    // SkateshopAI dispatches several retail behaviors. Behavior 3 repeats this standing action.
    private static string? ShopIdle(Thps3ProQb script)
    {
        if (script.Function(Key.HashLower("SkateshopAI")) is not { } launch ||
            !launch.ToArray().Any(token => Thps3ProQb.Named(token, "SkateshopBehavior3")) ||
            script.Function(Key.HashLower("SkateshopBehavior3")) is not { } action)
        {
            return null;
        }
        var tokens = action.Span;
        for (var i = 0; i + 5 < tokens.Length; i++)
        {
            if (Thps3ProQb.Named(tokens[i], "Skater_PlayAnim") && tokens[i + 1].Type == QbTokenType.StartStruct
                && Thps3ProQb.Assigns(tokens, i + 2, "anim", QbTokenType.Name)
                && tokens[i + 5].Type == QbTokenType.EndStruct && Thps3ProQb.Named(tokens[i + 4], "Pro_Idle01"))
            {
                return "Pro_Idle01";
            }
        }
        return null;
    }

    internal static Part[]? ReadParts(Thps3ProQb cas, Thps3ProQb.Value appearance,
        IReadOnlyDictionary<string, ILookup<uint, Thps3ProQb.Value>> options, Func<string, string, string?> resolve)
    {
        // Editable mix-and-match and secret placeholder appearances have additional active slots.
        var allowed = new[] { "body", "board", "griptape", "deck_graphic", "scale" };
        if (appearance.Fields().Any(field => !allowed.Contains(field.Key.Name, StringComparer.OrdinalIgnoreCase)))
        {
            return null;
        }
        var body = Option("body");
        var board = Option("board");
        if (body is null || board is null)
        {
            return null;
        }
        var artwork = new List<Artwork>();
        foreach (var slot in new[] { "griptape", "deck_graphic" })
        {
            if (appearance.Field(slot) is null)
            {
                continue;
            }
            var common = "common_" + slot + "_params";
            var parameters = cas.RequireGlobal(common);
            if (Option(slot) is not { } selected || !selected.Flag(common)
                || parameters.Require("in").Key != Key.HashLower("board")
                || resolve(selected.Require("with").Text, ".img.xen") is not { } image)
            {
                return null;
            }
            artwork.Add(new(parameters.Require("replace").Text, image));
        }
        var parts = new List<Part>(3);
        Add("body", body.Value.Require("mesh").Text, []);
        Add("head", body.Value.Require("mesh1").Text, []);
        Add("board", board.Value.Require("mesh").Text, artwork);
        return parts.Count == 3 ? parts.ToArray() : null;

        Thps3ProQb.Value? Option(string slot)
        {
            var key = appearance.Require(slot).Require("desc_id").Key;
            var matches = options[slot][key].Take(2).ToArray();
            return matches is [var value] ? value : null;
        }

        void Add(string slot, string source, IReadOnlyList<Artwork> swaps)
        {
            if (resolve(source, ".skin.xen") is { } skin && resolve(source, ".tex.xen") is { } dictionary)
            {
                parts.Add(new(slot, skin, dictionary, swaps));
            }
        }
    }

    private static bool ValidScale(Vector3 scale) => float.IsFinite(scale.X) && float.IsFinite(scale.Y)
        && float.IsFinite(scale.Z) && scale.X > 0 && scale.Y > 0 && scale.Z > 0;

    private static bool ValidId(string id) => id.Length > 0 && !id.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        && id.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
}
