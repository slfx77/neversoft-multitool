namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Retains one stereo detector channel's SPU predictors and complete absolute-amplitude envelope windows.</summary>
internal struct SpuStereoDetectionChannel
{
    private int _previous1;
    private int _previous2;
    private int _samplesInWindow;
    private long _absoluteSum;
    private bool _ended;

    /// <summary>Gets the number of complete envelope values written in original channel sample order.</summary>
    internal int CompletedWindows { get; private set; }

    /// <summary>Decodes one complete block and appends only complete envelope windows, including the first end block.</summary>
    /// <param name="block">The original sixteen encoded bytes; data after a previous end marker is ignored.</param>
    /// <param name="samples">The caller's reusable scratch span containing at least twenty-eight sample slots.</param>
    /// <param name="envelope">The caller's array sized for all complete windows in this channel's admitted prefix.</param>
    /// <param name="windowSize">The detector's original positive1024-sample envelope window.</param>
    /// <remarks>The caller supplies complete blocks and sufficient envelope capacity. Integer sums use the same
    /// signed-sample absolute values and division as the retained byte-array detector; a final partial window is ignored.</remarks>
    internal void Append(ReadOnlySpan<byte> block, Span<short> samples, Span<double> envelope, int windowSize)
    {
        if (_ended)
        {
            return;
        }
        SpuAdpcm.DecodeBlock(block, ref _previous1, ref _previous2, samples);
        for (var index = 0; index < SpuAdpcm.SamplesPerBlock; index++)
        {
            _absoluteSum += Math.Abs((int)samples[index]);
            _samplesInWindow++;
            if (_samplesInWindow == windowSize)
            {
                envelope[CompletedWindows++] = _absoluteSum / (double)windowSize;
                _samplesInWindow = 0;
                _absoluteSum = 0;
            }
        }
        _ended = (block[1] & SpuAdpcm.FlagEnd) != 0;
    }
}
