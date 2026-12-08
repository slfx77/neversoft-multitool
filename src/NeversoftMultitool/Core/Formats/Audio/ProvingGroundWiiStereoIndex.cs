// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace NeversoftMultitool.Core.Formats.Audio;

internal readonly record struct ProvingGroundWiiStereoChannel(uint Checksum, long Offset, int Length);

internal readonly record struct ProvingGroundWiiStereoPair(
    ProvingGroundWiiStereoChannel Master,
    ProvingGroundWiiStereoChannel Slave);

/// <summary>Resolves the stereo cues that the retail Proving Ground Wii runtime opens from streamsn.wad.</summary>
internal sealed class ProvingGroundWiiStereoIndex
{
    private const int WordSize = sizeof(uint);
    private const int RecordSize = 3 * WordSize;
    private const uint MasterFlag = 1;
    private const uint SlaveFlag = 3;

    private readonly SortedDictionary<uint, ProvingGroundWiiStereoPair> _pairs;

    private ProvingGroundWiiStereoIndex(SortedDictionary<uint, ProvingGroundWiiStereoPair> pairs) => _pairs = pairs;

    internal int Count => _pairs.Count;

    internal bool TryGetPair(uint cueChecksum, out ProvingGroundWiiStereoPair pair) =>
        _pairs.TryGetValue(cueChecksum, out pair);

    internal IEnumerable<ProvingGroundWiiStereoPair> EnumeratePairs() => _pairs.Values;

    internal static bool TryRead(ReadOnlySpan<byte> hdp, ReadOnlySpan<byte> hds, long wadLength,
        [NotNullWhen(true)] out ProvingGroundWiiStereoIndex? index)
    {
        index = null;
        if (hds.IsEmpty || hds.Length % (2 * WordSize) != 0 || !TryReadHdp(hdp, wadLength, out var entries))
        {
            return false;
        }

        var masters = new Dictionary<uint, ProvingGroundWiiStereoChannel>();
        var slaves = new Dictionary<uint, ProvingGroundWiiStereoChannel>();
        foreach (var entry in entries)
        {
            if (entry.Flags == MasterFlag && !masters.TryAdd(entry.Channel.Checksum, entry.Channel) ||
                entry.Flags == SlaveFlag && !slaves.TryAdd(entry.Channel.Checksum, entry.Channel))
            {
                return false;
            }
        }

        var count = hds.Length / (2 * WordSize);
        if (count != masters.Count || count != slaves.Count)
        {
            return false;
        }

        // LoadHed (8032FBAC) reads two arrays. FindSlaveChecksum (8032F960) searches the first
        // by master checksum and uses the same index in the second, which is not sorted.
        var pairs = new SortedDictionary<uint, ProvingGroundWiiStereoPair>();
        uint previousMaster = 0;
        for (var i = 0; i < count; i++)
        {
            var masterKey = ReadWord(hds, i * WordSize);
            var slaveKey = ReadWord(hds, (count + i) * WordSize);
            if (masterKey <= previousMaster || slaveKey == 0 || masters.ContainsKey(slaveKey) ||
                !masters.TryGetValue(masterKey, out var master) || !slaves.Remove(slaveKey, out var slave) ||
                master.Offset < slave.Offset + slave.Length && slave.Offset < master.Offset + master.Length)
            {
                return false;
            }

            // Some retail masters share their checksum with a mono entry. The game tests the
            // flags of its midpoint binary-search hit before opening the stereo pair.
            var selectedMaster = FindRuntimeEntry(entries, masterKey);
            if (FindRuntimeEntry(entries, slaveKey).Flags != SlaveFlag)
            {
                return false;
            }
            if (selectedMaster.Flags == MasterFlag)
            {
                pairs.Add(masterKey, new ProvingGroundWiiStereoPair(master, slave));
            }

            previousMaster = masterKey;
        }

        index = new ProvingGroundWiiStereoIndex(pairs);
        return true;
    }

    private static bool TryReadHdp(ReadOnlySpan<byte> data, long wadLength,
        [NotNullWhen(true)] out HdpEntry[]? entries)
    {
        entries = null;
        if (data.Length < 2 * WordSize || wadLength <= 0)
        {
            return false;
        }

        var count = ReadWord(data, 0);
        var recordsOffset = ReadWord(data, WordSize);
        if (count == 0 || recordsOffset < 2 * WordSize || recordsOffset % WordSize != 0 ||
            recordsOffset + (long)count * RecordSize != data.Length)
        {
            return false;
        }

        var parsedEntries = new HdpEntry[(int)count];
        var offset = (int)recordsOffset;
        uint previousChecksum = 0;
        for (var i = 0; i < parsedEntries.Length; i++, offset += RecordSize)
        {
            var byteOffset = ReadWord(data, offset);
            var flaggedSize = ReadWord(data, offset + WordSize);
            var checksum = ReadWord(data, offset + 2 * WordSize);
            var flags = flaggedSize >> 24;
            var length = (int)(flaggedSize & 0x00FF_FFFF);
            if (checksum < previousChecksum || flags is not (0 or MasterFlag or SlaveFlag) ||
                length == 0 || (long)byteOffset + length > wadLength)
            {
                return false;
            }

            parsedEntries[i] = new HdpEntry(new ProvingGroundWiiStereoChannel(checksum, byteOffset, length), flags);
            previousChecksum = checksum;
        }

        entries = parsedEntries;
        return true;
    }

    private static HdpEntry FindRuntimeEntry(HdpEntry[] entries, uint checksum)
    {
        var lower = 0;
        var upper = entries.Length - 1;
        while (lower <= upper)
        {
            var middle = lower + (upper - lower) / 2;
            var entry = entries[middle];
            if (entry.Channel.Checksum == checksum)
            {
                return entry;
            }
            if (entry.Channel.Checksum < checksum)
            {
                lower = middle + 1;
            }
            else
            {
                upper = middle - 1;
            }
        }

        return default;
    }

    private static uint ReadWord(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

    private readonly record struct HdpEntry(ProvingGroundWiiStereoChannel Channel, uint Flags);
}
