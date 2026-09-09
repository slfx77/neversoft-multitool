using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThugGameMidletEmbeddedAudioTests
{
    [Fact]
    public void ConstantArray_ReconstructsSignedValuesAndAllConstantPushWidths()
    {
        // Allocate a two-byte JVM array, store -128 and 127 at indices zero and one,
        // then publish it to static field 696.
        byte[] code = [5, 188, 8, 89, 3, 16, 128, 84, 89, 17, 0, 1, 17, 0, 127, 84, 179, 2, 184];
        var before = (byte[])code.Clone();
        Assert.Equal(new byte[] { 128, 127 }, ThugGameMidletEmbeddedAudio.ReconstructArray(code, 696));
        Assert.Equal(before, code);
    }

    [Fact]
    public void EveryTruncatedInitializer_IsRejected()
    {
        var complete = Initializer();
        for (var length = 0; length < complete.Length; length++)
        {
            Assert.Throws<InvalidDataException>(() =>
                ThugGameMidletEmbeddedAudio.ReconstructArray(complete.AsSpan(0, length), 696));
        }
    }

    [Theory]
    [InlineData("allocation")]
    [InlineData("array-kind")]
    [InlineData("duplicate")]
    [InlineData("index")]
    [InlineData("nonconstant")]
    [InlineData("store")]
    [InlineData("field")]
    [InlineData("trailing")]
    [InlineData("zero-length")]
    [InlineData("oversized")]
    [InlineData("value-range")]
    public void NonconstantOrMalformedInitializer_IsNeverExecutedOrAccepted(string kind)
    {
        var code = Initializer();
        switch (kind)
        {
            case "allocation": code[1] = 189; break;
            case "array-kind": code[2] = 10; break;
            case "duplicate": code[3] = 0; break;
            case "index": code[4] = 4; break;
            case "nonconstant": code[5] = 184; break;
            case "store": code[7] = 83; break;
            case "field": code[^1] ^= 1; break;
            case "trailing": code = [.. code, 177]; break;
            case "zero-length": code[0] = 3; break;
            case "oversized": code = [17, 0, 129, .. code[1..]]; break;
            case "value-range": code = [.. code[..5], 17, 0, 128, .. code[7..]]; break;
        }

        Assert.Throws<InvalidDataException>(() => ThugGameMidletEmbeddedAudio.ReconstructArray(code, 696));
    }

    [Fact]
    public void UnknownClassHashAndOversizedClass_AreExplicitlyRejected()
    {
        Assert.Throws<NotSupportedException>(() => ThugGameMidletEmbeddedAudio.Parse([202, 254, 186, 190]));
        Assert.Throws<InvalidDataException>(() =>
            ThugGameMidletEmbeddedAudio.Parse(new byte[ThugGameMidletEmbeddedAudio.MaximumClassBytes + 1]));
    }

    private static byte[] Initializer()
    {
        return [4, 188, 8, 89, 3, 16, 128, 84, 179, 2, 184];
    }
}