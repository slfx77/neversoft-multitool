namespace NeversoftMultitool.Core.Formats.Gbc;

public sealed partial class GbcThps2SpriteArtService
{
    private string Service(Work work)
    {
        var native = work.State.Control;
        if ((native[40] & 1) == 0)
        {
            if ((native[40] & 2) == 0)
            {
                return "idle";
            }

            Decode(work);
            if (native[43] != 0)
            {
                return "decoding";
            }
        }

        if ((native[Q(0xC03A)] | native[Q(0xC056)] | native[Q(0xC02F)]) != 0)
        {
            return "queueBlocked";
        }

        native[40] &= 0xFE;
        native[60] = native[41];
        var binding = Resolve(work.State, native[41], native[42]);
        var record = binding.Asset.Record;
        // Completed compressed work reads the root pointer and only the
        // descriptor's first byte before selecting the existing WRAM output.
        work.Read(record.IsCompressed && (native[40] & 2) != 0 ? 3 : 6);
        work.Bank(7);
        Ownership owner;
        if (record.IsCompressed)
        {
            if ((native[40] & 2) == 0)
            {
                var header = binding.Asset.Header;
                work.Read(4);
                native[55] = record.Bank;
                Put(native, 49, 512);
                work.Bank(record.Bank);
                Put(native, 51, Word(header, 2));
                Put(native, 53, checked(record.Address + Word(header, 0)));
                native[44] = 1;
                native[43] = 1;
                work.State.OutputOwner = Known(binding);
                Decode(work);
                native[40] |= 2;
                return "decoding";
            }

            new byte[] { 0x80, 0, 2, 0, 0x80, 0, 0xD0 }.CopyTo(native, Q(0xC033));
            native[40] &= 0xFD;
            owner = work.State.OutputOwner;
        }
        else
        {
            if (record.TileCount != 32 || binding.Asset.Stored.Length != 512)
            {
                throw new InvalidDataException("Only registered512-byte skater art packets are supported");
            }

            native[Q(0xC033)] = record.Bank;
            Put(native, Q(0xC034), 512);
            Put(native, Q(0xC036), 0x8000);
            Put(native, Q(0xC038), record.Address);
            owner = Known(binding);
        }

        // Original2502 has already gated C03A to zero.0762 therefore chooses
        // the first queue header and physical descriptor slot zero.
        native[Q(0xC03A)] = 1;
        native[Q(0xC03B)] = 0;
        native[Q(0xC03C)] = 0;
        native.AsSpan(Q(0xC033), 7).CopyTo(native.AsSpan(Q(0xC040), 7));
        work.State.Queued[0] = owner;
        native[40] = 0;
        native[43] = 0;
        var kind = native[42] < 3 ? native[42] + 2 : native[39] + 5;
        native[0] = (byte)((native[0] & 0xC0) | kind);
        native[4] = native[60];
        return "queued";
    }

    private Asset DecoderAsset(byte[] native)
    {
        var cursor = Word(native, 53);
        Asset? selected = null;
        foreach (var candidate in _compressed)
        {
            var source = candidate.Record.StoredSource;
            if (source.Bank != native[55] || cursor < source.Address || cursor >= source.Address + source.Bytes ||
                candidate.Record.DeclaredStoredBytes != Word(native, 51))
            {
                continue;
            }

            if (selected is not null && selected.Record.StoredSource != source)
            {
                throw new InvalidDataException("Restored THPS2 decoder source is ambiguous");
            }

            selected = candidate;
        }

        return selected ??
               throw new InvalidDataException("Restored THPS2 decoder cursor is outside registered compressed art");
    }

    private void Decode(Work work)
    {
        var native = work.State.Control;
        if (native[43] == 0)
        {
            return;
        }

        if (native[43] > 3 || native[44] != 1)
        {
            throw new InvalidDataException("THPS2 art service supports original decoder phases1..3 in mode1");
        }

        var asset = DecoderAsset(native);
        if (native[43] == 1)
        {
            native[47] = 0;
            native[43] = 2;
        }

        if (native[43] == 2)
        {
            if (Word(native, 49) != 512)
            {
                throw new InvalidDataException("THPS2 art decoder requires a512-byte initial output length");
            }

            work.Emit(0x32EB, 0xFF70, 2);
            Array.Clear(work.State.History, 0, 512); // Retain the other1536 history bytes.
            work.Emit(0x32FB, 0xFF70, 1);
            Put(native, 58, 0x07EE);
            Put(native, 45, 0);
            native[50] = unchecked((byte)(native[50] + 0xD0));
            Put(native, 56, 0xD000);
            native[43] = 3;
        }

        if (Word(native, 49) != 0xD200 || Word(native, 56) is < 0xD000 or >= 0xD200 || Word(native, 58) >= 2048)
        {
            throw new InvalidDataException("Restored THPS2 art decoder has unsupported output/history pointers");
        }

        work.Emit(0x332E, 0xFF70, 2);
        work.Bank(native[55]);
        var cursor = (int)Word(native, 53);
        var flags = (int)Word(native, 45);
        native[112] = 0;
        while (native[112] < 88)
        {
            work.Check();
            flags >>= 1;
            if ((flags & 0x100) == 0)
            {
                flags = 0xFF00 | ReadToken();
            }

            if ((flags & 1) != 0)
            {
                var value = ReadToken();
                WriteDecoded(value);
            }
            else
            {
                var low = ReadToken();
                var high = ReadToken();
                var position = low | ((high & 0xF0) << 4);
                var length = (high & 15) + 3;
                for (var index = 0; index < length; index++)
                {
                    native[110] = (byte)index;
                    var value = work.State.History[(position + index) & 0x7FF];
                    native[111] = value;
                    WriteDecoded(value);
                }
            }

            if (Word(native, 56) >= 0xD200)
            {
                work.Emit(0x3401, 0xFF70, 1);
                native[43] = 0;
                // Original completion deliberately retains the previous
                // yielded token cursor/flags rather than these local values.
                return;
            }
        }

        Put(native, 53, cursor);
        Put(native, 45, flags);
        work.Emit(0x335F, 0xFF70, 1);
        return;

        byte ReadToken()
        {
            work.Read(1);
            var index = cursor - asset.Record.StoredSource.Address;
            if ((uint)index >= (uint)asset.Stored.Length)
            {
                throw new InvalidDataException("THPS2 decoder read exceeds its registered token extent");
            }

            cursor++;
            return asset.Stored[index];
        }

        void WriteDecoded(byte value)
        {
            work.DecodeByte();
            var destination = Word(native, 56);
            if (destination is < 0xD000 or >= 0xD200)
            {
                throw new InvalidDataException("THPS2 token exceeds the512-byte output boundary");
            }

            var history = Word(native, 58);
            work.State.Output[destination - 0xD000] = value;
            work.State.History[history] = value;
            Put(native, 56, destination + 1);
            Put(native, 58, (history + 1) & 0x7FF);
            native[112]++;
        }
    }

    private Packet ValidatePacket(byte marker, int count, ushort destination, ushort source, Ownership known)
    {
        if (count != 512 || destination != 0x8000)
        {
            throw new InvalidDataException("THPS2 art transfer requires512 bytes at VRAM8000");
        }

        if (marker == 0x80 && source == 0xD000)
        {
            return new Packet(marker, source, known, null);
        }

        if (marker >= 0x80 || !_raw.TryGetValue((marker, source), out var raw))
        {
            throw new InvalidDataException("THPS2 transfer does not reference registered raw art or bank2 D000");
        }

        return new Packet(marker, source, known.Aliases.Count == 0 ? raw.Owner : known, raw.Asset);
    }

    private Packet QueuedPacket(MutableState state, byte slot)
    {
        if (slot > 1)
        {
            throw new InvalidDataException("THPS2 art queue descriptor slot must be0 or1");
        }

        var native = state.Control;
        var at = Q(0xC040) + slot * 7;
        return ValidatePacket(native[at], Word(native, at + 1), Word(native, at + 3), Word(native, at + 5),
            state.Queued[slot]);
    }

    private string Prepare(Work work)
    {
        var native = work.State.Control;
        if (native[Q(0xC02F)] != 0)
        {
            throw new InvalidDataException("Foreign THPS2 priority queue work is outside the art service");
        }

        if (native[Q(0xC03A)] == 0)
        {
            if (native[Q(0xC050)] != 0 || (native[Q(0xC057)] & 3) != 0)
            {
                throw new InvalidDataException("Foreign THPS2 queue work is outside the art service");
            }

            return "idle";
        }

        if (native[Q(0xC03A)] != 1 || native[Q(0xC03B)] != 0)
        {
            throw new InvalidDataException("THPS2 preparation requires a queued art descriptor of type0");
        }

        var slot = native[Q(0xC03C)];
        var packet = QueuedPacket(work.State, slot);
        if (native[Q(0xC03D)] != 0)
        {
            if (native[Q(0xC03D)] != 1 || native[Q(0xC03E)] != 0)
            {
                throw new InvalidDataException("THPS2 secondary header is not an owned type0 art request");
            }

            _ = QueuedPacket(work.State, native[Q(0xC03F)]);
        }

        work.Bank(3);
        native[Q(0xC058)] = packet.Marker;
        native[Q(0xC059)] = 32;
        Put(native, Q(0xC05A), 0x8000);
        Put(native, Q(0xC05C), packet.Source);
        native[Q(0xC056)] |= 4;
        work.State.Prepared = packet.Owner;
        work.State.Queued[slot] = Unknown;
        if (native[Q(0xC03D)] != 0)
        {
            native[Q(0xC03D)] = 0;
            native[Q(0xC03C)] = native[Q(0xC03F)];
            native[Q(0xC03B)] = native[Q(0xC03E)];
            native[Q(0xC03A)] = 1;
        }
        else
        {
            native[Q(0xC03A)] = 0;
        }

        return "prepared";
    }

    private string Submit(Work work)
    {
        var native = work.State.Control;
        var flags = native[Q(0xC056)];
        if ((flags & 3) != 0 || (flags & 4) == 0)
        {
            throw new InvalidDataException(
                "THPS2 submission requires prepared art bit2 with no higher-priority foreign work; idle palette service is external");
        }

        var packet = ValidatePacket(native[Q(0xC058)], native[Q(0xC059)] * 16,
            Word(native, Q(0xC05A)), Word(native, Q(0xC05C)), work.State.Prepared);
        byte[] payload;
        ushort dmaPc;
        if (packet.Marker == 0x80)
        {
            work.Emit(0x0535, 0xFF70, 2);
            work.Emit(0x053B, 0xFF54, 0);
            work.Emit(0x053E, 0xFF53, 0);
            work.Emit(0x0542, 0xFF52, 0);
            work.Emit(0x0546, 0xFF51, 0xD0);
            dmaPc = 0x054A;
            payload = work.State.Output;
        }
        else
        {
            work.Read(512);
            native[109] = packet.Marker;
            work.Bank(packet.Marker, false); // Original direct mapper write leaves C021 unchanged.
            native[110] = 31;
            work.Emit(0x0504, 0xFF54, 0);
            work.Emit(0x0509, 0xFF53, 0);
            work.Emit(0x050C, 0xFF52, (byte)packet.Source);
            work.Emit(0x050F, 0xFF51, (byte)(packet.Source >> 8));
            dmaPc = 0x0527;
            payload = packet.RawAsset!.Stored;
        }

        work.Emit(dmaPc, 0xFF55, 31);
        work.Transfers.Add(new Transfer(dmaPc, packet.Source, native[113], native[114], native[115], payload,
            packet.Owner));
        if (packet.Marker == 0x80)
        {
            work.Emit(0x054E, 0xFF70, 1);
        }

        native[Q(0xC056)] = (byte)(flags & ~4);
        work.State.Submitted = packet.Owner;
        return "submitted";
    }

    private sealed record Packet(byte Marker, ushort Source, Ownership Owner, Asset? RawAsset);
}
