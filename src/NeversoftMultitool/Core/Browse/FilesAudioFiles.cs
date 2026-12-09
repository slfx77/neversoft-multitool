// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The audio files of Explore &gt; Assets, by the Audio view's rules. Every name the Audio view admitted by its name
///     has audio media (<see cref="NameRule" />): the console sample and stream formats, the standard and handheld
///     formats, mobile formats, the sound banks Zodiac, FSB and THAW XMA ship, the PS3 and Xbox 360 .wav suffixes, and
///     the GBA and GBC carts whose ROMs carry music. Whether such a file is audio is then decided from its bytes, as the
///     Audio view's scans decided it, when the file is first previewed, entered or extracted.
/// </summary>
/// <remarks>
///     Names the Audio view admitted only from their bytes are not claimed: an unnamed or .dat file is listed like any
///     other file. A name the video rule claims (PSS, PMF, VID, SMO) is a video, and its sound travels with it. A .sfx
///     cue sheet belongs to the bank of its folder and is no file of its own. An N64 ROM is an archive.
/// </remarks>
internal static class FilesAudioFiles
{
    private static readonly string[] Extensions =
    [
        ".adx", ".xa", ".vab", ".vag", ".kat", ".seq", ".pcm", ".snd", ".dee", ".ogg", ".amr", ".kvag", ".mp3", ".ott",
        ".mid", ".midi", ".mmf", ".smaf", ".gba", ".gbc", .. HandheldAudioFormatSupport.Extensions,
        .. StandardAudioFormatSupport.Extensions
    ];

    /// <summary>Claims audio media for the names the Audio view admitted by name; it reads no file.</summary>
    /// <param name="fileName">The file name without folders.</param>
    /// <returns>Audio for an audio name, else None.</returns>
    /// <exception cref="ArgumentNullException">The name is null.</exception>
    internal static BrowseMedia NameRule(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        if (FilesVideoFiles.NameRule(fileName) != BrowseMedia.None)
        {
            return BrowseMedia.None;
        }

        return OrdinalFileName.HasAnySuffix(fileName, Extensions) || ZodiacSoundBank.HasSupportedFileName(fileName) ||
               LatePlatformAudio.HasSupportedFileName(fileName) || ThawXmaBank.HasSupportedFileName(fileName) ||
               Fsb3AudioBank.HasSupportedFileName(fileName)
            ? BrowseMedia.Audio
            : BrowseMedia.None;
    }

    /// <summary>
    ///     Whether a node is audio the preview plays and an Extract converts: audio media and bytes of its own, a loose
    ///     file or an archive entry, or a sound of a bank. A folder and the root of what was opened are not.
    /// </summary>
    /// <param name="node">Any node.</param>
    /// <returns>True for audio.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    internal static bool IsAudio(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return (node.Media & BrowseMedia.Audio) != 0 &&
               node.Origin is SourceEntryOrigin or ArchiveEntryOrigin or MemberOrigin;
    }

    /// <summary>
    ///     Whether a node is an audio file an Extract can convert: audio media and bytes of its own, a loose file or an
    ///     archive entry. A bank's sound is not: its bank is the file.
    /// </summary>
    /// <param name="node">Any node.</param>
    /// <returns>True for an audio file.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    internal static bool IsAudioFile(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return (node.Media & BrowseMedia.Audio) != 0 && node.Kind != BrowseNodeKind.Member &&
               node.Origin is SourceEntryOrigin or ArchiveEntryOrigin;
    }
}
