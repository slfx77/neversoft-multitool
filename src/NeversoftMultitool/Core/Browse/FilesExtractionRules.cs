// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Rle;

namespace NeversoftMultitool.Core.Browse;

/// <summary>The sections of the Extraction settings page a checked file can be governed by.</summary>
[Flags]
internal enum FilesExtractionKinds
{
    /// <summary>No section: the file is always written as it is.</summary>
    None = 0,

    /// <summary>The Textures section: texture files, their members, and TIFFs with mip levels.</summary>
    Texture = 1,

    /// <summary>The Bitmaps section: bitmap-only files and single-image TIFFs.</summary>
    Bitmap = 2,

    /// <summary>The Video section.</summary>
    Video = 4,

    /// <summary>The Archives section: an archive that is not a texture file.</summary>
    Archive = 8,

    /// <summary>The Audio section: audio files and the sounds of their banks.</summary>
    Audio = 16
}

/// <summary>Where Extract sends one checked file.</summary>
internal enum FilesExtractionRoute
{
    /// <summary>Its own bytes are written as they are, under its tree path.</summary>
    Original,

    /// <summary>The texture exporters convert it (today's names).</summary>
    Textures,

    /// <summary>The bitmap converter converts it to PNG (today's names).</summary>
    Bitmaps,

    /// <summary>The video conversion converts it to MP4.</summary>
    Videos,

    /// <summary>The Audio view's conversion converts it to WAV.</summary>
    Audio
}

/// <summary>The Extraction page's choices for one Extract; nothing is remembered between sessions, as in BMT.</summary>
/// <param name="ConvertTextures">Convert textures.</param>
/// <param name="KeepCommonTextures">The Textures section's "Do not convert common formats" (PNG, BMP).</param>
/// <param name="ConvertBitmaps">Convert bitmaps.</param>
/// <param name="KeepCommonBitmaps">The Bitmaps section's "Do not convert common formats" (GIF, JPEG, TIFF).</param>
/// <param name="ConvertAudio">Convert audio.</param>
/// <param name="ConvertVideos">Convert videos.</param>
/// <param name="ArchiveContents">Recursively extract archives: archives are opened and written entry by entry.</param>
internal sealed record FilesExtractionChoices(bool ConvertTextures, bool KeepCommonTextures, bool ConvertBitmaps,
    bool KeepCommonBitmaps, bool ConvertAudio, bool ConvertVideos, bool ArchiveContents)
{
    /// <summary>The VAB output rate, or zero to keep each sample's authored rate.</summary>
    internal int VabSampleRate { get; init; }

    /// <summary>The page as it opens: nothing converts, common formats are kept, archives are written whole.</summary>
    internal static FilesExtractionChoices Default { get; } = new(false, true, false, true, false, false, false);
}

/// <summary>What a header probe read from a file's own bytes (<see cref="FilesFileProbe" />).</summary>
/// <param name="IsRegular">
///     Whether the bytes are the standard format the name gives (PNG, BMP, GIF, JPEG, or a TIFF with one image), so
///     Windows opens the file as it is.
/// </param>
/// <param name="TiffLevels">How many images a TIFF stores; 0 for any other file or an unreadable TIFF.</param>
/// <param name="HasAudioHeader">
///     Whether a .dat or unnamed file begins as a sound the Audio view found from its bytes
///     (<see cref="FilesAudioHeaders" />).
/// </param>
internal readonly record struct FilesFileFacts(bool IsRegular, int TiffLevels, bool HasAudioHeader = false);

/// <summary>The checked files of one Extract by route, each list in tree order.</summary>
/// <param name="Originals">The files written as they are.</param>
/// <param name="Textures">The files the texture exporters convert.</param>
/// <param name="Bitmaps">The files the bitmap converter converts.</param>
/// <param name="Audio">The files the audio conversion converts.</param>
/// <param name="Videos">The files the video conversion converts.</param>
internal sealed record FilesExtractionSplit(IReadOnlyList<BrowseNode> Originals, IReadOnlyList<BrowseNode> Textures,
    IReadOnlyList<BrowseNode> Bitmaps, IReadOnlyList<BrowseNode> Audio, IReadOnlyList<BrowseNode> Videos);

/// <summary>
///     What Extract does with each checked file, as BMT's Extraction page decides it: every file is written as it is
///     unless its section's Convert box is on. Each section keeps the converter route Files already had, so converted
///     names stay as they were: texture media (PNG and BMP included, the Dec 8 ruling) goes to the texture exporters,
///     bitmap-only media to the bitmap converter, video to the video conversion, audio to the Audio view's conversion.
///     A TIFF with more than one stored image is a texture (a mip chain) and converts through the bitmap converter,
///     which writes its levels as _mipN.png. A .dat or unnamed file goes to the audio conversion only when its first
///     bytes are a sound the Audio view found from its bytes (<see cref="FilesAudioHeaders" />). A file takes one route,
///     except a GBA or GBC cart, which holds pictures and music: with Convert textures and Convert audio both on, both
///     convert it, into the one folder of its name where each view's own export writes.
/// </summary>
/// <remarks>
///     "Do not convert common formats" keeps a regular PNG or BMP (Textures) and a regular GIF, JPEG or single-image
///     TIFF (Bitmaps) as they are: the header probe must read, from the file's own bytes, the format its name gives.
///     TGA is never common: Windows does not open it, and PS2 TGAs are not plain TGA. Pure functions; the probe runs
///     only for the checked files <see cref="NeedsFacts" /> names, and reads only their first bytes but for a TIFF.
/// </remarks>
internal static class FilesExtractionRules
{
    private static readonly string[] CommonSuffixes = [".png", ".bmp", ".gif", ".jpg", ".jpeg", ".tif", ".tiff"];

    /// <summary>The sections that can govern a node, read from its name and media; no file is read.</summary>
    /// <param name="node">Any node.</param>
    /// <returns>
    ///     Texture for a texture file or a texture member; Bitmap for a bitmap file, plus Texture for a TIFF (either
    ///     may govern it until its levels are read); Video for a video file; Audio for an audio file or a bank's
    ///     sound, or a .dat or unnamed file whose bytes may be a sound; Archive for an archive that is not a texture
    ///     file; None for a folder, the root and every other file. A member also has its file's kinds, since an
    ///     Extract writes the file for it: a GBA cart's picture shows the Audio section too, whose box can decide the
    ///     cart's route.
    /// </returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    internal static FilesExtractionKinds KindsOf(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Kind == BrowseNodeKind.Member)
        {
            var member = (node.Media & BrowseMedia.Texture) != 0 ? FilesExtractionKinds.Texture
                : FilesExtractionKinds.None;
            member = (node.Media & BrowseMedia.Audio) != 0 ? member | FilesExtractionKinds.Audio : member;
            return node.Parent is { Kind: not BrowseNodeKind.Member } file ? member | KindsOf(file) : member;
        }

        var kinds = FilesExtractionKinds.None;
        if (FilesTextureFiles.IsTextureFile(node))
        {
            kinds |= FilesExtractionKinds.Texture;
        }
        else if (node.Kind == BrowseNodeKind.Archive && node.Origin is SourceEntryOrigin or ArchiveEntryOrigin)
        {
            kinds |= FilesExtractionKinds.Archive;
        }

        if (FilesBitmapFiles.IsBitmapFile(node))
        {
            kinds |= IsTiff(node) ? FilesExtractionKinds.Bitmap | FilesExtractionKinds.Texture
                : FilesExtractionKinds.Bitmap;
        }

        if (FilesVideoFiles.IsVideoFile(node))
        {
            kinds |= FilesExtractionKinds.Video;
        }

        if (FilesAudioFiles.IsAudioFile(node) || FilesAudioHeaders.IsCandidate(node))
        {
            kinds |= FilesExtractionKinds.Audio;
        }

        return kinds;
    }

    /// <summary>Whether a name is one of the common formats: .png, .bmp, .gif, .jpg, .jpeg, .tif or .tiff.</summary>
    /// <param name="name">A file name or path.</param>
    /// <returns>True for a common format's name; false for TGA and every game format.</returns>
    /// <exception cref="ArgumentNullException">The name is null.</exception>
    internal static bool IsCommonFormatName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return OrdinalFileName.HasAnySuffix(name, CommonSuffixes);
    }

    /// <summary>Whether a file's route depends on its bytes, so the header probe must read it first.</summary>
    /// <param name="file">A captured file.</param>
    /// <param name="choices">The page's choices.</param>
    /// <returns>
    ///     True for a TIFF while either picture section converts, for a common format's name while its section
    ///     converts and keeps common formats, and for a .dat or unnamed file while Convert audio is on; false
    ///     otherwise, so no other file is read before it is written.
    /// </returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal static bool NeedsFacts(BrowseNode file, FilesExtractionChoices choices)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(choices);
        if (FilesAudioHeaders.IsCandidate(file))
        {
            return choices.ConvertAudio;
        }

        if (FilesBitmapFiles.IsBitmapFile(file) && IsTiff(file))
        {
            return choices.ConvertTextures || choices.ConvertBitmaps;
        }

        if (!IsCommonFormatName(file.Name))
        {
            return false;
        }

        if (FilesTextureFiles.IsTextureFile(file))
        {
            return choices is { ConvertTextures: true, KeepCommonTextures: true };
        }

        return FilesBitmapFiles.IsBitmapFile(file) && choices is { ConvertBitmaps: true, KeepCommonBitmaps: true };
    }

    /// <summary>Where Extract sends one file.</summary>
    /// <param name="file">A captured file: a node with bytes of its own.</param>
    /// <param name="choices">The page's choices.</param>
    /// <param name="facts">The probe's facts, or the default (not regular, no levels) for a file not read.</param>
    /// <returns>The route.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal static FilesExtractionRoute Route(BrowseNode file, FilesExtractionChoices choices, FilesFileFacts facts)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(choices);
        if (FilesTextureFiles.IsTextureFile(file))
        {
            // A GBA cart is pictures and music: with its pictures not converted, Convert audio still converts it.
            return Converts(choices.ConvertTextures, choices.KeepCommonTextures, file, facts)
                ? FilesExtractionRoute.Textures
                : AudioRoute(file, choices, facts);
        }

        if (FilesBitmapFiles.IsBitmapFile(file))
        {
            if (IsTiff(file) && facts.TiffLevels > 1)
            {
                // A mip chain is a texture; it is never a common format, and the bitmap converter writes its levels.
                return choices.ConvertTextures ? FilesExtractionRoute.Bitmaps : FilesExtractionRoute.Original;
            }

            return Converts(choices.ConvertBitmaps, choices.KeepCommonBitmaps, file, facts)
                ? FilesExtractionRoute.Bitmaps
                : FilesExtractionRoute.Original;
        }

        if (FilesVideoFiles.IsVideoFile(file))
        {
            return choices.ConvertVideos ? FilesExtractionRoute.Videos : FilesExtractionRoute.Original;
        }

        return AudioRoute(file, choices, facts);
    }

    /// <summary>
    ///     Splits the captured files by route, keeping tree order in each list. A cart the textures take is also in the
    ///     audio list while Convert audio is on, so its sounds are not left out.
    /// </summary>
    /// <param name="files">The captured files (<see cref="FilesChecks.CaptureFiles" />), in tree order.</param>
    /// <param name="choices">The page's choices.</param>
    /// <param name="facts">The probe's facts for the files <see cref="NeedsFacts" /> named; others are absent.</param>
    /// <returns>The split.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal static FilesExtractionSplit Split(IReadOnlyList<BrowseNode> files, FilesExtractionChoices choices,
        IReadOnlyDictionary<BrowseNode, FilesFileFacts> facts)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(choices);
        ArgumentNullException.ThrowIfNull(facts);
        List<BrowseNode> originals = [];
        List<BrowseNode> textures = [];
        List<BrowseNode> bitmaps = [];
        List<BrowseNode> audio = [];
        List<BrowseNode> videos = [];
        foreach (var file in files)
        {
            var known = facts.GetValueOrDefault(file);
            var list = Route(file, choices, known) switch
            {
                FilesExtractionRoute.Textures => textures,
                FilesExtractionRoute.Bitmaps => bitmaps,
                FilesExtractionRoute.Audio => audio,
                FilesExtractionRoute.Videos => videos,
                _ => originals
            };
            list.Add(file);
            if (ReferenceEquals(list, textures) && AudioRoute(file, choices, known) == FilesExtractionRoute.Audio)
            {
                audio.Add(file);
            }
        }

        return new FilesExtractionSplit(originals, textures, bitmaps, audio, videos);
    }

    /// <summary>Where an audio file goes, and every file no other section converts.</summary>
    /// <param name="file">The file.</param>
    /// <param name="choices">The page's choices.</param>
    /// <param name="facts">The probe's facts.</param>
    /// <returns>
    ///     Audio while Convert audio is on for an audio file, and for a .dat or unnamed file whose first bytes are a
    ///     sound; else Original.
    /// </returns>
    private static FilesExtractionRoute AudioRoute(BrowseNode file, FilesExtractionChoices choices,
        FilesFileFacts facts) =>
        choices.ConvertAudio && (FilesAudioFiles.IsAudioFile(file) ||
                                 facts.HasAudioHeader && FilesAudioHeaders.IsCandidate(file))
            ? FilesExtractionRoute.Audio
            : FilesExtractionRoute.Original;

    /// <summary>Whether a section converts a file: Convert is on, unless it keeps the file as a regular one.</summary>
    /// <param name="convert">The section's Convert box.</param>
    /// <param name="keepCommon">The section's "Do not convert common formats" box.</param>
    /// <param name="file">The file.</param>
    /// <param name="facts">The probe's facts.</param>
    /// <returns>True when the file converts.</returns>
    private static bool Converts(bool convert, bool keepCommon, BrowseNode file, FilesFileFacts facts) =>
        convert && !(keepCommon && IsCommonFormatName(file.Name) && facts.IsRegular);

    /// <summary>Whether a node's name is a TIFF's.</summary>
    /// <param name="node">A node.</param>
    /// <returns>True for .tif and .tiff.</returns>
    private static bool IsTiff(BrowseNode node) => BitmapFile.IsTiffExtension(node.Name);
}
