// SPDX-License-Identifier: 0BSD

using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool;

/// <summary>
///     The Audio view's row of each audio file of Explore &gt; Assets, made from its bytes on first use and kept for the
///     node (<see cref="FilesAudioAdmission" />); a bank's sounds, the preview and Extract read the same row. A VAB or
///     KAT owns the SFX cue sheets of its folder that the Audio view's pairing gives it (same stem first, then the
///     high-confidence cue layout), so its members are the cues, as they were in the Audio view. A Wii effects bank
///     under sounds/pak of its game, and a Proving Ground Wii stream index beside its streamsn.wad, have no row of
///     their own: their sounds are files of their own, one row each. The wave bank an N64 ROM's carve names is the
///     Audio view's row of the whole ROM, whose members are its effects and cues.
/// </summary>
/// <remarks>Safe on any thread; an admission that throws or is canceled is not kept.</remarks>
internal sealed class FilesAudioRows
{
    private readonly ConditionalWeakTable<BrowseNode, Admission> _rows = new();
    private readonly ConditionalWeakTable<BrowseNode, Dictionary<BrowseNode, AudioCueSheetBinding[]>> _sheets = new();

    /// <summary>The row a node already has, or the parent and sound of a bank member.</summary>
    /// <param name="node">An audio file or a member of a bank.</param>
    /// <param name="parent">The file's row, the member's bank, or the row of a Wii bank's sound.</param>
    /// <param name="sample">The member's sound, or null for a file and for a Wii bank's sound.</param>
    /// <returns>True when the node is a member or was admitted as audio.</returns>
    internal bool TryFind(BrowseNode node, out AudioFileEntry? parent, out AudioSampleEntry? sample)
    {
        ArgumentNullException.ThrowIfNull(node);
        sample = null;
        if (node.Origin is MemberOrigin member)
        {
            if (member.Item is AudioFileEntry sound)
            {
                parent = sound;
                return true;
            }

            sample = member.Item as AudioSampleEntry;
            parent = sample?.Parent;
            return sample is not null;
        }

        parent = _rows.TryGetValue(node, out var known) ? known.Entry : null;
        return parent is not null;
    }

    /// <summary>Whether a file was already read and found not to be audio.</summary>
    /// <param name="node">A file node.</param>
    /// <returns>True after a refusal.</returns>
    internal bool IsRefused(BrowseNode node) =>
        _rows.TryGetValue(node, out var known) && known is { Entry: null, Sounds: null };

    /// <summary>Reads an audio-named file once and keeps its row; run on a worker while its lease is held.</summary>
    /// <param name="file">A loose file or archive entry with audio media.</param>
    /// <param name="tree">The tree it belongs to, whose folder gives a bank its cue sheets.</param>
    /// <param name="token">Stops the reads.</param>
    /// <returns>The admission, or null for a node without bytes of its own.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    internal Admission? Admit(BrowseNode file, BrowseTree tree, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(tree);
        if (_rows.TryGetValue(file, out var known))
        {
            return known;
        }

        if (file.Origin is not (SourceEntryOrigin or ArchiveEntryOrigin) ||
            BrowseAssetSources.Create(file, tree) is not { } source)
        {
            return null;
        }

        if (file.Name.EndsWith(FilesAudioFiles.N64WaveBankSuffix, StringComparison.OrdinalIgnoreCase))
        {
            var rom = AdmitN64Rom(file, source);
            return _rows.GetValue(file, _ => rom);
        }

        if (NintendoSfxBank.HasBankName(file.Name) || ProvingGroundWiiStreamBank.HasIndexName(file.Name) ||
            ProvingGroundWiiStreamBank.HasWadName(file.Name))
        {
            var bank = AdmitWiiBank(file, source, token);
            return _rows.GetValue(file, _ => bank);
        }

        var size = file.Size ?? (source.FileSystemPath is { } path ? new FileInfo(path).Length : 0);
        var sheets = CueSheetsOf(file, tree, token);
        var entry = FilesAudioAdmission.Admit(file.Name, file.Path, size, source, sheets, out var refusal, token);
        return _rows.GetValue(file, _ => new Admission(entry, refusal));
    }

    /// <summary>
    ///     The Audio view's row of the ROM an N64 wave bank was carved from: its effects and cues are rendered from the
    ///     whole ROM, which is read from disk when it is first listed or converted. The row is named after the ROM, so
    ///     its WAVs go to the folder of the ROM's name.
    /// </summary>
    private static Admission AdmitN64Rom(BrowseNode file, AssetSource source)
    {
        if (source is not ArchiveAssetSource
            {
                Backend: { Type: ArchiveAssetType.N64, FileSystem.Parent: null, ArchivePath: var romPath }
            } || !File.Exists(romPath))
        {
            return new Admission(null, "An N64 wave bank is read only from inside a ROM that is a file on disk.");
        }

        var rom = new FileSystemAssetSource(romPath);
        return new Admission(new AudioFileEntry
        {
            FileName = Path.GetFileName(romPath),
            AudioFormat = "N64 ROM",
            Source = rom,
            RelativePath = file.Path,
            Size = new FileInfo(romPath).Length,
            N64Session = new N64RomAudioSession(rom)
        }, null);
    }

    /// <summary>
    ///     A Wii effects bank's sounds or a Proving Ground Wii stream index's stereo cues, read as the Audio view read
    ///     them: the bank names its sounds only through the game's metadata beside it, and the index's cues are in the
    ///     streamsn.wad beside it, so only a loose file of the game installation is read.
    /// </summary>
    private static Admission AdmitWiiBank(BrowseNode file, AssetSource source, CancellationToken token)
    {
        var effects = NintendoSfxBank.HasBankName(file.Name);
        if (source.FileSystemPath is not { } path || effects && !NintendoSfxAudioRows.IsBankCandidate(path))
        {
            return new Admission(null, effects
                ? "A Wii effects bank is read only from sounds/pak of its game installation."
                : "A Wii stream index is read only beside the streamsn.wad of its game installation.");
        }

        try
        {
            if (effects)
            {
                return new Admission(null, null, NintendoSfxAudioRows.Read(path, file.Path, token));
            }

            var folder = file.Parent?.Path;
            var sounds = ProvingGroundWiiStreamBank.HasWadName(path)
                ? ProvingGroundWiiAudioRows.ReadWad(path, folder, token)
                : ProvingGroundWiiAudioRows.ReadIndex(path, folder, token);
            return new Admission(null, null, sounds);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException
                                          or UnauthorizedAccessException)
        {
            return new Admission(null, error.Message);
        }
    }

    /// <summary>The cue sheets a bank owns among its folder's files, in the Audio view's order.</summary>
    private AudioCueSheetBinding[] CueSheetsOf(BrowseNode bank, BrowseTree tree, CancellationToken token)
    {
        if (!IsBankName(bank.Name) || bank.Parent is not { } folder)
        {
            return [];
        }

        if (_sheets.TryGetValue(folder, out var known))
        {
            return known.GetValueOrDefault(bank) ?? [];
        }

        var members = folder.Children.Where(static node =>
            node.Origin is SourceEntryOrigin or ArchiveEntryOrigin &&
            (IsBankName(node.Name) || AudioConverterTabOperations.IsSfxCueSheet(node.Name))).ToArray();
        var candidates = new SfxScanCandidate[members.Length];
        for (var index = 0; index < members.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            candidates[index] = new SfxScanCandidate(index, members[index].Path, ReadCueData(members[index], tree));
        }

        var owned = new Dictionary<BrowseNode, List<AudioCueSheetBinding>>();
        foreach (var item in SfxExactStemOwnership.Plan(candidates))
        {
            if (item.BankIndex is not { } bankIndex || (uint)bankIndex >= (uint)members.Length ||
                (uint)item.CueIndex >= (uint)members.Length ||
                BrowseAssetSources.Create(members[item.CueIndex], tree) is not { } cueSource)
            {
                continue;
            }

            var cue = members[item.CueIndex];
            if (!owned.TryGetValue(members[bankIndex], out var list))
            {
                owned.Add(members[bankIndex], list = []);
            }

            list.Add(new AudioCueSheetBinding(cue.Name, cue.Path, cueSource));
        }

        var plan = owned.ToDictionary(static pair => pair.Key, static pair => pair.Value
            .OrderBy(static sheet => sheet.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static sheet => sheet.RelativePath, StringComparer.Ordinal).ToArray());
        return _sheets.GetValue(folder, _ => plan).GetValueOrDefault(bank) ?? [];
    }

    /// <summary>A sheet's bytes for the cue-layout pairing; an unreadable sheet pairs by its stem alone.</summary>
    private static byte[]? ReadCueData(BrowseNode node, BrowseTree tree)
    {
        if (!AudioConverterTabOperations.IsSfxCueSheet(node.Name))
        {
            return null;
        }

        try
        {
            return BrowseAssetSources.Create(node, tree)?.ReadBytes();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>The bank names a cue sheet can belong to.</summary>
    private static bool IsBankName(string name) =>
        Path.GetExtension(name) is { } extension && (extension.Equals(".vab", StringComparison.OrdinalIgnoreCase) ||
                                                     extension.Equals(".kat", StringComparison.OrdinalIgnoreCase));

    /// <summary>A file's audio row, or why its bytes are not audio the Audio view listed.</summary>
    /// <param name="Entry">The row, or null.</param>
    /// <param name="Refusal">The reason when <paramref name="Entry" /> and <paramref name="Sounds" /> are null.</param>
    /// <param name="Sounds">A Wii effects bank's or stream index's sounds, each a row of its own; else null.</param>
    internal sealed record Admission(AudioFileEntry? Entry, string? Refusal,
        IReadOnlyList<AudioFileEntry>? Sounds = null);
}
