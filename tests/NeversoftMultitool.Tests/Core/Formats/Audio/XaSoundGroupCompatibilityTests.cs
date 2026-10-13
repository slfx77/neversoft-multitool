using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Preserves predecessor XA PCM and predictor bits while requiring reusable-buffer decoding.</summary>
public sealed class XaSoundGroupCompatibilityTests
{
    /// <summary>Checks append order, clipping and carried fractional history across every filter/range combination.</summary>
    /// <param name="stereo">Whether to retain separate left and right predictor histories.</param>
    /// <param name="pcmHash">The predecessor's SHA-256 of the prefixed little-endian PCM output.</param>
    /// <param name="historyHash">The predecessor's SHA-256 of every group's resulting predictor bits.</param>
    /// <remarks>Goldens were captured before the scratch-buffer change from the actual net10.0 DLL whose SHA-256 is
    /// 495F151DB1AB3C825AF414DA772F57D03B2BD6E8B0AD9288A971D6354BBF7B26. The canonical Shared receipt is
    /// TestOutput/xa-kernel-allocation-20261013/predecessor.json. No alternate decoding arithmetic supplies expected values.</remarks>
    [Theory]
    [InlineData(false, "AA3D8DD7DCDF992FD74BE7D5D7A1AFB766EC875FFF26D96194A577FF597920E6",
        "C9A949E206B5F0B7FFEFDC8E0DAE6A86D7F448FFCD6093DC8AAD1A1E4DBF4713")]
    [InlineData(true, "E1B0DC31DBAB3F7E2B8C993EEB3EB42C426CB4B4B71237197DD831387B75583B",
        "3A819D5DFED836EFD3C5DC74169E97B3E1A889626E42FA0722C7F2A99C419463")]
    public void PcmAndEveryGroupHistoryMatchPredecessor(bool stereo, string pcmHash, string historyHash)
    {
        var input = XaSoundGroupCompatibilityFixture.CreateInput();
        var originalInput = input.ToArray();

        var actual = XaSoundGroupCompatibilityFixture.Capture(XaDecoder.DecodeSoundGroup, input, stereo);

        Assert.Equal(XaSoundGroupCompatibilityFixture.PrefixLength
            + XaSoundGroupCompatibilityFixture.GroupCount * XaSoundGroupCompatibilityFixture.SamplesPerGroup,
            actual.SampleCount);
        Assert.Equal(pcmHash, actual.PcmHash);
        Assert.Equal(historyHash, actual.HistoryHash);
        Assert.Equal(originalInput, input);
    }

    /// <summary>Measures only warmed kernel work with preallocated caller state; no per-group scratch may enter the heap.</summary>
    /// <param name="stereo">Whether to measure stereo interleaving or mono output.</param>
    /// <returns>The bounded wait for an isolated measurement thread and its exact allocation assertion.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReusedOutputAndHistoryRequireNoManagedScratchAllocations(bool stereo)
    {
        var completion = new TaskCompletionSource<(long AllocatedBytes, int SampleCount)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                completion.SetResult(MeasureGroupAllocations(stereo));
            }
            catch (Exception error)
            {
                completion.SetException(error);
            }
        }) { IsBackground = true };

        // Keep the runner's execution context and its callbacks off the measured thread.
        // Task completion and assertions happen only after the allocation bracket closes.
        worker.UnsafeStart();
        var (allocatedBytes, sampleCount) = await completion.Task.WaitAsync(
            TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(0L, allocatedBytes);
        Assert.Equal(XaSoundGroupCompatibilityFixture.SamplesPerGroup, sampleCount);
    }

    /// <summary>Measures the unchanged corpus loop on a dedicated thread after allocating and warming all caller state.</summary>
    /// <param name="stereo">Whether to measure stereo interleaving or mono output.</param>
    /// <returns>The exact measured allocation and the last group's output sample count.</returns>
    private static (long AllocatedBytes, int SampleCount) MeasureGroupAllocations(bool stereo)
    {
        var input = XaSoundGroupCompatibilityFixture.CreateInput();
        var history = new double[stereo ? 2 : 1, 2];
        var output = new List<short>(XaSoundGroupCompatibilityFixture.SamplesPerGroup);
        XaSoundGroupDecode decode = XaDecoder.DecodeSoundGroup;
        XaSoundGroupCompatibilityFixture.Run(decode, input, history, stereo, output, repetitions: 16);

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        XaSoundGroupCompatibilityFixture.Run(decode, input, history, stereo, output, repetitions: 64);
        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        return (allocatedBytes, output.Count);
    }
}
