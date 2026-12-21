// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool;

/// <summary>
///     Lists the sounds of an audio file that holds several, as the Audio view expanded it: a VAB or KAT's samples, or
///     the cues of the SFX sheets of its folder that it owns; an FSB, THAW XMA or Zodiac bank's sounds; a Wii effects
///     bank's sounds; a Proving Ground Wii stream index's stereo cues; an N64 ROM's effects and cues, listed under the
///     wave bank its carve names; an XA file's channels; a GBA cart's GAX songs and samples; the THPS3 GBC cart's
///     waves. A file of one sound stays a file and plays on a single click.
/// </summary>
/// <remarks>Lists on a worker through the rows the preview and Extract share.</remarks>
internal sealed class AudioMemberProvider : IBrowseMemberProvider
{
    private readonly Func<BrowseTree?> _tree;
    private readonly FilesAudioRows _rows;

    /// <summary>Lists through the rows Files keeps per audio file.</summary>
    /// <param name="rows">The rows shared with the preview and Extract.</param>
    /// <param name="tree">The tree shown now; a container of another tree lists nothing.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal AudioMemberProvider(FilesAudioRows rows, Func<BrowseTree?> tree)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(tree);
        _rows = rows;
        _tree = tree;
    }

    /// <summary>Claims the audio names whose format can hold several sounds.</summary>
    /// <param name="fileName">The file's name.</param>
    /// <param name="media">The media the name rules claim.</param>
    /// <returns>True for a possible bank.</returns>
    public bool Claims(string fileName, BrowseMedia media)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        if ((media & BrowseMedia.Audio) == 0)
        {
            return false;
        }

        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return extension is ".vab" or ".kat" or ".xa" or ".gba" or ".gbc" ||
               Fsb3AudioBank.HasSupportedFileName(fileName) || ThawXmaBank.HasSupportedFileName(fileName) ||
               ZodiacSoundBank.HasSupportedFileName(fileName) || NintendoSfxBank.HasBankName(fileName) ||
               ProvingGroundWiiStreamBank.HasIndexName(fileName) || ProvingGroundWiiStreamBank.HasWadName(fileName) ||
               fileName.EndsWith(FilesAudioFiles.N64WaveBankSuffix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reads the file's sound list and returns one member per sound, in the file's order.</summary>
    /// <param name="request">The container node and its bytes.</param>
    /// <param name="cancellationToken">Stops the listing.</param>
    /// <returns>The members; a file that is not such a bank gives none, and it is then not entered.</returns>
    /// <exception cref="ArgumentNullException">The request is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    public IReadOnlyList<BrowseMemberRow> List(BrowseMemberRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (_tree() is not { } tree || !tree.Owns(request.Container) ||
            _rows.Admit(request.Container, tree, cancellationToken) is not { } admission)
        {
            return [];
        }

        if (admission.Sounds is { } files)
        {
            return [.. files.Select(static file =>
                new BrowseMemberRow(file.FileName, BrowseMedia.Audio, file, file.Size))];
        }

        // An XA file is a bank only when it has several channels, which its listing finds out.
        if (admission.Entry is not { } bank || !bank.IsExpandable && bank.AudioFormat != "XA")
        {
            return [];
        }

        var sounds = bank.CachedChildren ??
            bank.CacheChildren(AudioConverterTabOperations.EnumerateChildren(bank, cancellationToken));
        return [.. sounds.Select(static sound => new BrowseMemberRow(NameOf(sound), BrowseMedia.Audio, sound,
            sound.DataSize))];
    }

    /// <summary>The Audio view's label of a sound, without the colon a file name cannot hold.</summary>
    /// <param name="sound">A sound of a bank.</param>
    /// <returns>The member's name.</returns>
    internal static string NameOf(AudioSampleEntry sound)
    {
        ArgumentNullException.ThrowIfNull(sound);
        var culture = CultureInfo.InvariantCulture;
        if (sound.CueIndex is { } cue && sound.CueSheet is { } sheet)
        {
            var label = string.Create(culture, $"Cue {cue:D3} (sample {sound.SampleIndex:D3})");
            return sound.Parent.CueSheets.Count > 1 ? Path.GetFileNameWithoutExtension(sheet.FileName) + " " + label
                : label;
        }

        return string.IsNullOrWhiteSpace(sound.SampleName)
            ? string.Create(culture, $"{sound.SampleIndex:D3}")
            : string.Create(culture, $"{sound.SampleIndex:D5} {sound.SampleName}");
    }
}
