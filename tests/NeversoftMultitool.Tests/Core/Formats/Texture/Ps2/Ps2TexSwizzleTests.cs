using NeversoftMultitool.Core.Formats.Texture.Ps2;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.Ps2;

public class Ps2TexSwizzleTests
{
    // Literal compatibility rows from the former application gates, indexed by dimension bit length.
    // These fixtures do not infer eligibility from Shared's hardware mapping implementation.
    private static readonly string[] FourTo32EligibilityRows =
    [
        "0000000000", "0000000000", "0000000000", "0000000000", "0000000000",
        "0000010000", "0000001000", "0000000111", "0000000111", "0000000111"
    ];

    private static readonly string[] EightTo32AndFourTo16EligibilityRows =
    [
        "0000000000", "0000000000", "0000000000", "0000111110", "0000111110",
        "0000111110", "0000111110", "0000111111", "0000000111", "0000000111"
    ];

    private static readonly byte[] EmptyOddNibbleOutput = new byte[76];

    [Theory]
    [InlineData(32, 64, true)]
    [InlineData(128, 32, true)]
    [InlineData(256, 32, true)]
    [InlineData(32, 256, false)]
    [InlineData(8, 8, false)]
    public void CanConv8to32_PreservesObservedEligibility(int width, int height, bool expected)
    {
        Assert.Equal(expected, Ps2TexSwizzle.CanConv8To32(width, height));
    }

    [Theory]
    [InlineData(128, 64)]
    [InlineData(256, 256)]
    [InlineData(128, 128)]
    [InlineData(64, 64)]
    public void UnswizzlePsmt8_PreservesByteHistogram(int width, int height)
    {
        // Create identity data where each byte is its position mod 256
        var size = width * height;
        var input = new byte[size];
        for (var i = 0; i < size; i++)
        {
            input[i] = (byte)(i % 256);
        }

        var result = Ps2TexSwizzle.UnswizzlePsmt8(input, width, height);

        // Output must be the same length
        Assert.Equal(size, result.Length);

        var expectedCounts = new int[256];
        var actualCounts = new int[256];
        foreach (var value in input)
        {
            expectedCounts[value]++;
        }
        foreach (var value in result)
        {
            actualCounts[value]++;
        }
        Assert.Equal(expectedCounts, actualCounts);
    }

    [Theory]
    [InlineData(32, 32)] // Conv4to32 path
    [InlineData(64, 64)] // Conv4to32 path
    [InlineData(128, 128)] // Conv4to32 path
    [InlineData(16, 16)] // Conv4to16 path
    [InlineData(32, 64)] // Conv4to16 path
    [InlineData(128, 32)] // Conv4to16 path
    public void UnswizzlePsmt4_ProducesCorrectLength(int width, int height)
    {
        var nibbles = width * height;
        var bytes = nibbles / 2;
        var input = new byte[bytes];
        for (var i = 0; i < bytes; i++)
        {
            input[i] = (byte)(i % 256);
        }

        var result = Ps2TexSwizzle.UnswizzlePsmt4(input, width, height);

        Assert.Equal(bytes, result.Length);
    }

    [Theory]
    [InlineData(8, 4)] // Not in either table
    [InlineData(4, 4)] // Not in either table
    public void UnswizzlePsmt4_LinearFallback_ReturnsUnchanged(int width, int height)
    {
        var bytes = width * height / 2;
        var input = new byte[bytes];
        for (var i = 0; i < bytes; i++)
        {
            input[i] = (byte)(i + 1);
        }

        var result = Ps2TexSwizzle.UnswizzlePsmt4(input, width, height);

        // Linear fallback returns a copy of the input
        Assert.Equal(input, result);
    }

    [Fact]
    public void UnswizzlePsmt8_CacheProducesSameResult()
    {
        const int width = 128, height = 64;
        var input = new byte[width * height];
        var rng = new Random(42);
        rng.NextBytes(input);

        // Call twice â€” second call should use cached mapping
        var result1 = Ps2TexSwizzle.UnswizzlePsmt8(input, width, height);
        var result2 = Ps2TexSwizzle.UnswizzlePsmt8(input, width, height);

        Assert.Equal(result1, result2);
    }

    [Fact]
    public void UnswizzlePsmt4_Conv4to32_CacheProducesSameResult()
    {
        const int width = 64, height = 64;
        var input = new byte[width * height / 2];
        var rng = new Random(42);
        rng.NextBytes(input);

        var result1 = Ps2TexSwizzle.UnswizzlePsmt4(input, width, height);
        var result2 = Ps2TexSwizzle.UnswizzlePsmt4(input, width, height);

        Assert.Equal(result1, result2);
    }

    [Fact]
    public void UnswizzlePsmt4_Conv4to16_CacheProducesSameResult()
    {
        const int width = 32, height = 64;
        var input = new byte[width * height / 2];
        var rng = new Random(42);
        rng.NextBytes(input);

        var result1 = Ps2TexSwizzle.UnswizzlePsmt4(input, width, height);
        var result2 = Ps2TexSwizzle.UnswizzlePsmt4(input, width, height);

        Assert.Equal(result1, result2);
    }

    [Fact]
    public void UnswizzlePsmt8_DifferentDimensions_ProduceDifferentResults()
    {
        // Ensure different dimensions don't interfere via cache
        var input128X64 = new byte[128 * 64];
        var input256X256 = new byte[256 * 256];
        var rng = new Random(42);
        rng.NextBytes(input128X64);
        rng.NextBytes(input256X256);

        var result1 = Ps2TexSwizzle.UnswizzlePsmt8(input128X64, 128, 64);
        var result2 = Ps2TexSwizzle.UnswizzlePsmt8(input256X256, 256, 256);

        Assert.Equal(128 * 64, result1.Length);
        Assert.Equal(256 * 256, result2.Length);
    }

    [Fact]
    public void UnswizzlePsmt8_ActuallyReordersData()
    {
        // Verify that un-swizzle actually changes byte positions (isn't identity)
        const int width = 128, height = 64;
        var input = new byte[width * height];
        for (var i = 0; i < input.Length; i++)
        {
            input[i] = (byte)(i % 251); // Use prime to avoid patterns
        }

        var result = Ps2TexSwizzle.UnswizzlePsmt8(input, width, height);

        // The result should differ from the input (the swizzle should change positions)
        var differences = 0;
        for (var i = 0; i < input.Length; i++)
        {
            if (input[i] != result[i])
            {
                differences++;
            }
        }

        Assert.True(differences > input.Length / 2,
            $"Expected significant reordering, but only {differences}/{input.Length} bytes changed");
    }

    [Fact]
    public void UnswizzlePsmt4_Conv4to32_ActuallyReordersData()
    {
        const int width = 64, height = 64;
        var bytes = width * height / 2;
        var input = new byte[bytes];
        for (var i = 0; i < bytes; i++)
        {
            input[i] = (byte)(i % 251);
        }

        var result = Ps2TexSwizzle.UnswizzlePsmt4(input, width, height);

        var differences = 0;
        for (var i = 0; i < bytes; i++)
        {
            if (input[i] != result[i])
            {
                differences++;
            }
        }

        Assert.True(differences > bytes / 2,
            $"Expected significant reordering, but only {differences}/{bytes} bytes changed");
    }

    /// <summary>Every former table cell keeps both bucket edges, including non-power-of-two dimensions.</summary>
    [Fact]
    public void EligibilityRangesPreserveEveryDimensionBucket()
    {
        for (var heightBits = 0; heightBits < 10; heightBits++)
        {
            for (var widthBits = 0; widthBits < 10; widthBits++)
            {
                for (var heightEdge = 0; heightEdge < 2; heightEdge++)
                {
                    var height = heightEdge == 0 ? 1 << heightBits : (1 << (heightBits + 1)) - 1;
                    for (var widthEdge = 0; widthEdge < 2; widthEdge++)
                    {
                        var width = widthEdge == 0 ? 1 << widthBits : (1 << (widthBits + 1)) - 1;
                        Assert.Equal(FourTo32EligibilityRows[heightBits][widthBits] == '1',
                            Ps2TexSwizzle.CanConv4To32(width, height));
                        var expectedWideGate = EightTo32AndFourTo16EligibilityRows[heightBits][widthBits] == '1';
                        Assert.Equal(expectedWideGate, Ps2TexSwizzle.CanConv8To32(width, height));
                        Assert.Equal(expectedWideGate, Ps2TexSwizzleVramMappingBuilder.CanConv4To16(width, height));
                    }
                }
            }
        }
    }

    /// <summary>Out-of-domain signed dimensions do not enter any application upload path.</summary>
    [Theory]
    [InlineData(0, 32)]
    [InlineData(32, 0)]
    [InlineData(-1, 32)]
    [InlineData(32, -1)]
    [InlineData(1024, 128)]
    [InlineData(128, 1024)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public void EligibilityRangesRejectDimensionsOutsideFormerTables(int width, int height)
    {
        Assert.False(Ps2TexSwizzle.CanConv8To32(width, height));
        Assert.False(Ps2TexSwizzle.CanConv4To32(width, height));
        Assert.False(Ps2TexSwizzleVramMappingBuilder.CanConv4To16(width, height));
    }

    /// <summary>Literal Shared checkpoints reach the wrapper in stored-to-linear direction, with zero elsewhere.</summary>
    [Theory]
    [InlineData(32, 64, 1, 68)]
    [InlineData(128, 64, 4, 1)]
    [InlineData(256, 256, 256, 128)]
    public void ByteImpulsesReachLiteralDestinations(int width, int height, int storedIndex, int destination)
    {
        // Checkpoints retained in Shared Ps2GsUploadMappingTests, including the horizontal page transition.
        var input = new byte[width * height];
        input[storedIndex] = 0xA5;
        var expected = new byte[input.Length];
        expected[destination] = 0xA5;

        var result = Ps2TexSwizzle.UnswizzlePsmt8(input, width, height);

        Assert.Equal(expected, result);
        Assert.Equal(0xA5, input[storedIndex]);
    }

    /// <summary>Low/high stored nibble lanes and both implicit upload families reach literal destinations.</summary>
    [Theory]
    [InlineData(32, 32, 1, 68)]
    [InlineData(32, 32, 8, 1)]
    [InlineData(16, 16, 1, 36)]
    [InlineData(32, 64, 4, 1)]
    [InlineData(128, 128, 64, 2048)]
    public void NibbleImpulsesReachLiteralDestinations(int width, int height, int storedNibble, int destination)
    {
        // These are fixed lane/block checkpoints from Shared's qualified compatibility vectors.
        var input = new byte[width * height / 2];
        input[storedNibble / 2] = (storedNibble & 1) == 0 ? (byte)0x0A : (byte)0xA0;
        var original = (byte[])input.Clone();
        var expected = new byte[input.Length];
        expected[destination / 2] = (destination & 1) == 0 ? (byte)0x0A : (byte)0xA0;

        var result = Ps2TexSwizzle.UnswizzlePsmt4(input, width, height);

        Assert.Equal(expected, result);
        Assert.Equal(original, input);
    }

    /// <summary>Explicit PSMCT16 overrides the normal mapping; other upload values retain ordinary selection.</summary>
    [Theory]
    [InlineData(0u, 8, (byte)0x0A)]
    [InlineData(2u, 0, (byte)0xA0)]
    [InlineData(uint.MaxValue, 8, (byte)0x0A)]
    public void ExplicitUploadPreferenceRetainsLiteralNibblePlacement(uint uploadDpsm, int destinationByte,
        byte expectedByte)
    {
        // Stored nibble 4 maps to linear nibble 16 through CT32, or nibble 1 through CT16.
        // A three-byte input also proves missing trailing nibbles leave the rest zero.
        byte[] input = [0, 0, 0x0A];
        var expected = new byte[512];
        expected[destinationByte] = expectedByte;

        var result = Ps2TexSwizzle.UnswizzlePsmt4WithUploadDpsm(input, 32, 32, uploadDpsm);

        Assert.Equal(expected, result);
        Assert.Equal(0x0A, input[2]);
    }

    /// <summary>Partial-page repeated zero destinations obey available-source order without an eligibility gate.</summary>
    [Theory]
    [InlineData(0, (byte)0, (byte)0)]
    [InlineData(4, (byte)4, (byte)0)]
    [InlineData(5, (byte)4, (byte)5)]
    [InlineData(9, (byte)9, (byte)5)]
    [InlineData(10, (byte)9, (byte)5)]
    public void ByteHolesPreserveLastAvailableWriteAndIgnoreExcessInput(int inputLength, byte first, byte second)
    {
        // Shared's literal 3x3 map is [0,0,0,0,1,0,0,0,0].
        var input = new byte[inputLength];
        for (var i = 0; i < input.Length; i++)
        {
            input[i] = (byte)(i + 1);
        }
        var expected = new byte[9];
        expected[0] = first;
        expected[1] = second;

        Assert.False(Ps2TexSwizzle.CanConv8To32(3, 3));
        Assert.Equal(expected, Ps2TexSwizzle.UnswizzlePsmt8(input, 3, 3));
    }

    /// <summary>The truncated CT16 upload rectangle leaves its final nibble slots unassigned and ignored.</summary>
    [Fact]
    public void Explicit16UploadSkipsUnassignedTailNibbles()
    {
        // 17x8 retains a 136-nibble map; its 8x4 CT16 rectangle writes only 128 mapping slots.
        var input = new byte[68];
        input[0] = 3;
        input[^1] = 0xAB;
        var expected = new byte[68];
        expected[0] = 3;

        Assert.Equal(expected,
            Ps2TexSwizzle.UnswizzlePsmt4WithUploadDpsm(input, 17, 8, Ps2TexPixelDecoder.PSMCT16));
    }

    /// <summary>Eligible odd shapes retain floor-half output sizing even when no source nibbles are available.</summary>
    [Fact]
    public void EmptyOddNibbleUploadRetainsFloorHalfLength()
    {
        Assert.Equal(EmptyOddNibbleOutput, Ps2TexSwizzle.UnswizzlePsmt4([], 17, 9));
    }

    /// <summary>Fallback copies the entire caller payload even when its length exceeds odd image dimensions.</summary>
    [Fact]
    public void IneligibleOddShapeReturnsIndependentCompleteInput()
    {
        byte[] input = [1, 2, 3, 4, 5, 6];
        var ordinary = Ps2TexSwizzle.UnswizzlePsmt4(input, 3, 3);
        var explicit16 = Ps2TexSwizzle.UnswizzlePsmt4WithUploadDpsm(input, 3, 3, Ps2TexPixelDecoder.PSMCT16);

        Assert.Equal(input, ordinary);
        Assert.Equal(input, explicit16);
        Assert.NotSame(input, ordinary);
        Assert.NotSame(input, explicit16);
        Assert.NotSame(ordinary, explicit16);
        ordinary[0] = 0;
        Assert.Equal(1, input[0]);
        Assert.Equal(1, explicit16[0]);
    }

    /// <summary>Cached maps cannot retain payloads or expose a previous caller's output array.</summary>
    [Theory]
    [InlineData(false, 32, 64)]
    [InlineData(true, 32, 32)]
    [InlineData(true, 16, 16)]
    public void RepeatedCallsKeepPayloadsAndOutputsIndependent(bool fourBit, int width, int height)
    {
        byte[] input = [0xA5];
        var first = Decode(fourBit, input, width, height);
        var expectedFirst = (byte[])first.Clone();
        var second = Decode(fourBit, input, width, height);
        Assert.NotSame(first, second);
        Assert.Equal(expectedFirst, second);
        Assert.Equal(0xA5, input[0]);

        first[0] = 0;
        input[0] = 0xC7;
        var third = Decode(fourBit, input, width, height);

        Assert.NotSame(second, third);
        Assert.Equal(expectedFirst, second);
        Assert.Equal(fourBit ? 7 : 0xC7, third[0]);
        Assert.Equal(0xC7, input[0]);
    }

    /// <summary>Selects the tested byte or nibble public wrapper without duplicating its transport.</summary>
    private static byte[] Decode(bool fourBit, byte[] input, int width, int height) => fourBit
        ? Ps2TexSwizzle.UnswizzlePsmt4(input, width, height)
        : Ps2TexSwizzle.UnswizzlePsmt8(input, width, height);
}
