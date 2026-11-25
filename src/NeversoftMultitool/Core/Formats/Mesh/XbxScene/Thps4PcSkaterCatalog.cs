// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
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
        string IdleName, string DeckImagePath, uint DeckTextureChecksum, string RotationTablePath,
        string TranslationTablePath, IReadOnlyList<string> RecipeSourcePaths);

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
            var entry = ReadEntry(data, profile, token);
            return new Thps4PcSkaterCatalog(profile, entry is null ? [] : [entry]);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                                          or ArgumentException or OverflowException or NotSupportedException)
        {
            return new Thps4PcSkaterCatalog(profile, []);
        }
    }

    private static Entry? ReadEntry(string data, string profile, CancellationToken token)
    {
        string RequireFile(string relative)
        {
            token.ThrowIfCancellationRequested();
            return FileSystemAssetSource.FindRelativeFile(data, relative) ??
                   throw new InvalidDataException($"Missing or ambiguous THPS4 Windows skater source '{relative}'.");
        }

        var recipePaths = new List<string>();
        QbFile ReadScript(string path)
        {
            token.ThrowIfCancellationRequested();
            recipePaths.Add(path);
            using var stream = File.OpenRead(path);
            return QbFile.Parse(stream, Path.GetFileName(path), token, QbDialect.Thps4);
        }

        var roster = Thps4PcSkaterRecipe.FindProfile(ReadScript(profile), token);
        if (roster is null) return null;
        var outfit = Thps4PcSkaterRecipe.ReadOutfit(roster, ReadScript(RequireFile("scripts/cas_skater_m.qb")),
            ReadScript(RequireFile("scripts/decks.qb")), token);
        if (outfit is null) return null;
        var motion = Thps4PcSkaterRecipe.ReadMotion(roster, ReadScript(RequireFile("scripts/skateshop.qb")),
            ReadScript(RequireFile("scripts/allanims.qb")), ReadScript(RequireFile("scripts/skeleton.qb")), token);
        if (motion is null) return null;

        var body = RequireFile(outfit.BodyStem + "skin.dat");
        var board = RequireFile(outfit.BoardStem + "skin.dat");
        var boardTexture = RequireFile(outfit.BoardStem + "tex.dat");
        var bodyCas = RequireFile(outfit.BodyStem + "cas.dat");
        var boardCas = RequireFile(outfit.BoardStem + "cas.dat");
        if (!IsEmptyCas(bodyCas) || !IsEmptyCas(boardCas)) return null;
        recipePaths.Add(bodyCas);
        recipePaths.Add(boardCas);
        var deckTarget = FindDeckTarget(board, boardTexture, outfit.ReplaceTexture, token);
        if (deckTarget is null) return null;
        return new Entry(roster.Id, roster.DisplayName, body, RequireFile(outfit.BodyStem + "tex.dat"),
            board, boardTexture, RequireFile(motion.Skeleton), RequireFile(motion.DefaultStem + "ska.dat"),
            RequireFile(motion.IdleStem + "ska.dat"), motion.IdleName,
            RequireFile(outfit.DeckImageStem + "img.dat"), deckTarget.Value, RequireFile("anims/standardkeyQ.bin"),
            RequireFile("anims/standardkeyT.bin"), recipePaths.AsReadOnly());
    }

    // A body or board with source removals needs polygon composition before it can be offered as a dressed actor.
    private static bool IsEmptyCas(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> bytes = stackalloc byte[12];
        if (stream.Length != bytes.Length) return false;
        stream.ReadExactly(bytes);
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes) == 2 && BinaryPrimitives.ReadUInt64LittleEndian(bytes[4..]) == 0;
    }

    private static uint? FindDeckTarget(string board, string boardTexture, string name, CancellationToken token)
    {
        if (!name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return null;
        token.ThrowIfCancellationRequested();
        var scene = Thps4PcDatSceneFile.Parse(board);
        var used = scene.Materials.SelectMany(material => material.Passes).Select(pass => pass.TextureChecksum).ToHashSet();
        token.ThrowIfCancellationRequested();
        var dictionary = Thps4PcDatTextureFile.Parse(boardTexture);
        if (!dictionary.Success) return null;
        // CTexDict::get_source_texture tries each converted texture-key multiple, then the generated MIP name.
        // Retain the first actual texture owner in that order. Multiple board materials may share it.
        ReadOnlySpan<uint> multipliers = [2, 3, 4, 6, 12, 8, 24];
        foreach (var spelling in new[] { name, name[..^4] + "_auto32m0.png" })
        {
            var hash = QbChecksum.HashLower(spelling);
            foreach (var multiplier in multipliers)
            {
                var checksum = unchecked(hash * multiplier);
                var owners = dictionary.Textures.Count(texture => texture.Checksum == checksum);
                if (owners > 0) return owners == 1 && used.Contains(checksum) ? checksum : null;
            }
        }
        return null;
    }
}
