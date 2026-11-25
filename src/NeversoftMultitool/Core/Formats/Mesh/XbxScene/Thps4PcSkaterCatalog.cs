// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Complete, named skater appearances supported from one THPS4 Windows installation.</summary>
internal sealed class Thps4PcSkaterCatalog
{
    private const string Profile = "skater_profile.qb";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal sealed record Entry(string Id, string DisplayName, string BodyPath, string BodyTexturePath,
        string BoardPath, string BoardTexturePath, string SkeletonPath, string DefaultPosePath, string IdlePath,
        string IdleName, string DeckImagePath, uint DeckTextureChecksum, string? GriptapeImagePath,
        uint? GriptapeTextureChecksum, Thps4PcSkaterBodyShape? BodyShape, string RotationTablePath,
        string TranslationTablePath);

    internal string ProfilePath { get; }
    internal IReadOnlyList<Entry> Entries { get; }

    private Thps4PcSkaterCatalog(string profilePath, IReadOnlyList<Entry> entries) =>
        (ProfilePath, Entries) = (profilePath, entries);

    /// <summary>Recognizes the installation without decoding any script or game asset.</summary>
    internal static string? FindProfilePath(string input, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(input)) return null;
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        var name = Path.GetFileName(path);
        if (File.Exists(path))
        {
            var directory = Path.GetDirectoryName(path)!;
            if (Names.Equals(name, "Skate4.exe")) return FromGame(directory);
            if (!Names.Equals(name, Profile) || Directory.GetParent(directory)?.Parent is not { } game) return null;
            var profile = FromGame(game.FullName);
            return Names.Equals(path, profile) ? profile : null;
        }
        if (!Directory.Exists(path)) return null;
        if (Names.Equals(name, "data") && Directory.GetParent(path) is { } parent) return FromGame(parent.FullName);
        var direct = FromGame(path);
        var nestedExecutable = FileSystemAssetSource.FindRelativeFile(path, "Game/Skate4.exe");
        var nested = nestedExecutable is null ? null : FromGame(Path.GetDirectoryName(nestedExecutable)!);
        return direct != null && nested != null ? null : direct ?? nested;
    }

    private static string? FromGame(string game) =>
        FileSystemAssetSource.FindRelativeFile(game, "Skate4.exe") is null ? null :
            FileSystemAssetSource.FindRelativeFile(game, "data/scripts/" + Profile);

    /// <summary>Returns null for other installs, or the complete supported rows in this install's roster order.</summary>
    internal static Thps4PcSkaterCatalog? Find(string input, CancellationToken token = default)
    {
        var profile = FindProfilePath(input, token);
        if (profile is null) return null;
        try
        {
            var data = Directory.GetParent(Path.GetDirectoryName(profile)!)!.FullName;
            return new Thps4PcSkaterCatalog(profile, ReadEntries(data, profile, token));
        }
        catch (Exception error) when (IsSourceError(error))
        {
            return new Thps4PcSkaterCatalog(profile, []);
        }
    }

    private static bool IsSourceError(Exception error) => error is IOException or InvalidDataException or
        UnauthorizedAccessException or ArgumentException or OverflowException or NotSupportedException;

    private static List<Entry> ReadEntries(string data, string profile, CancellationToken token)
    {
        string RequireFile(string relative)
        {
            token.ThrowIfCancellationRequested();
            return FileSystemAssetSource.FindRelativeFile(data, relative) ??
                   throw new InvalidDataException($"Missing or ambiguous THPS4 Windows skater source '{relative}'.");
        }

        var scripts = new Dictionary<string, Thps3ProQb>(Names);
        Thps3ProQb ReadScript(string name)
        {
            token.ThrowIfCancellationRequested();
            if (scripts.TryGetValue(name, out var cached)) return cached;
            var path = name == Profile ? profile : RequireFile("scripts/" + name);
            using var stream = File.OpenRead(path);
            var script = new Thps3ProQb(QbFile.Parse(stream, name, token, QbDialect.Thps4), token);
            scripts.Add(name, script);
            return script;
        }

        var entries = new List<Entry>();
        foreach (var roster in Thps4PcSkaterRecipe.FindProfiles(ReadScript(Profile), token))
        {
            try
            {
                if (ReadEntry(roster, RequireFile, ReadScript, token) is { } entry) entries.Add(entry);
            }
            catch (Exception error) when (IsSourceError(error))
            {
                // An incomplete character's files do not invalidate other rows in the same installation.
            }
        }
        return entries;
    }

    private static Entry? ReadEntry(Thps4PcSkaterRecipe.Profile roster, Func<string, string> requireFile,
        Func<string, Thps3ProQb> readScript, CancellationToken token)
    {
        var outfit = Thps4PcSkaterRecipe.ReadOutfit(roster, readScript("cas_skater_m.qb"), readScript("decks.qb"), token);
        if (outfit is null) return null;
        var motion = Thps4PcSkaterRecipe.ReadMotion(roster, readScript("skateshop.qb"),
            readScript("allanims.qb"), readScript("skeleton.qb"), token);
        if (motion is null) return null;
        var body = requireFile(outfit.BodyStem + "skin.dat");
        var board = requireFile(outfit.BoardStem + "skin.dat");
        var boardTexture = requireFile(outfit.BoardStem + "tex.dat");
        if (HasActiveRemovals(requireFile(outfit.BodyStem + "cas.dat"), requireFile(outfit.BoardStem + "cas.dat"), token))
            return null;
        var targets = FindArtworkTargets(board, boardTexture, outfit, token);
        if (targets is null) return null;
        var shape = outfit.BodyShape is { } key ? Thps4PcSkaterBodyShape.Read(readScript("scaling.qb"), key, token) : null;
        return new Entry(roster.Id, roster.DisplayName, body, requireFile(outfit.BodyStem + "tex.dat"),
            board, boardTexture, requireFile(motion.Skeleton), requireFile(motion.DefaultStem + "ska.dat"),
            requireFile(motion.IdleStem + "ska.dat"), motion.IdleName, requireFile(outfit.Deck.ImageStem + "img.dat"),
            targets.Value.Deck, outfit.Griptape is { } grip ? requireFile(grip.ImageStem + "img.dat") : null,
            targets.Value.Grip, shape, requireFile("anims/standardkeyQ.bin"), requireFile("anims/standardkeyT.bin"));
    }

    // A CAS sidecar can list triangles for use with other outfits without removing any in this one.
    private static bool HasActiveRemovals(string bodyPath, string boardPath, CancellationToken token)
    {
        using var body = File.OpenRead(bodyPath);
        using var board = File.OpenRead(boardPath);
        var mask = ReadRemovalMask(body) | ReadRemovalMask(board);
        return mask != 0 && (HasMaskedTriangle(body, mask, token) || HasMaskedTriangle(board, mask, token));
    }

    private static uint ReadRemovalMask(Stream stream)
    {
        Span<byte> header = stackalloc byte[12];
        stream.ReadExactly(header);
        var count = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 2 || count < 0 || stream.Length != 12L + 12L * count)
            throw new InvalidDataException("Invalid THPS4 Windows CAS removal sidecar.");
        return BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
    }

    private static bool HasMaskedTriangle(Stream stream, uint mask, CancellationToken token)
    {
        Span<byte> triangle = stackalloc byte[12];
        while (stream.Position < stream.Length)
        {
            token.ThrowIfCancellationRequested();
            stream.ReadExactly(triangle);
            if ((BinaryPrimitives.ReadUInt32LittleEndian(triangle) & mask) != 0) return true;
        }
        return false;
    }

    private static (uint Deck, uint? Grip)? FindArtworkTargets(string board, string boardTexture,
        Thps4PcSkaterRecipe.Outfit outfit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var scene = Thps4PcDatSceneFile.Parse(board);
        var used = scene.Materials.SelectMany(material => material.Passes).Select(pass => pass.TextureChecksum).ToHashSet();
        token.ThrowIfCancellationRequested();
        var dictionary = Thps4PcDatTextureFile.Parse(boardTexture);
        if (!dictionary.Success) return null;
        var keys = dictionary.Textures.CountBy(texture => texture.Checksum).ToDictionary();
        var deck = FindTexture(outfit.Deck.ReplaceTexture, keys, used);
        var grip = outfit.Griptape is { } artwork ? FindTexture(artwork.ReplaceTexture, keys, used) : null;
        return deck.HasValue && (outfit.Griptape is null || grip.HasValue && deck != grip) ? (deck.Value, grip) : null;
    }

    private static uint? FindTexture(string name, Dictionary<uint, int> keys, HashSet<uint> used)
    {
        if (!name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return null;
        // CTexDict::get_source_texture tries each converted texture-key multiple, then the generated MIP name.
        // Retain the first actual texture owner in that order. Multiple board materials may share it.
        ReadOnlySpan<uint> multipliers = [2, 3, 4, 6, 12, 8, 24];
        foreach (var spelling in new[] { name, name[..^4] + "_auto32m0.png" })
        {
            var hash = QbChecksum.HashLower(spelling);
            foreach (var multiplier in multipliers)
            {
                var checksum = unchecked(hash * multiplier);
                if (keys.TryGetValue(checksum, out var owners)) return owners == 1 && used.Contains(checksum) ? checksum : null;
            }
        }
        return null;
    }
}
