using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks the actual bounded VID1 adapter's composition with the shared first-frame poster recipe.</summary>
public sealed class Vid1PosterCompositionTests
{
    /// <summary>Checks aspect-fit output and readable owned pixels after internal source retirement and caller input disposal.</summary>
    [Fact]
    public async Task SharedRecipeFitsAndReturnsPixelsBeyondInputLifetime()
    {
        var data = Vid1VideoTestBuilder.CreateVideoVid1(width: 32, height: 16);
        using var input = new Vid1PosterTestStream(data);

        var poster = await Vid1Poster.ReadAsync(input, "atvi.vid", 10, 10, TestContext.Current.CancellationToken);

        Assert.NotNull(poster);
        Assert.Equal(10, poster.Width);
        Assert.Equal(5, poster.Height);
        Assert.Equal(10 * 5 * 4, poster.Pixels.Length);
        Assert.False(input.WasDisposed);
        var snapshot = poster.Pixels.ToArray();
        Assert.Contains((byte)255, snapshot);
        input.Dispose();
        Array.Clear(data);
        Assert.Equal(snapshot, poster.Pixels.ToArray());
    }

    /// <summary>Checks requested output bounds before any container read or caller stream retirement.</summary>
    /// <param name="width">The requested width.</param><param name="height">The requested height.</param>
    [Theory]
    [InlineData(0, 8)]
    [InlineData(8, 2049)]
    public async Task InvalidOutputBoundsDoNotReadInput(int width, int height)
    {
        using var input = new Vid1PosterTestStream(Vid1VideoTestBuilder.CreateVideoVid1());

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            await Vid1Poster.ReadAsync(input, null, width, height, TestContext.Current.CancellationToken));

        Assert.Equal(0, input.BytesRead);
        Assert.False(input.WasDisposed);
    }
}
