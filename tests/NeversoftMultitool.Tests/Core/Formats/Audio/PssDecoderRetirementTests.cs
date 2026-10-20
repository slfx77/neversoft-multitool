// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks PSS admission and child ownership across reentrant and retryable retirement.</summary>
public sealed class PssDecoderRetirementTests
{
    /// <summary>A child close callback joins the published parent attempt without closing the child twice.</summary>
    /// <returns>Completion after both callers settle and closed admission protects the retained first frame.</returns>
    [Fact]
    public async Task ReentrantChildRetirementJoinsParentAttempt()
    {
        var testToken = TestContext.Current.CancellationToken;
        var child = new PssPlaybackTestDecoder();
        var firstFrame = await child.ReadVideoAsync(testToken);
        Assert.NotNull(firstFrame);
        var decoder = new PssDecodedMediaDecoder(child, firstFrame);
        Task? nested = null;
        child.Retire = attempt =>
        {
            if (attempt == 1)
            {
                nested = RetireAsync(decoder);
            }
        };

        var outer = RetireAsync(decoder);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await decoder.ReadVideoAsync(testToken));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
            await decoder.ReadAudioAsync(new float[1], testToken));
        await outer.WaitAsync(testToken);

        Assert.NotNull(nested);
        Assert.Same(outer, nested);
        await nested.WaitAsync(testToken);
        Assert.Equal(1, child.DisposeAttempts);
        Assert.Equal(1, child.VideoReads);
        Assert.Equal(0, child.AudioReads);
        await decoder.DisposeAsync();
        Assert.Equal(1, child.DisposeAttempts);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await decoder.ReadVideoAsync(testToken));
    }

    /// <summary>A failed child close keeps admission closed, preserves the original error and allows one explicit retry.</summary>
    /// <param name="canceled">Whether the first child close throws cancellation with the current test token.</param>
    /// <returns>Completion after a successful retry and an idempotent subsequent close.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedChildRetirementCanRetryWithoutRepeatingSuccess(bool canceled)
    {
        var testToken = TestContext.Current.CancellationToken;
        var child = new PssPlaybackTestDecoder();
        var decoder = new PssDecodedMediaDecoder(child, null);
        Exception expected = canceled
            ? new OperationCanceledException("The PSS child has not retired.", testToken)
            : new IOException("The PSS child has not retired.");
        child.Retire = attempt =>
        {
            if (attempt == 1)
            {
                throw expected;
            }
        };

        var firstAttempt = RetireAsync(decoder);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await decoder.ReadVideoAsync(testToken));
        var actual = await Record.ExceptionAsync(() => firstAttempt);

        Assert.Same(expected, actual);
        Assert.Equal(canceled, firstAttempt.IsCanceled);
        Assert.Equal(1, child.DisposeAttempts);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await decoder.ReadVideoAsync(testToken));
        await RetireAsync(decoder).WaitAsync(testToken);
        Assert.Equal(2, child.DisposeAttempts);
        await decoder.DisposeAsync();
        Assert.Equal(2, child.DisposeAttempts);
        Assert.Equal(0, child.VideoReads);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await decoder.ReadVideoAsync(testToken));
    }

    /// <summary>Consumes each fresh disposal ValueTask once and exposes its shared retirement task to callbacks.</summary>
    /// <param name="decoder">The owning PSS wrapper whose current attempt is joined or retried.</param>
    /// <returns>The original retirement task, preserving publication and exception identity.</returns>
    private static Task RetireAsync(PssDecodedMediaDecoder decoder) => decoder.DisposeAsync().AsTask();
}
