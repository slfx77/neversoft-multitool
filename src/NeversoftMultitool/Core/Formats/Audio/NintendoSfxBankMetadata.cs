// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Reads the original sound addresses and decoder inputs stored outside a raw Nintendo SFX bank.</summary>
internal static class NintendoSfxBankMetadata
{
    internal static IReadOnlyList<NintendoSfxSample> Read(QbFile metadata, string bankName, long bankLength,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bankLength);
        var qb = new Thps3ProQb(metadata, cancellationToken);
        if (qb.RequireGlobal(bankName + "_sfx_size_ngc").Integer != bankLength)
        {
            throw qb.Bad("The declared sound-bank length differs from its original carrier.");
        }
        var samples = new List<NintendoSfxSample>();
        foreach (var row in qb.RequireGlobal(bankName + "_sfx_addresses_ngc").Elements())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var offset = row.Require("Offset").Integer;
            var size = row.Require("Size").Integer;
            var nibbles = row.Require("AdpcmNibbles").Integer;
            var sampleCount = nibbles / 16 * 14 + Math.Max(0, nibbles % 16 - 2);
            var encodedLength = ((long)sampleCount + 13) / 14 * 8;
            if (offset < 0 || size <= 0 || offset > bankLength - size || nibbles < 3 ||
                sampleCount <= 0 || encodedLength > size || (long)nibbles > size * 2L)
            {
                throw qb.Bad($"Sound {samples.Count} has a range or sample count outside its bank allocation.");
            }

            var frequency = row.Field("Freq")?.Integer;
            if (frequency is <= 0)
            {
                throw qb.Bad($"Sound {samples.Count} has an invalid authored sample rate.");
            }

            var coefficients = new ushort[16];
            for (var index = 0; index < coefficients.Length; index++)
            {
                coefficients[index] = ReadWord(row, FormattableString.Invariant($"coef{index}"));
            }
            var start = new NintendoSfxAdpcmState(ReadPredictorScale(row, "Ps"),
                ReadWord(row, "Yn1"), ReadWord(row, "Yn2"));
            var loop = new NintendoSfxAdpcmState(ReadPredictorScale(row, "Lps"),
                ReadWord(row, "Lyn1"), ReadWord(row, "Lyn2"));
            samples.Add(new(offset, size, unchecked((uint)row.Require("Checksum").Integer),
                row.Field("Vol")?.Integer, nibbles, sampleCount, (int)encodedLength, frequency,
                row.Require("LoopFlag").Boolean, ReadWord(row, "Gain"), start, loop, coefficients));
        }
        return samples;
    }

    private static ushort ReadWord(Thps3ProQb.Value row, string name)
    {
        var value = row.Require(name).Integer;
        if (value is < short.MinValue or > ushort.MaxValue)
        {
            throw row.Source.Bad($"'{name}' does not contain a 16-bit ADPCM word.");
        }
        return unchecked((ushort)value);
    }

    private static ushort ReadPredictorScale(Thps3ProQb.Value row, string name)
    {
        var value = row.Require(name).Integer;
        if (value is < 0 or > 0x7F)
        {
            throw row.Source.Bad($"'{name}' does not contain an ADPCM predictor and scale byte.");
        }
        return (ushort)value;
    }
}

internal readonly record struct NintendoSfxAdpcmState(ushort PredictorScale, ushort History1, ushort History2)
{
    internal void WriteTo(Span<byte> target)
    {
        BinaryPrimitives.WriteUInt16BigEndian(target, PredictorScale);
        BinaryPrimitives.WriteUInt16BigEndian(target[2..], History1);
        BinaryPrimitives.WriteUInt16BigEndian(target[4..], History2);
    }
}

internal sealed record NintendoSfxSample(int Offset, int Size, uint Checksum, int? Volume, int Nibbles,
    int SampleCount, int EncodedLength, int? Frequency, bool Loops, ushort Gain,
    NintendoSfxAdpcmState Start, NintendoSfxAdpcmState Loop, IReadOnlyList<ushort> Coefficients)
{
    /// <summary>Describes the bank range to the existing mono DSP decoder without changing the source bytes.</summary>
    internal byte[] CreateDecoderHeader(int defaultFrequency)
    {
        var rate = Frequency ?? defaultFrequency;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rate);
        var header = new byte[WiiDspAudio.HeaderSize];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)SampleCount);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)EncodedLength * 2);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), (uint)rate);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(0x0C), Loops ? (ushort)1 : (ushort)0);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0x10), 2);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0x14), (uint)Nibbles - 1);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0x18), 2);
        for (var index = 0; index < Coefficients.Count; index++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(0x1C + index * 2), Coefficients[index]);
        }
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(0x3C), Gain);
        Start.WriteTo(header.AsSpan(0x3E));
        Loop.WriteTo(header.AsSpan(0x44));
        return header;
    }
}
