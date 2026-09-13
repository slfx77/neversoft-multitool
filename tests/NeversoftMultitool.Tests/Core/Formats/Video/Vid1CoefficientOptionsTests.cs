using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks option-dependent coefficient values and consumed bits against short, independently specified bit patterns.</summary>
public sealed class Vid1CoefficientOptionsTests
{
    /// <summary>Checks the initial below-eight lookup uses the explicit policy in every intra and residual bundle path.</summary>
    /// <param name="inter">Whether to decode residual tokens.</param><param name="bundleB">Whether to use bundle B.</param>
    /// <param name="lowPeek">Whether to use the secondary tail.</param><param name="coefficient">The changed coefficient, or minus one for none.</param>
    /// <param name="level">The expected coefficient value.</param><param name="position">The expected bit position when bounded EOF occurs.</param>
    [Theory]
    [InlineData(false, false, false, -1, 0, 8)]
    [InlineData(false, false, true, 0, 19, 9)]
    [InlineData(false, true, false, -1, 0, 8)]
    [InlineData(false, true, true, 0, 11, 9)]
    [InlineData(true, false, false, -1, 0, 8)]
    [InlineData(true, false, true, 1, 3, 9)]
    [InlineData(true, true, false, -1, 0, 8)]
    [InlineData(true, true, true, 0, 11, 9)]
    public void InitialLowPeekUsesExplicitPolicy(bool inter, bool bundleB, bool lowPeek, int coefficient, int level, int position)
    {
        var reader = new Vid1BitReader([0, 0]);
        var output = new short[64];
        var options = Vid1PosterOptionsFixture.Options(lowPeek: lowPeek, bundleB: bundleB);

        Assert.Throws<EndOfStreamException>(() => Decode(reader, inter, bundleB, output, options));

        Assert.Equal(position, reader.BitPosition);
        AssertCoefficients(output, coefficient, level);
    }

    /// <summary>Checks the second lookup of a run-correction escape retains the explicit low-peek policy.</summary>
    /// <param name="inter">Whether to decode residual tokens.</param><param name="bundleB">Whether to use bundle B.</param>
    /// <param name="lowPeek">Whether the escaped lookup uses the secondary tail.</param><param name="coefficient">The changed coefficient, or minus one.</param>
    /// <param name="level">The expected coefficient value.</param><param name="position">The consumed bits.</param>
    /// <param name="endsAtEof">Whether the short stream ends before a terminating token.</param>
    /// <remarks>The 0000011|10 prefix selects an escape with run correction. Its next twelve bits are zero.
    /// The sentinel residual path reports a terminating out-of-range run; that existing behavior writes no coefficient.</remarks>
    [Theory]
    [InlineData(false, false, false, 28, 255, 17, true)]
    [InlineData(false, false, true, 1, 19, 18, true)]
    [InlineData(false, true, false, 28, 255, 17, true)]
    [InlineData(false, true, true, 1, 11, 18, true)]
    [InlineData(true, false, false, -1, 0, 17, false)]
    [InlineData(true, false, true, 8, 3, 18, true)]
    [InlineData(true, true, false, -1, 0, 17, false)]
    [InlineData(true, true, true, 1, 11, 18, true)]
    public void EscapedLowPeekUsesExplicitPolicy(bool inter, bool bundleB, bool lowPeek, int coefficient, int level,
        int position, bool endsAtEof)
    {
        var reader = new Vid1BitReader([0x07, 0, 0]);
        var output = new short[64];
        var options = Vid1PosterOptionsFixture.Options(lowPeek: lowPeek, bundleB: bundleB);

        if (endsAtEof)
            Assert.Throws<EndOfStreamException>(() => Decode(reader, inter, bundleB, output, options));
        else
            Decode(reader, inter, bundleB, output, options);

        Assert.Equal(position, reader.BitPosition);
        AssertCoefficients(output, coefficient, level);
    }

    /// <summary>Checks a complete fixed-width escape terminates with the same signed coefficient across all four token paths.</summary>
    /// <param name="inter">Whether to decode residual tokens.</param><param name="bundleB">Whether to use bundle B.</param>
    /// <remarks>The bits encode escape 0000011, mode 11, last one, run zero, marker one, level five, marker one.</remarks>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void CompleteEscapePreservesCoefficientAndBitCount(bool inter, bool bundleB)
    {
        var reader = new Vid1BitReader([0x07, 0xC0, 0x80, 0x2C]);
        var output = new short[64];
        var options = Vid1PosterOptionsFixture.Options(lowPeek: true, bundleB: bundleB);

        Decode(reader, inter, bundleB, output, options);

        Assert.Equal(30, reader.BitPosition);
        AssertCoefficients(output, 0, 5);
    }

    /// <summary>Checks the same residual input distinguishes captured A and B bundle selection without environment mutation.</summary>
    /// <param name="bundleB">The selected residual bundle.</param><param name="coefficient">The changed coefficient, or minus one.</param>
    /// <param name="position">The expected consumed bit count.</param>
    [Theory]
    [InlineData(false, 8, 8)]
    [InlineData(true, -1, 24)]
    public void ResidualBundleChangesCoefficientsAndConsumption(bool bundleB, int coefficient, int position)
    {
        var reader = new Vid1BitReader([0x20, 0, 0, 0]);
        var output = new short[64];
        var options = Vid1PosterOptionsFixture.Options(bundleB: bundleB);

        Decode(reader, true, bundleB, output, options);

        Assert.Equal(position, reader.BitPosition);
        AssertCoefficients(output, coefficient, 1);
    }

    /// <summary>Invokes the actual coefficient entry point with an identity scan so expected runs remain directly readable.</summary>
    /// <param name="reader">The bounded bit input.</param><param name="inter">Whether to decode residuals.</param>
    /// <param name="bundleB">The intra bundle choice.</param><param name="output">The zero-initialized coefficient block.</param>
    /// <param name="options">The fixed residual-bundle and low-peek options.</param>
    private static void Decode(Vid1BitReader reader, bool inter, bool bundleB, short[] output, Vid1DecoderOptions options)
    {
        var scan = Enumerable.Range(0, 64).Select(index => (byte)index).ToArray();
        if (inter)
            Vid1CoefficientDecoder.DecodeInterBlock(reader, scan, output, options);
        else
            Vid1CoefficientDecoder.DecodeBlock(reader, bundleB, scan, output, options: options);
    }

    /// <summary>Checks all 64 coefficients, including zeros that must remain untouched on truncated input.</summary>
    /// <param name="output">The decoded coefficient block.</param><param name="coefficient">The one expected nonzero position, or minus one.</param>
    /// <param name="level">The expected nonzero value.</param>
    private static void AssertCoefficients(short[] output, int coefficient, int level)
    {
        for (var index = 0; index < 64; index++)
            Assert.Equal(index == coefficient ? (short)level : (short)0, output[index]);
    }
}
