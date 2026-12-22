// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;
using NeversoftMultitool.Core.Formats.Qb;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;

/// <summary>
///     The files that the people of an American Wasteland, Project 8 or Proving Ground zone are made of: first those in the zone's
///     own packages, then the rest of the game.
/// </summary>
/// <remarks>
///     A package keeps a file under the checksum of its place with backslashes, such as
///     <c>models\ped_male\ped_bums\ped_bum_head01.skin</c>. Skeletons and animations have names instead: a skeleton the checksum
///     of its own, an animation the sum of the checksums of its skeleton's name and its own.
/// </remarks>
/// <param name="files">The game's files.</param>
/// <param name="packages">The packages, in the order they are searched.</param>
/// <param name="isWindows">Whether this is American Wasteland on Windows.</param>
internal sealed class WorldzonePedFiles(GameFiles files, IReadOnlyList<WorldzonePedFiles.Package> packages, bool isWindows = false)
    : ThugSkaterSource(files, isWindows ? ThugConsole.ThawWindows : ThugConsole.Ps2)
{
    private const string ConsoleSuffix = ".ps2";
    private const string WindowsSuffix = ".wpc";
    private static readonly uint SkeletonType = QbChecksum.HashLower(".ske");
    private static readonly uint AnimationType = QbChecksum.HashLower(".ska");

    /// <summary>A package of the game.</summary>
    /// <param name="Bytes">The whole package, followed by its companion data file when it has one.</param>
    /// <param name="Entries">The files in it.</param>
    internal sealed record Package(byte[] Bytes, IReadOnlyList<(uint TypeHash, ArchiveEntry Entry)> Entries)
    {
        /// <summary>Reads a package and its companion data file (<c>x.pab.ps2</c> beside <c>x.pak.ps2</c>).</summary>
        /// <remarks>The table counts the companion's offsets on from the end of the package.</remarks>
        internal static Package Of(byte[] bytes, byte[]? companion = null) =>
            new(companion is null ? bytes : [.. bytes, .. companion], PakArchive.GetTypedEntries(bytes));

        /// <summary>Reads a file of the package by the checksum of its place, spelled with or without the console's suffix.</summary>
        /// <param name="place">The place with slashes, such as <c>scripts/game/cas_parts.qb</c>.</param>
        internal byte[]? Read(string place)
        {
            var path = place.Replace('/', '\\');
            uint[] keys = [QbChecksum.HashLower(path), QbChecksum.HashLower(path + ConsoleSuffix), QbChecksum.HashLower(path + WindowsSuffix)];
            foreach (var (_, entry) in Entries)
            {
                if (keys.Contains(entry.PakAssetChecksum) && Ps2WorldzoneQbObjectResolver.TryReadEntry(Bytes, entry, out var data))
                {
                    return data;
                }
            }

            return null;
        }
    }

    /// <inheritdoc />
    internal override string FirstGraphic => throw NoEditor();

    /// <summary>Reads a skeleton by its name, or returns null when the packages have none.</summary>
    internal Ps2Skeleton? ReadSkeleton(uint name) =>
        Find(SkeletonType, name) is { } file ? SkeletonFile.Parse(file) : null;

    /// <summary>Reads an animation of a skeleton by their names, or returns null when the packages have none.</summary>
    internal SkaAnimation? ReadClip(uint skeleton, uint clip) =>
        Find(AnimationType, unchecked(skeleton + clip)) is { } file ? SkaFile.Parse(file, MovementTables) : null;

    /// <inheritdoc />
    internal override byte[]? Read(string place)
    {
        var suffix = isWindows ? WindowsSuffix : ConsoleSuffix;
        var path = place.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? place[..^suffix.Length] : place;
        return packages.Select(package => package.Read(path)).FirstOrDefault(static file => file is not null) ?? base.Read(place);
    }

    /// <inheritdoc />
    internal override (IReadOnlyList<ParsedPs2Scene> Parts, int Hidden) ReadParts(IReadOnlyList<string> meshes, CancellationToken token) =>
        isWindows
            ? ThugConsole.ThawWindows.ReadParts([.. meshes.Select(Stem)], Read, token)
            : ThawCompiledParts.Read(meshes, Read, token);

    /// <inheritdoc />
    internal override uint? FindTexture(string name, Func<uint, bool> contains)
    {
        // The checksum is that of the source picture's name, or of the one the converter made from it.
        var stem = name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        return new[] { stem + ".png", stem + "_auto32m0.png" }.Select(static spelling => QbChecksum.HashLower(spelling)).Where(contains)
            .Select(static checksum => (uint?)checksum).FirstOrDefault();
    }

    /// <inheritdoc />
    internal override ThugSkaterScripts ReadScripts(CancellationToken token) => throw NoEditor();

    /// <inheritdoc />
    internal override QbFile ReadNameScript() => throw NoEditor();

    /// <inheritdoc />
    internal override Ps2Skeleton ReadRig() => throw NoEditor();

    /// <inheritdoc />
    internal override SkaAnimation ReadIdle() => throw NoEditor();

    private byte[]? Find(uint type, uint key)
    {
        foreach (var package in packages)
        {
            foreach (var (kind, entry) in package.Entries)
            {
                if (kind == type && entry.PakAssetChecksum == key && Ps2WorldzoneQbObjectResolver.TryReadEntry(package.Bytes, entry, out var data))
                {
                    return data;
                }
            }
        }

        return null;
    }

    // The people of a zone are dressed by its scripts, not by the skater editor.
    private static NotSupportedException NoEditor() => new("A zone's people are not made in the skater editor.");
}
