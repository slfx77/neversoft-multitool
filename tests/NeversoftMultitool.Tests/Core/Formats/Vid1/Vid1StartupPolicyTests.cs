using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Verifies startup anchor suppression, subsequent capture spacing and lookup before the first retained anchor.</summary>
public sealed class Vid1StartupPolicyTests
{
    /// <summary>Suppresses every opening ordinal before admitting the first eligible anchor capture.</summary>
    [Fact]
    public void ShouldCapture_BeforeFirstCaptureOrdinal_IsSuppressed()
    {
        var index = new Vid1SeekAnchorIndex();

        for (var ordinal = 1; ordinal < Vid1SeekAnchorIndex.FirstCaptureEmissionOrdinal; ordinal++)
        {
            Assert.False(index.ShouldCapture(ordinal), $"unexpected capture at ordinal {ordinal}");
        }

        Assert.True(index.ShouldCapture(Vid1SeekAnchorIndex.FirstCaptureEmissionOrdinal));
    }

    /// <summary>Retains the thirty-emission spacing after the first captured anchor.</summary>
    [Fact]
    public void ShouldCapture_AfterFirstAnchor_UsesStrideSpacing()
    {
        var index = new Vid1SeekAnchorIndex();
        index.Add(CreateAnchor(Vid1SeekAnchorIndex.FirstCaptureEmissionOrdinal));

        for (var offset = 1; offset < 30; offset++)
        {
            Assert.False(
                index.ShouldCapture(Vid1SeekAnchorIndex.FirstCaptureEmissionOrdinal + offset),
                $"unexpected capture {offset} emissions after the first anchor");
        }

        Assert.True(index.ShouldCapture(Vid1SeekAnchorIndex.FirstCaptureEmissionOrdinal + 30));
    }

    /// <summary>Declines targets before the first anchor while admitting the anchor's exact ordinal.</summary>
    [Fact]
    public void FindBestAtOrBelow_BelowFirstCaptureOrdinal_HasNoAnchor()
    {
        var index = new Vid1SeekAnchorIndex();
        index.Add(CreateAnchor(Vid1SeekAnchorIndex.FirstCaptureEmissionOrdinal));

        Assert.Null(index.FindBestAtOrBelow(Vid1SeekAnchorIndex.FirstCaptureEmissionOrdinal - 1));
        Assert.NotNull(index.FindBestAtOrBelow(Vid1SeekAnchorIndex.FirstCaptureEmissionOrdinal));
    }

    /// <summary>Creates a deterministic anchor with empty reference state for capture and lookup policy checks.</summary>
    /// <param name="nextEmissionOrdinal">The next presentation emission associated with the retained decoder state.</param>
    /// <returns>The anchor whose decode and emission ordinals equal the supplied value.</returns>
    private static Vid1SeekAnchor CreateAnchor(int nextEmissionOrdinal)
    {
        return new Vid1SeekAnchor
        {
            DecodeIndex = nextEmissionOrdinal,
            EmittedInitialReference = true,
            HeldReferenceFrameIndex = -1,
            NextEmissionOrdinal = nextEmissionOrdinal,
            State = CreateEmptySnapshot()
        };
    }

    /// <summary>Provides empty frame and macroblock state because these policy checks require only anchor ordinals.</summary>
    /// <returns>A reference snapshot with empty planes, empty macroblock state and zero state words.</returns>
    private static Vid1ReferenceSnapshot CreateEmptySnapshot()
    {
        return new Vid1ReferenceSnapshot
        {
            ReferenceY = [],
            ReferenceCb = [],
            ReferenceCr = [],
            PreviousReferenceY = [],
            PreviousReferenceCb = [],
            PreviousReferenceCr = [],
            ReferenceMbState = [],
            PreviousReferenceMbState = [],
            ReferenceStateWord = 0,
            PreviousReferenceStateWord = 0
        };
    }
}