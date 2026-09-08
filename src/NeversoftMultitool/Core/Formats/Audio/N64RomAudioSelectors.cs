using NeversoftMultitool.Core.Formats.N64;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>The existing strict ROM singleton selectors, shared by inspection and playback.</summary>
internal static class N64RomAudioSelectors
{
    internal static N64RomAudioWaveSources SelectWavePair(
        IReadOnlyList<N64AssetCarver.CarvedAsset> assets,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var pointers = new List<N64AssetCarver.CarvedAsset>();
        foreach (var asset in assets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (N64SoundToolsBank.HasPointerMagic(asset.Data) && IsValidPointer(asset.Data))
            {
                pointers.Add(asset);
            }
        }

        if (pointers.Count != 1)
        {
            throw new InvalidDataException(
                $"ROM carve must contain exactly one structurally valid Sound Tools PTR; found {pointers.Count} PTR");
        }

        var pointer = pointers[0];
        var waves = new List<N64AssetCarver.CarvedAsset>();
        foreach (var asset in assets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (N64SoundToolsBank.HasWaveMagic(asset.Data) && IsValidPair(pointer.Data, asset.Data))
            {
                waves.Add(asset);
            }
        }

        if (waves.Count != 1)
        {
            throw new InvalidDataException(
                $"ROM carve must contain exactly one structurally valid Sound Tools WBK; found {waves.Count} WBK");
        }

        var wave = waves[0];
        return new N64RomAudioWaveSources(pointer.Data, wave.Data, Path.GetFileName(pointer.Path),
            Path.GetFileName(wave.Path));
    }

    internal static N64RomAudioFxSources SelectFxSources(
        IReadOnlyList<N64AssetCarver.CarvedAsset> assets,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var pointers = assets.Where(static asset => N64SoundToolsBank.HasPointerMagic(asset.Data)).ToArray();
        if (pointers.Length != 1)
        {
            throw new InvalidDataException(
                $"ROM carve must contain exactly one Sound Tools PTR; found {pointers.Length}");
        }

        var pointer = pointers[0];
        var pointerBank = N64SoundToolsBank.ParsePointer(pointer.Data);
        var candidates = new List<(N64AssetCarver.CarvedAsset Asset, N64SoundToolsFxBank Bank)>();
        foreach (var asset in assets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (N64SoundToolsFxBank.TryParse(asset.Data, pointerBank, out var bank))
            {
                candidates.Add((asset, bank!));
            }
        }

        if (candidates.Count != 1)
        {
            throw new InvalidDataException(
                $"ROM carve must contain exactly one structurally valid Sound Tools BFX; found {candidates.Count}");
        }

        var candidate = candidates[0];
        return new N64RomAudioFxSources(candidate.Asset.Data, pointer.Data, Path.GetFileName(candidate.Asset.Path),
            Path.GetFileName(pointer.Path), candidate.Bank, pointerBank);
    }

    internal static IReadOnlyList<N64SfxCueBankSource> SelectCueBanks(
        IReadOnlyList<N64AssetCarver.CarvedAsset> assets,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assets);
        cancellationToken.ThrowIfCancellationRequested();
        var banks = new List<N64SfxCueBankSource>();
        foreach (var asset in assets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Exact structural scan also retains legacy banks named .bin.
            if (N64SfxCueBank.TryParse(asset.Data, out var bank))
            {
                banks.Add(new N64SfxCueBankSource(asset.Path, bank!));
            }
        }

        banks.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.Source, right.Source));
        return banks;
    }

    private static bool IsValidPointer(ReadOnlySpan<byte> data)
    {
        try
        {
            N64SoundToolsBank.ParsePointer(data);
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static bool IsValidPair(ReadOnlySpan<byte> pointer, ReadOnlySpan<byte> wave)
    {
        try
        {
            N64SoundToolsBank.Parse(pointer, wave);
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}
