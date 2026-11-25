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
        // An incomplete/unsupported recipe is not a complete named actor. Resource/retirement errors still escape.
        try
        {
            var scripts = new Dictionary<string, Thps3ProQb>(StringComparer.OrdinalIgnoreCase);
            Thps3ProQb Script(string name)
            {
                if (scripts.TryGetValue(name, out var found))
                {
                    return found;
                }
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
                found = new Thps3ProQb(parsed, token);
                scripts.Add(name, found);
                return found;
            }
            var profile = Thps4PcSkaterRecipe.FindProfiles(Script("skater_profile.qb"), token)
                .SingleOrDefault(candidate => candidate.Id == "jango");
            if (profile is null || !profile.IsSecret)
            {
                return [];
            }
            var outfit = Thps4PcSkaterRecipe.ReadOutfit(profile, Script, token);
            var motion = Thps4PcSkaterRecipe.ReadMotion(profile, Script("skateshop.qb"), Script("allanims.qb"),
                Script("skeleton.qb"), token);
            if (outfit is null || motion is null || outfit.BodyShape is not null || outfit.PartArtwork.Count != 0
                || motion.PropSetup is not null || outfit.Parts.Count != 2
                || outfit.Parts.Count(part => part.Slot == "body") != 1
                || outfit.Parts.Count(part => part.Slot == "board") != 1)
            {
                return [];
            }
            var assets = new Dictionary<string, AssetSource>(StringComparer.Ordinal);
            void Add(string slot, string path, string package)
            {
                assets.Add(slot, sources.Find(path, package, token)
                    ?? throw new InvalidDataException($"Missing PS2 shop asset '{path}'."));
            }
            foreach (var part in outfit.Parts)
            {
                Add(part.Slot + ".skin", part.Stem + ".skin.ps2", "skaterparts");
                Add(part.Slot + ".tex", part.Stem + ".tex.ps2", "skaterparts");
                Add(part.Slot + ".cas", part.Stem + ".cas.ps2", "casfiles");
            }
            Add("skeleton", motion.Skeleton, "skeletons");
            Add("default", motion.DefaultStem + ".ska.ps2", "anims");
            Add("idle", motion.IdleStem + ".ska.ps2", "skateshop");
            Add("rotation", "anims/standardkeyQ.bin", "Bits");
            Add("translation", "anims/standardkeyT.bin", "Bits");
            if (outfit.Deck is { } deck)
            {
                Add("deck", deck.ImageStem + ".img.ps2", "skaterparts");
            }
            if (outfit.Griptape is { } grip)
            {
                Add("grip", grip.ImageStem + ".img.ps2", "skaterparts");
            }
            token.ThrowIfCancellationRequested();
            return Array.AsReadOnly<Thps4Ps2ShopCatalog.Entry>([new(profile.Id, profile.DisplayName, motion.IdleName, motion.Flipped)
            {
                Sources = new System.Collections.ObjectModel.ReadOnlyDictionary<string, AssetSource>(assets),
                DeckTarget = outfit.Deck?.ReplaceTexture,
                GripTarget = outfit.Griptape?.ReplaceTexture
            }]);
        }
        catch (InvalidDataException error) when (error.Data.Count == 0)
        {
            token.ThrowIfCancellationRequested();
            return [];
        }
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
