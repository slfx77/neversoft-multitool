// SPDX-License-Identifier: 0BSD
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.CLI;

internal static class GbaSkaterExportCommand
{
    internal static bool TryRun(string path, string? id, TextWriter output, Action<MeshImportRequest> write,
        CancellationToken token) => NdsCartridgeInputs.Run(inputs =>
    {
        var roster = GbaSkaterRoster.Open(path, inputs, token);
        if (roster is null)
        {
            return false;
        }
        if (id is null)
        {
            foreach (var row in roster.Rows)
            {
                output.WriteLine($"{row.Id}\t{row.DisplayName}");
            }
        }
        else
        {
            var row = roster.Select(id);
            write(new MeshImportRequest
            {
                Source = row.Source,
                FileName = row.Source.EntryName,
                OutputStem = row.Id,
                SourceKind = ModelSourceKind.GbaModel,
                CancellationToken = token
            });
        }
        return true;
    });

    internal static void RunAnimation(string path, string id, int? clipIndex, TextWriter output,
        Action<GbaSkaterRoster.Entry, int> write, CancellationToken token) => NdsCartridgeInputs.Run(inputs =>
    {
        var roster = GbaSkaterRoster.Open(path, inputs, token)
            ?? throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.GbaAnimationRequiresCartridge"));
        var rider = roster.Select(id);
        var rom = rider.Source.TryReadCompanion(GbaLevelCarver.RomEntryName);
        var clips = rom is null ? null : GbaRiderClips.TryList(rom, rider.Source.ReadBytes());
        if (clips is null || !clips.Any(static clip => clip.TickCount > 0))
        {
            throw new InvalidDataException(CliHelp.Format("CLI.MeshSkater.GbaAnimationUnavailable", rider.Id));
        }

        if (clipIndex is { } index)
        {
            if (!clips.Any(clip => clip.Index == index && clip.TickCount > 0))
            {
                throw new ArgumentException(CliHelp.Format("CLI.MeshSkater.GbaAnimationInvalidIndex", index, rider.Id));
            }

            write(rider, index);
        }
        else
        {
            foreach (var clip in clips.Where(static clip => clip.TickCount > 0))
            {
                token.ThrowIfCancellationRequested();
                output.WriteLine(FormattableString.Invariant(
                    $"{clip.Index}\t{GbaRiderClips.ExportName(clip)}\t{clip.TickCount}"));
            }
        }
        return true;
    });
}

/// <summary>Retail GBA skater rows and the original cartridge retained for their companions.</summary>
internal sealed class GbaSkaterRoster
{
    internal sealed record Entry(string Id, string DisplayName, ArchiveAssetSource Source);

    private GbaSkaterRoster(ExploreSourceLifetime owner, IReadOnlyList<Entry> rows)
    {
        Owner = owner;
        Rows = rows;
    }

    internal ExploreSourceLifetime Owner { get; }
    internal IReadOnlyList<Entry> Rows { get; }

    internal Entry Select(string id) => Rows.FirstOrDefault(row => row.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));

    internal static bool HasCandidate(string path, CancellationToken token = default) =>
        Candidates(path, token).Any();

    internal static GbaSkaterRoster? Open(string path, List<IAsyncDisposable> inputs, CancellationToken token)
    {
        var candidates = Candidates(path, token).ToArray();
        var folder = Directory.Exists(path);
        GbaSkaterRoster? roster = null;
        if (candidates.Length != 0)
        {
            var directory = folder ? path : Path.GetDirectoryName(Path.GetFullPath(path))!;
            var session = new BrowserSession();
            inputs.Add(session);
            session.ReplaceAsync(new FolderAssetSource(directory), token).AsTask().GetAwaiter().GetResult();
            var owner = new ExploreSourceLifetime(session.Current!);
            inputs.Add(owner);
            foreach (var cartridge in candidates)
            {
                if (owner.OpenFolderGbaCartridge(cartridge, token) is not { } cart ||
                    cart.FindByPath("models/" + GbaLevelCarver.RomEntryName) is not { } companion)
                {
                    continue;
                }
                var profiles = ReadProfiles(cart.ReadEntryBytes(companion), token);
                if (profiles.Count == 0)
                {
                    continue;
                }
                var rows = new List<Entry>(profiles.Count);
                foreach (var profile in profiles)
                {
                    token.ThrowIfCancellationRequested();
                    var member = cart.FindByPath(profile.Path);
                    if (member is null || member.Size != profile.Size)
                    {
                        throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingGbaRoster"));
                    }
                    rows.Add(new Entry(member.Name[..^".chr.gba".Length], profile.Name, new ArchiveAssetSource(cart, member)));
                }
                if (roster is not null)
                {
                    throw new InvalidDataException(CliHelp.Format("CLI.MeshSkater.AmbiguousGbaRoster",
                        string.Join(", ", roster.Rows[0].Source.Backend.ArchivePath, cartridge)));
                }
                roster = new GbaSkaterRoster(owner, rows);
            }
            owner.CompleteScan();
        }
        if (roster is null && !folder && IsRomPath(path))
        {
            throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingGbaRoster"));
        }
        return roster;
    }

    private static IEnumerable<string> Candidates(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        IEnumerable<string> paths = Directory.Exists(path)
            ? Directory.EnumerateFiles(path, "*.gba", new EnumerationOptions
            {
                MatchCasing = MatchCasing.CaseInsensitive,
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false
            })
            : IsRomPath(path) ? [path] : [];
        var header = new byte[0xB0];
        foreach (var file in paths)
        {
            token.ThrowIfCancellationRequested();
            using var stream = File.OpenRead(file);
            if (stream.Length <= 32 * 1024 * 1024 &&
                stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length &&
                ReadKind(header) != RosterKind.None)
            {
                yield return file;
            }
        }
    }

    private static bool IsRomPath(string path) => Path.GetExtension(path).Equals(".gba", StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<Profile> ReadProfiles(ReadOnlySpan<byte> rom, CancellationToken token) => ReadKind(rom) switch
    {
        RosterKind.Thps2 => ReadThps2(rom, token),
        RosterKind.Thps3 => GbaThps3ProRoster.Read(rom)
            .Select(pro => new Profile(pro.EntryName, pro.Name, GbaThps3ProRoster.RecordSize)).ToArray(),
        RosterKind.Thps4 => GbaThps4ProRoster.Read(rom)
            .Select(pro => NamedProfile(pro.Index, pro.Name, GbaThps4ProRoster.RecordSize)).ToArray(),
        RosterKind.S3D => GbaS3DProRoster.Read(rom)
            .Select(pro => NamedProfile(pro.Index, pro.Name, GbaS3DProRoster.RecordSize)).ToArray(),
        RosterKind.DownhillJam => GbaDhjRiderCatalog.List(rom, token)
            .Select(rider => new Profile(rider.EntryName, rider.DisplayName, GbaDhjRiderCatalog.RecordSize)).ToArray(),
        _ => []
    };

    private static IReadOnlyList<Profile> ReadThps2(ReadOnlySpan<byte> rom, CancellationToken token)
    {
        var model = GbaSkaterModel.TryLocate(rom);
        if (model is null)
        {
            return [];
        }
        var rows = new List<Profile>(model.CharacterCount);
        for (var index = 0; index < model.CharacterCount; index++)
        {
            token.ThrowIfCancellationRequested();
            if (GbaSkaterModel.TryGetCharacterName(rom, model, index) is { } name)
            {
                rows.Add(NamedProfile(index, name, GbaSkaterModel.CharacterRecordSize));
            }
        }
        return rows;
    }

    private static Profile NamedProfile(int index, string name, int size) =>
        new(GbaLevelCarver.SkaterEntryPath(index, name), name, size);

    private static RosterKind ReadKind(ReadOnlySpan<byte> header) => header.Length < 0xB0 ? RosterKind.None :
        Encoding.ASCII.GetString(header.Slice(0xAC, 4)) switch
        {
            "ATHE" => RosterKind.Thps2,
            "AT3E" => RosterKind.Thps3,
            "AT6E" => RosterKind.Thps4,
            "BTOE" or "B2TE" or "BH9E" => RosterKind.S3D,
            "BXSE" => RosterKind.DownhillJam,
            _ => RosterKind.None
        };

    private sealed record Profile(string Path, string Name, int Size);

    private enum RosterKind { None, Thps2, Thps3, Thps4, S3D, DownhillJam }
}
