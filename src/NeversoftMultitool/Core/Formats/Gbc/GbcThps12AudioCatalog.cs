using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Source-proven THPS1/2 GBC music bank selectors and four-channel sound descriptors.
///     This catalog preserves sequence start pointers; it does not infer their lengths
///     from neighboring pointers or treat the rate byte as a standalone playback clock.
/// </summary>
public sealed class GbcThps12AudioCatalog
{
    public enum ChannelOperation
    {
        Stop,
        KeepExisting,
        StartSequence
    }

    public const string ThpsSha256 = "a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c";
    public const string Thps2Sha256 = "9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3";
    public const int MusicSlotCount = 15;
    public const int AudioBankBytes = 16384;

    public const string SequenceExtentStatus =
        "Start pointer retained; bytecode traversal and sequence extent not yet decoded";

    public const string TimingPolicy =
        "Retain native rate byte and selected bank; the state sequencer consumes one frame pass and three rate passes per explicit VBlank enqueue, with ordered untimed register writes; cycle timing and APU rendering are not implemented";

    private static readonly Profile Thps = new("thps-gbc", "Tony Hawk's Pro Skater", ThpsSha256,
        1048576, 8, 0x4D2A, 0x4D48, 29, 0x5331, 0x12B5, 0x12C7, 0x129F, 0xC4F6, 0xDEE0, false);

    private static readonly Profile Thps2 = new("thps2-gbc", "Tony Hawk's Pro Skater 2", Thps2Sha256,
        2097152, 2, 0x4D2F, 0x4D4D, 32, 0x52E0, 0x12B3, 0x12C2, 0x129A, 0xC644, 0xCEE0, true);

    private readonly Profile _profile;
    private readonly byte[] _rom;

    private GbcThps12AudioCatalog(byte[] rom, Profile profile, AudioBank[] banks, MusicSelection[] selections)
    {
        _rom = rom;
        _profile = profile;
        Banks = Array.AsReadOnly(banks);
        MusicSelections = Array.AsReadOnly(selections);
        BankSelectionTableSource = CreateSourceRange(rom, 0, profile.BankSelector, MusicSlotCount);
        UninterpretedBankSelectionTail = CreateSourceRange(rom, 0, profile.BankSelector + MusicSlotCount,
            profile.BankSelectorEnd - profile.BankSelector - MusicSlotCount);
        EffectPriorityTableSource = CreateSourceRange(rom, 0, 0x3FD4, profile.EffectCount);
        SelectorRoutineSource = CreateSourceRange(rom, 0, profile.SelectorRoutine, profile.BankSelector - profile.SelectorRoutine);
        EffectRequestRoutineSource = CreateSourceRange(rom, 0, 0x3F9A, 0x3FD4 - 0x3F9A);
    }

    public string TitleId => _profile.Id;
    public string TitleName => _profile.Name;
    public string RomSha256 => _profile.Sha256;
    public int RomBytes => _profile.RomBytes;
    public int EffectSlotCount => _profile.EffectCount;
    public int SelectedBankAddress => _profile.SelectedBankAddress;
    public int AudioStateAddress => _profile.AudioStateAddress;
    public int EffectChannelStateAddress => AudioStateAddress + 0x18;
    public int MusicChannelStateAddress => AudioStateAddress + 0x9C;
    public int ChannelStateStride => 0x21;
    public IReadOnlyList<AudioBank> Banks { get; }
    public IReadOnlyList<MusicSelection> MusicSelections { get; }
    public SourceRange BankSelectionTableSource { get; }
    public SourceRange UninterpretedBankSelectionTail { get; }
    public SourceRange EffectPriorityTableSource { get; }
    public SourceRange SelectorRoutineSource { get; }
    public SourceRange EffectRequestRoutineSource { get; }

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return rom.Length is 1048576 or 2097152 && FindProfile(rom.Length, Hash(rom)) != null;
    }

    public static GbcThps12AudioCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length is not (1048576 or 2097152))
        {
            throw new InvalidDataException("Unsupported THPS1/2 GBC cartridge extent");
        }

        var snapshot = rom.ToArray();
        var profile = FindProfile(snapshot.Length, Hash(snapshot))
                      ?? throw new InvalidDataException("Unverified THPS1/2 GBC cartridge identity");
        GbcCartridgeHeader.Read(snapshot);
        var banks = new AudioBank[2];
        for (var index = 0; index < banks.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var bank = index == 0 ? 1 : profile.AlternateBank;
            var music = ReadDescriptors(snapshot, bank, profile.MusicTable, MusicSlotCount, token);
            var effects = ReadDescriptors(snapshot, bank, profile.EffectTable, profile.EffectCount, token);
            if (effects[1].Source.Address != profile.EffectTable + profile.EffectCount * 2)
            {
                throw new InvalidDataException("Unexpected source effect-table extent");
            }

            banks[index] = new AudioBank(bank, CreateSourceRange(snapshot, bank, 0x4000, AudioBankBytes),
                CreateSourceRange(snapshot, bank, 0x4000, profile.MusicTable - 9 - 0x4000),
                CreateSourceRange(snapshot, bank, profile.MusicTable, MusicSlotCount * 2),
                CreateSourceRange(snapshot, bank, profile.EffectTable, profile.EffectCount * 2),
                CreateSourceRange(snapshot, bank, profile.EffectTable, profile.FirstMusicDescriptor - profile.EffectTable),
                Array.AsReadOnly(music), Array.AsReadOnly(effects));
        }

        if (banks[0].DriverAndLookupPrefix.Sha256 != banks[1].DriverAndLookupPrefix.Sha256
            || banks[0].SharedEffectRegion.Sha256 != banks[1].SharedEffectRegion.Sha256)
        {
            throw new InvalidDataException("Expected shared audio bank data differs");
        }

        var selections = new MusicSelection[MusicSlotCount];
        for (var index = 0; index < selections.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var configuredBank = snapshot[profile.BankSelector + index];
            if (configuredBank != 1 && configuredBank != profile.AlternateBank)
            {
                throw new InvalidDataException("Music selector references an unavailable audio bank");
            }

            var descriptor = banks[configuredBank == 1 ? 0 : 1].Music[index];
            if (index == 0
                    ? descriptor.Channels.Any(channel => channel.Operation != ChannelOperation.Stop)
                    : descriptor.Channels.All(channel => channel.Operation != ChannelOperation.StartSequence))
            {
                throw new InvalidDataException("Unexpected music stop/sequence selection");
            }

            selections[index] = new MusicSelection(index, CreateSourceRange(snapshot, 0, profile.BankSelector + index, 1),
                configuredBank, index == 0 && profile.StopKeepsBank, index == 0 ? "stop" : "select-music");
        }

        return new GbcThps12AudioCatalog(snapshot, profile, banks, selections);
    }

    /// <summary>
    ///     Resolve a source music index without clamping. THPS2's stop selection must
    ///     retain an explicitly supplied current bank, even though both stop records match.
    /// </summary>
    public Descriptor ResolveMusic(int index, int? currentBank = null)
    {
        if ((uint)index >= MusicSlotCount)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        var selection = MusicSelections[index];
        if (currentBank.HasValue)
        {
            GetBank(currentBank.Value);
        }

        var bank = selection.PreserveCurrentBank
            ? currentBank ?? throw new InvalidDataException("THPS2 stop selection requires the current audio bank")
            : selection.ConfiguredBank;
        return GetBank(bank).Music[index];
    }

    public Descriptor GetMusicDescriptor(int bank, int index)
    {
        return (uint)index < MusicSlotCount
            ? GetBank(bank).Music[index]
            : throw new ArgumentOutOfRangeException(nameof(index));
    }

    public Descriptor GetEffectDescriptor(int bank, int index)
    {
        return (uint)index < EffectSlotCount
            ? GetBank(bank).Effects[index]
            : throw new ArgumentOutOfRangeException(nameof(index));
    }

    public byte[] ReadAudioBank(int bank)
    {
        return Copy(GetBank(bank).Source);
    }

    public byte[] ReadMusicPointerTable(int bank)
    {
        return Copy(GetBank(bank).MusicTableSource);
    }

    public byte[] ReadEffectPointerTable(int bank)
    {
        return Copy(GetBank(bank).EffectTableSource);
    }

    public byte[] ReadMusicDescriptor(int bank, int index)
    {
        return Copy(GetMusicDescriptor(bank, index).Source);
    }

    public byte[] ReadEffectDescriptor(int bank, int index)
    {
        return Copy(GetEffectDescriptor(bank, index).Source);
    }

    public byte[] ReadBankSelectionTable()
    {
        return Copy(BankSelectionTableSource);
    }

    public byte[] ReadUninterpretedBankSelectionTail()
    {
        return Copy(UninterpretedBankSelectionTail);
    }

    public byte[] ReadEffectPriorityTable()
    {
        return Copy(EffectPriorityTableSource);
    }

    public byte[] ReadSelectorRoutine()
    {
        return Copy(SelectorRoutineSource);
    }

    public byte[] ReadEffectRequestRoutine()
    {
        return Copy(EffectRequestRoutineSource);
    }

    private AudioBank GetBank(int bank)
    {
        if (bank == 1)
        {
            return Banks[0];
        }

        return bank == _profile.AlternateBank
            ? Banks[1]
            : throw new ArgumentOutOfRangeException(nameof(bank));
    }

    private byte[] Copy(SourceRange source)
    {
        return _rom.AsSpan(source.RomOffset, source.Bytes).ToArray();
    }

    private static Profile? FindProfile(int bytes, string hash)
    {
        if (bytes == Thps.RomBytes && hash == Thps.Sha256)
        {
            return Thps;
        }

        return bytes == Thps2.RomBytes && hash == Thps2.Sha256 ? Thps2 : null;
    }

    private static Descriptor[] ReadDescriptors(byte[] rom, int bank, int table, int count, CancellationToken token)
    {
        var result = new Descriptor[count];
        for (var index = 0; index < count; index++)
        {
            token.ThrowIfCancellationRequested();
            var entry = CreateSourceRange(rom, bank, table + index * 2, 2);
            var address = BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(entry.RomOffset, 2));
            var source = CreateSourceRange(rom, bank, address, 9);
            var channels = new Channel[4];
            for (var channel = 0; channel < channels.Length; channel++)
            {
                var pointerSource = CreateSourceRange(rom, bank, address + 1 + channel * 2, 2);
                var word = BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(pointerSource.RomOffset, 2));
                var operation = word switch
                {
                    _ when word >> 8 == 0xFF => ChannelOperation.KeepExisting,
                    0 => ChannelOperation.Stop,
                    _ => ChannelOperation.StartSequence
                };
                int? sequenceOffset = operation == ChannelOperation.StartSequence
                    ? Offset(bank, word, 1, rom.Length)
                    : null;
                channels[channel] = new Channel(channel, pointerSource, word, operation, bank,
                    sequenceOffset.HasValue ? word : null, sequenceOffset,
                    sequenceOffset.HasValue ? SequenceExtentStatus : "No sequence read for this channel operation");
            }

            result[index] = new Descriptor(index, entry, source, rom[source.RomOffset], Array.AsReadOnly(channels));
        }

        return result;
    }

    private static SourceRange CreateSourceRange(byte[] rom, int bank, int address, int bytes)
    {
        var offset = Offset(bank, address, bytes, rom.Length);
        return new SourceRange(bank, address, offset, bytes, Hash(rom.AsSpan(offset, bytes)));
    }

    private static int Offset(int bank, int address, int bytes, int romBytes)
    {
        var start = bank == 0 ? 0 : 0x4000;
        var end = bank == 0 ? 0x4000 : 0x8000;
        if (bank < 0 || bank >= romBytes / AudioBankBytes || address < start || address >= end
            || bytes < 0 || bytes > end - address)
        {
            throw new InvalidDataException("Audio source range leaves its explicitly selected ROM bank");
        }

        return bank * AudioBankBytes + address - start;
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }

    public sealed record SourceRange(int Bank, int Address, int RomOffset, int Bytes, string Sha256);

    public sealed record Channel(
        int Index,
        SourceRange PointerSource,
        ushort RawWord,
        ChannelOperation Operation,
        int Bank,
        int? SequenceAddress,
        int? SequenceRomOffset,
        string ExtentStatus);

    public sealed record Descriptor(
        int Index,
        SourceRange TableEntrySource,
        SourceRange Source,
        byte RateByte,
        IReadOnlyList<Channel> Channels);

    public sealed record AudioBank(
        int Bank,
        SourceRange Source,
        SourceRange DriverAndLookupPrefix,
        SourceRange MusicTableSource,
        SourceRange EffectTableSource,
        SourceRange SharedEffectRegion,
        IReadOnlyList<Descriptor> Music,
        IReadOnlyList<Descriptor> Effects);

    public sealed record MusicSelection(
        int Index,
        SourceRange BankSelectorSource,
        byte ConfiguredBank,
        bool PreserveCurrentBank,
        string Operation);

    private sealed record Profile(
        string Id,
        string Name,
        string Sha256,
        int RomBytes,
        int AlternateBank,
        int MusicTable,
        int EffectTable,
        int EffectCount,
        int FirstMusicDescriptor,
        int BankSelector,
        int BankSelectorEnd,
        int SelectorRoutine,
        int SelectedBankAddress,
        int AudioStateAddress,
        bool StopKeepsBank);
}
