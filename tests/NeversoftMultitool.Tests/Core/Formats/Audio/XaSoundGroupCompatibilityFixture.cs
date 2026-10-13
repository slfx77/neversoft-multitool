using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Supplies the same bounded input corpus to the predecessor probe and direct kernel tests.</summary>
internal static class XaSoundGroupCompatibilityFixture
{
    internal const int GroupCount = 64;
    internal const int GroupSize = 128;
    internal const int InputOffset = 7;
    internal const int SamplesPerGroup = 224;
    internal const int PrefixLength = 6;

    /// <summary>Creates all filter/range pairs per unit, with every signed nibble and nonzero surrounding bytes.</summary>
    /// <returns>The complete encoded corpus, including the nonzero prefix and suffix.</returns>
    internal static byte[] CreateInput()
    {
        var data = new byte[InputOffset + GroupCount * GroupSize + 9];
        data.AsSpan().Fill(0xa5);
        for (var group = 0; group < GroupCount; group++)
        {
            var offset = InputOffset + group * GroupSize;
            for (var unit = 0; unit < 8; unit++)
            {
                var filter = (group / 16 + unit) % 4;
                var range = (group + 3 * unit) % 16;
                var parameter = (byte)((filter << 4) | range);
                var parameterOffset = unit < 4 ? unit : unit + 4;
                data[offset + parameterOffset] = parameter;
                data[offset + parameterOffset + 4] = parameter;
            }
            for (var sample = 0; sample < 28; sample++)
            {
                for (var pair = 0; pair < 4; pair++)
                {
                    var low = (sample + pair * 3 + group) & 15;
                    var high = (sample * 3 + pair * 5 + group + 8) & 15;
                    data[offset + 16 + sample * 4 + pair] = (byte)(low | (high << 4));
                }
            }
        }
        return data;
    }

    /// <summary>Restores asymmetric fractional predictor history, including values beyond PCM saturation.</summary>
    /// <param name="history">The caller-owned one- or two-channel matrix with two predictor values per channel.</param>
    internal static void ResetHistory(double[,] history)
    {
        history[0, 0] = 45_000.25;
        history[0, 1] = -41_000.75;
        if (history.GetLength(0) == 2)
        {
            history[1, 0] = -39_000.5;
            history[1, 1] = 51_000.125;
        }
    }

    /// <summary>Hashes exact little-endian PCM and each group's resulting double-history bits outside measurement.</summary>
    /// <param name="decode">The actual predecessor or candidate kernel.</param>
    /// <param name="data">The complete corpus returned by <see cref="CreateInput"/>.</param>
    /// <param name="stereo">Whether to retain separate left and right predictor histories.</param>
    /// <returns>The PCM hash, per-group history hash, and appended output count including the fixed prefix.</returns>
    internal static (string PcmHash, string HistoryHash, int SampleCount) Capture(
        XaSoundGroupDecode decode, byte[] data, bool stereo)
    {
        var history = new double[stereo ? 2 : 1, 2];
        ResetHistory(history);
        var output = new List<short>(PrefixLength + GroupCount * SamplesPerGroup)
        {
            1234, -2345, short.MinValue, short.MaxValue, 0, 17
        };
        var historyBytes = new byte[GroupCount * history.Length * sizeof(double)];
        var historyOffset = 0;
        for (var group = 0; group < GroupCount; group++)
        {
            decode(data, InputOffset + group * GroupSize, history, stereo, output);
            for (var channel = 0; channel < history.GetLength(0); channel++)
            {
                for (var previous = 0; previous < 2; previous++)
                {
                    BinaryPrimitives.WriteInt64LittleEndian(historyBytes.AsSpan(historyOffset),
                        BitConverter.DoubleToInt64Bits(history[channel, previous]));
                    historyOffset += sizeof(double);
                }
            }
        }
        var pcmBytes = new byte[output.Count * sizeof(short)];
        for (var index = 0; index < output.Count; index++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(pcmBytes.AsSpan(index * sizeof(short)), output[index]);
        }
        return (Convert.ToHexString(SHA256.HashData(pcmBytes)),
            Convert.ToHexString(SHA256.HashData(historyBytes)), output.Count);
    }

    /// <summary>Runs complete corpora with caller-owned scratch and no fixture allocations inside the measured loop.</summary>
    /// <param name="decode">The actual predecessor or candidate kernel.</param>
    /// <param name="data">The complete corpus returned by <see cref="CreateInput"/>.</param>
    /// <param name="history">The reusable predictor matrix, reset at the beginning of each corpus.</param>
    /// <param name="stereo">Whether to retain separate left and right predictor histories.</param>
    /// <param name="output">The reusable list with capacity for one group's samples, cleared before each call.</param>
    /// <param name="repetitions">The number of complete corpus passes.</param>
    internal static void Run(XaSoundGroupDecode decode, byte[] data, double[,] history, bool stereo,
        List<short> output, int repetitions)
    {
        for (var repetition = 0; repetition < repetitions; repetition++)
        {
            ResetHistory(history);
            for (var group = 0; group < GroupCount; group++)
            {
                output.Clear();
                decode(data, InputOffset + group * GroupSize, history, stereo, output);
            }
        }
    }
}
