// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Indexes the five level members on their original bundles, without decoding any images.</summary>
internal sealed class P8ScenePackage
{
    private const int MaximumResource = 2 * 1024 * 1024;
    private const int MaximumBundleBytes = 16 * 1024 * 1024;
    private const int MaximumLevelHeader = 4 + 32 * 8;
    private sealed record Member(AssetSource Bundle, long Offset, int Length);

    private readonly Dictionary<int, Member> _members;
    private P8ScenePackage(Dictionary<int, Member> members, int firstLevel,
        (int Width, int Height, int Projection) metrics, bool reduced, int slopeCell, bool individualImages)
    {
        _members = members;
        FirstLevel = firstLevel;
        Width = metrics.Width;
        Height = metrics.Height;
        Projection = metrics.Projection;
        Reduced = reduced;
        SlopeCell = slopeCell;
        IndividualImages = individualImages;
    }

    internal int FirstLevel { get; }
    internal int Width { get; }
    internal int Height { get; }
    internal int Projection { get; }
    internal bool Reduced { get; }
    internal int SlopeCell { get; }
    internal bool IndividualImages { get; }
    internal AssetSource LevelBundle(int index) => _members[FirstLevel + index].Bundle;

    internal static P8ScenePackage Read(IArchiveFileSystem jar, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(jar);
        token.ThrowIfCancellationRequested();
        if (jar.Type != ArchiveAssetType.Jar || ArchiveAssetBackend.TryBorrowLegacy(jar) is not { } archive)
            throw new InvalidDataException("Scene input must be the original P8 JAR.");

        return Read(archive, token);
    }

    internal static P8ScenePackage Read(ArchiveAssetBackend archive, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (archive.FileSystem.NestingDepth >= ArchiveFileSystem.MaxNestingDepth)
            throw new InvalidDataException("P8 resource bundles exceed the supported nesting depth.");
        var canvases = archive.Entries.Where(entry => entry.FullName == "a.class").Take(2).ToArray();
        if (canvases.Length != 1)
            throw new InvalidDataException("P8 canvas class is missing or duplicated.");
        return Read(new ArchiveAssetSource(archive, canvases[0]), archive.Entries.Where(entry => IsBundle(entry.Name))
            .Select(entry => new ArchiveAssetSource(archive, entry)), token);
    }

    internal static bool IsBundle(string name) =>
        name.Length >= 7 && name.StartsWith("res", StringComparison.Ordinal) &&
        name.EndsWith(".raw", StringComparison.Ordinal) &&
        !name.AsSpan(3, name.Length - 7).ContainsAnyExceptInRange('0', '9');

    internal static P8ScenePackage Read(AssetSource canvas, IEnumerable<AssetSource> bundles, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Size(canvas) > MaximumResource)
            throw new InvalidDataException("P8 canvas exceeds the class byte budget.");
        using var classStream = canvas.OpenRead(token);
        if (classStream.Length > MaximumResource)
            throw new InvalidDataException("P8 canvas exceeds the class byte budget.");
        var canvasBytes = new byte[checked((int)classStream.Length)];
        classStream.ReadExactly(canvasBytes);
        var metrics = P8CanvasMetrics.Read(canvasBytes);
        // Resource layout does not establish the slope raster path. Select only
        // inspected classes, retaining the authored procedural tile constant.
        var canvasHash = Convert.ToHexStringLower(SHA256.HashData(canvasBytes));
        var (slopeCell, individualImages) = canvasHash switch
        {
            "2e96067c7d9aaf40683b949644559909b286db4f9d042cc1c02b0f9def76094b" => (44, false),
            "95b10058f0b28043fef8ba97302728bdc657bfc0eef4c6d5114a60d2a8468585" => (16, false),
            "5c8607cf8bfdc86d0ff65f2abe9844fa9f27c74c6a21650ed3f57494c5821d54" => (12, true),
            "79aca88897fdb36f4e3e34a0e9e948aab0d65a2c55ebb9881a931ababf6b5552" or
                "5ff6d79fc72f9d9f3bead274d5f500087a7e9cff1d32baa8c9e599a4b0c6570b" or
                "f55f9ac7045a5b3193918312f9e5c5455be826406d76d11ef2114084f1c8b522" => (16, true),
            "a7698b2f0525018f6bad41adac7b6c036f2c44e8e50ef7580128a86736e495f8" or
                "07fa02f6f773afb04f66a3a2eefa085e0edf1d57bbe6565112a43a99c01d21d7" or
                "e510183786ebd8e2ee6d12dad8573de2d42ab925d26c3ca96650f22bcd06c192" => (22, true),
            _ => (0, false)
        };
        var reduced = slopeCell != 0 || canvasHash is
            "3db601de0e64d9724f457639ead4415e4d2743785d0ca8dfc68b9f8f22efc81a" or
            "b6b1a5afe99793d31fde34e7d45bd735807ade7575ad8ad81d6ee2290dda4063";
        var members = new Dictionary<int, Member>();
        var prefixes = new Dictionary<int, byte[]>();
        long archiveBytes = 0;
        foreach (var bundle in bundles)
        {
            token.ThrowIfCancellationRequested();
            var size = Size(bundle);
            if (size > MaximumBundleBytes || (archiveBytes += size) > MaximumBundleBytes)
                throw new InvalidDataException("P8 nested archives exceed the retained byte budget.");
            if (!J2MeResourceArchive.IsResourceFileName(bundle.EntryName)) continue;
            using var stream = bundle.OpenRead(token);
            if (stream.Length != size)
                throw new InvalidDataException("P8 resource bundle changed while opening.");
            if (!J2MeResourceArchive.IsArchive(stream))
                continue;

            foreach (var entry in J2MeResourceArchive.GetFileList(stream))
            {
                token.ThrowIfCancellationRequested();
                if (entry.Size > MaximumResource)
                    throw new InvalidDataException("P8 resources exceed the retained byte budget.");
                var id = int.Parse(entry.Name.AsSpan(9, 3), CultureInfo.InvariantCulture);
                var length = checked((int)entry.Size);
                if (!members.TryAdd(id, new Member(bundle, entry.Offset, length)))
                    throw new InvalidDataException("P8 resource IDs are missing or duplicated.");
                var prefix = new byte[Math.Min(MaximumLevelHeader, length)];
                stream.Position = entry.Offset;
                stream.ReadExactly(prefix);
                prefixes.Add(id, prefix);
            }
        }
        var first = FindLevelBase(prefixes, id => members.TryGetValue(id, out var member) ? member.Length : -1, reduced);
        var environmentCount = members.TryGetValue(first + (reduced ? 13 : 18), out var colors)
            ? colors.Length / 6 : 0;
        for (var level = 0; level < 5; level++)
        {
            if (!members.TryGetValue(first + level, out var member) ||
                !ValidLevelHeader(prefixes[first + level], member.Length, environmentCount))
                throw new InvalidDataException("P8 level header is malformed.");
        }
        return new P8ScenePackage(members, first, metrics, reduced, slopeCell, individualImages);
    }

    private static long Size(AssetSource source) => source is ArchiveAssetSource archive
        ? archive.Entry.Size : new FileInfo(source.FileSystemPath!).Length;

    internal static int FindLevelBase(IReadOnlyDictionary<int, byte[]> content, Func<int, int> size, bool reduced)
    {
        var tableOffset = reduced ? 11 : 16;
        var candidates = content.Where(pair => size(pair.Key) == 20).Where(pair =>
        {
            var bytes = pair.Value;
            var first = BinaryPrimitives.ReadInt32BigEndian(bytes);
            return first is >= 0 and <= 222 && pair.Key == first + tableOffset &&
                Enumerable.Range(0, 5).All(i => BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(i * 4)) == first + i) &&
                size(pair.Key - 1) == 100 && size(pair.Key + 1) == 24;
        }).Take(2).ToArray();
        return candidates.Length == 1 ? BinaryPrimitives.ReadInt32BigEndian(candidates[0].Value)
            : throw new InvalidDataException("This package does not have the supported five-level P8 resource layout.");
    }

    private static bool ValidLevelHeader(ReadOnlySpan<byte> header, int length, int environments)
    {
        if (header.Length < 4 || header[2] is 0 or > 32 || header[3] >= environments) return false;
        var headerLength = 4 + header[2] * 8;
        if (header.Length < headerLength) return false;
        var previous = headerLength;
        for (var position = 4; position < headerLength; position += 2)
        {
            var boundary = BinaryPrimitives.ReadUInt16BigEndian(header[position..]);
            if (boundary < previous || position % 8 == 4 && boundary != previous) return false;
            previous = boundary;
        }
        return previous == length;
    }

    internal Dictionary<int, byte[]> ReadResources(CancellationToken token)
    {
        var result = new Dictionary<int, byte[]>();
        foreach (var group in _members.GroupBy(item => item.Value.Bundle))
        {
            token.ThrowIfCancellationRequested();
            using var stream = group.Key.OpenRead(token);
            if (stream.Length > MaximumBundleBytes)
                throw new InvalidDataException("P8 resource bundle changed since discovery.");
            foreach (var (id, member) in group)
            {
                token.ThrowIfCancellationRequested();
                stream.Position = member.Offset;
                var bytes = new byte[member.Length];
                stream.ReadExactly(bytes);
                result.Add(id, bytes);
            }
        }
        return result;
    }
}
