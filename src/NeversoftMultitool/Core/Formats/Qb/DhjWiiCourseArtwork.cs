// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Texture.Ngc;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Reads the original Downhill Jam Wii course image from its main menu package.</summary>
internal static class DhjWiiCourseArtwork
{
    private const uint ImageType = 0xDAD5E950;
    private const uint EmbeddedFilenameFlag = 0x20;
    private const int ImageHeaderBytes = 32;
    private const int MaximumMemberBytes = 2 * 1024 * 1024;
    private const string MainMenuPackage = "worlds/worldZones/z_mainmenu/z_mainmenu.pak.ngc";

    internal static string? FindPackage(string install) => FileSystemAssetSource.FindRelativeFile(install, MainMenuPackage);

    internal static IReadOnlySet<uint> ReadAvailableKeys(string install, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (FindPackage(install) is not { } path)
        {
            return new HashSet<uint>();
        }

        using var source = File.OpenRead(path);
        var entries = PakArchive.GetHeaderRelativeWiiPrimaryFileList(source, token);
        return entries.Where(static entry => entry.PakTypeHash == ImageType && entry.PakAssetChecksum != 0)
            .GroupBy(static entry => entry.PakAssetChecksum)
            .Where(static group => group.Take(2).ToArray() is [var entry] && IsOwnedImage(entry))
            .Select(static group => group.Key).ToHashSet();
    }

    internal static DecodedImage? Read(string install, uint imageChecksum, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (imageChecksum == 0 || FindPackage(install) is not { } path)
        {
            return null;
        }

        using var source = File.OpenRead(path);
        var entries = PakArchive.GetHeaderRelativeWiiPrimaryFileList(source, token);
        ArchiveEntry? image = null;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.PakTypeHash != ImageType || entry.PakAssetChecksum != imageChecksum)
            {
                continue;
            }

            if (image is not null || !IsOwnedImage(entry))
            {
                throw new InvalidDataException($"The original Wii menu image {imageChecksum:X8} is ambiguous or invalid.");
            }

            image = entry;
        }

        if (image is null)
        {
            return null;
        }

        var bytes = DhjWiiGhostAppearance.ReadMember(source, image, MaximumMemberBytes);
        token.ThrowIfCancellationRequested();
        if (!NgcTexFile.IsBareRecord(bytes) || !HasContainedImageData(bytes))
        {
            throw new InvalidDataException($"The original Wii menu image {imageChecksum:X8} has an invalid header or payload range.");
        }

        var result = NgcTexFile.Parse(bytes);
        token.ThrowIfCancellationRequested();
        if (!result.Success || result.Textures is not [var texture] || texture.Pixels is not { } rgba)
        {
            throw new InvalidDataException(result.ErrorMessage ?? $"The original Wii menu image {imageChecksum:X8} could not be decoded.");
        }

        return new DecodedImage(texture.Width, texture.Height, rgba);
    }

    private static bool IsOwnedImage(ArchiveEntry entry) =>
        !entry.InCompanion && !entry.IsCompressed && (entry.PakFlags & EmbeddedFilenameFlag) == 0 &&
        entry.Size is >= ImageHeaderBytes and <= MaximumMemberBytes;

    private static bool HasContainedImageData(ReadOnlySpan<byte> data)
    {
        var length = BinaryPrimitives.ReadUInt32BigEndian(data[16..]);
        var start = BinaryPrimitives.ReadUInt32BigEndian(data[20..]);
        var alpha = BinaryPrimitives.ReadUInt32BigEndian(data[24..]);
        var end = (long)start + length;
        return length > 0 && start >= ImageHeaderBytes && end <= data.Length &&
               (alpha == uint.MaxValue || (alpha >= ImageHeaderBytes && (long)alpha + length <= data.Length &&
                   (alpha >= end || (long)alpha + length <= start)));
    }
}
