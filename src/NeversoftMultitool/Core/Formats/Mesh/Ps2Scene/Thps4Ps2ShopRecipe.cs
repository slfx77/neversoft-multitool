// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

/// <summary>Uses the title's literal stock-part and shop declarations with PS2 filenames and owning packages.</summary>
internal static class Thps4Ps2ShopRecipe
{
    internal static IReadOnlyList<Thps4Ps2ShopCatalog.Entry> Read(Thps4Ps2ShopSources sources, CancellationToken token)
    {
        var scripts = new Dictionary<string, Lazy<Thps3ProQb>>(StringComparer.OrdinalIgnoreCase);
        Thps3ProQb Script(string name)
        {
            token.ThrowIfCancellationRequested();
            if (!scripts.TryGetValue(name, out var cached))
            {
                // Many outfits share the same scripts. A failed read is also authoritative for this catalog.
                cached = new Lazy<Thps3ProQb>(() => ReadScript(sources, name, token));
                scripts.Add(name, cached);
            }
            return cached.Value;
        }

        IReadOnlyList<Thps4PcSkaterRecipe.Profile> roster;
        try
        {
            roster = Thps4PcSkaterRecipe.FindProfiles(Script("skater_profile.qb"), token);
        }
        catch (InvalidDataException error) when (error.Data.Count == 0)
        {
            token.ThrowIfCancellationRequested();
            return [];
        }

        var entries = new List<Thps4Ps2ShopCatalog.Entry>();
        foreach (var profile in roster)
        {
            token.ThrowIfCancellationRequested();
            // Muska's selected clothing needs PS2 reverse-subtract blending.
            if (profile.Id == "muska")
            {
                continue;
            }
            try
            {
                if (ReadEntry(profile, Script, sources, token) is { } entry)
                {
                    entries.Add(entry);
                }
            }
            catch (InvalidDataException error) when (error.Data.Count == 0)
            {
                // Missing or unsupported stock inputs invalidate only the actor that selected them.
                token.ThrowIfCancellationRequested();
            }
        }
        return entries.AsReadOnly();
    }

    private static Thps3ProQb ReadScript(Thps4Ps2ShopSources sources, string name, CancellationToken token)
    {
        var source = sources.Find("scripts/" + name, "qb", token)
            ?? throw new InvalidDataException($"Missing PS2 shop script '{name}'.");
        var bytes = ReadBytes(source, token);
        using var stream = new MemoryStream(bytes, writable: false);
        var parsed = QbFile.Parse(stream, source.EntryName, token, QbDialect.Thps4);
        token.ThrowIfCancellationRequested();
        if (parsed.Tokens.LastOrDefault() is not { Type: QbTokenType.EndOfFile } eof || eof.Offset != bytes.Length - 1)
        {
            throw new InvalidDataException($"Incomplete PS2 shop script '{name}'.");
        }
        return new Thps3ProQb(parsed, token);
    }

    private static Thps4Ps2ShopCatalog.Entry? ReadEntry(Thps4PcSkaterRecipe.Profile profile, Func<string, Thps3ProQb> script,
        Thps4Ps2ShopSources sources, CancellationToken token)
    {
        var outfit = Thps4PcSkaterRecipe.ReadOutfit(profile, script, token);
        if (outfit is null)
        {
            return null;
        }
        var shopShoes = outfit.Parts.Any(part => part.Slot == "shoes") &&
            Thps4PcSkaterRecipe.InitDisablesShoes(script("tricks.qb"), profile.Key, token);
        var motion = Thps4PcSkaterRecipe.ReadMotion(profile, script("skateshop.qb"), script("allanims.qb"),
            script("skeleton.qb"), token, shopShoes);
        if (motion is null)
        {
            return null;
        }

        AssetSource Require(string path, string package) => sources.Find(path, package, token)
            ?? throw new InvalidDataException($"Missing PS2 shop asset '{path}'.");
        Thps4Ps2ShopCatalog.ArtworkSource Art(string target, string image) => new(target, Require(image + ".img.ps2", "skaterparts"));

        var swaps = outfit.PartArtwork.ToLookup(swap => swap.Slot, StringComparer.Ordinal);
        var parts = new List<Thps4Ps2ShopCatalog.PartSource>(outfit.Parts.Count);
        foreach (var part in outfit.Parts)
        {
            var art = swaps[part.Slot].Select(swap => Art(swap.ReplaceTexture, swap.ImageStem)).ToList();
            if (part.Slot == "board")
            {
                if (outfit.Deck is { } deck)
                {
                    art.Add(Art(deck.ReplaceTexture, deck.ImageStem));
                }
                if (outfit.Griptape is { } grip)
                {
                    art.Add(Art(grip.ReplaceTexture, grip.ImageStem));
                }
            }
            parts.Add(new Thps4Ps2ShopCatalog.PartSource(part.Slot, Require(part.Stem + ".skin.ps2", "skaterparts"),
                Require(part.Stem + ".tex.ps2", "skaterparts"), Require(part.Stem + ".cas.ps2", "casfiles"), art.AsReadOnly()));
        }
        var shape = outfit.BodyShape is { } key ? Thps4PcSkaterBodyShape.Read(script("scaling.qb"), key, token) : null;
        var item = Thps4PcShopPropRecipe.Read(motion, script, static path => path, token, ".ps2");
        var prop = item is null ? null : new Thps4Ps2ShopCatalog.PropSource(item.Name,
            new Thps4Ps2ShopCatalog.PartSource(item.Name, Require(item.SkinPath, "Bits"), Require(item.TexturePath, "Bits"),
                Require(item.CasPath, "Bits"), []),
            Require(item.SkeletonPath, "skeletons"), Require(item.DefaultPosePath, "anims"), Require(item.IdlePath, "anims"),
            item.IdleName, item.Flipped);
        return new Thps4Ps2ShopCatalog.Entry(profile.Id, profile.DisplayName, motion.IdleName, motion.Flipped,
            parts.AsReadOnly(), shape, Require(motion.Skeleton, "skeletons"), Require(motion.DefaultStem + ".ska.ps2", "anims"),
            Require(motion.IdleStem + ".ska.ps2", "skateshop"), Require("anims/standardkeyQ.bin", "Bits"),
            Require("anims/standardkeyT.bin", "Bits"), prop);
    }

    internal static string AssetPath(AssetSource source, string directory)
    {
        if (source is ArchiveAssetSource archived)
        {
            return archived.Entry.FullName.Replace('\\', '/').TrimStart('/');
        }
        var path = Path.GetRelativePath(directory, source.FileSystemPath!).Replace('\\', '/');
        if (path.StartsWith("pre/", StringComparison.OrdinalIgnoreCase))
        {
            var slash = path.IndexOf('/', 4);
            if (slash >= 0)
            {
                path = path[(slash + 1)..];
            }
        }
        return path;
    }

    /// <summary>Reads bounded original components, observing cancellation between cursor reads.</summary>
    internal static byte[] ReadBytes(AssetSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = source.OpenRead(token);
        if (stream.Length <= 0 || stream.Length > 64 * 1024 * 1024)
        {
            throw new InvalidDataException($"Invalid PS2 shop component extent '{source.DisplayName}'.");
        }
        var bytes = new byte[checked((int)stream.Length)];
        var offset = 0;
        while (offset < bytes.Length)
        {
            token.ThrowIfCancellationRequested();
            var count = stream.Read(bytes, offset, Math.Min(65536, bytes.Length - offset));
            if (count == 0)
            {
                throw new EndOfStreamException(source.DisplayName);
            }
            offset += count;
        }
        token.ThrowIfCancellationRequested();
        return bytes;
    }
}
