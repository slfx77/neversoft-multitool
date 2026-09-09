using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThawAnimationFileTests
{
    private static readonly ThawGraphNodeBinding Binding = new(18, 42);

    [Fact]
    public void PackedSignedBytes_AreBigEndianAndTrackMajor()
    {
        var table = Parse([2, 2, 1, 1, 0, 0, 10, 0, 5, unchecked((short)0x807f), unchecked((short)0xff01)]);
        Assert.Equal(Binding, table.Binding);
        Assert.Equal([-128, 127], table.Channels[0].KeyValues.Select(item => item[0]));
        Assert.Equal([-1, 1], table.Channels[1].KeyValues.Select(item => item[0]));
        Assert.Equal(1, Assert.Single(table.Sample(1, 5, TestContext.Current.CancellationToken).Values));
        Assert.Null(table.UnusedPackedTailByte);
    }

    [Fact]
    public void OddPackedTail_IsPreservedWithoutBecomingAnotherValue()
    {
        var table = Parse([3, 1, 1, 1, 0, 0, 0, 0, 4, 8, unchecked((short)0x8000), 0x7fa5]);
        Assert.Equal([-128, 0, 127], table.Channels[0].KeyValues.Select(item => item[0]));
        Assert.Equal(165, table.UnusedPackedTailByte);
    }

    [Theory]
    [InlineData(int.MinValue, 3, 0)]
    [InlineData(5, 3, 0)]
    [InlineData(10, 7, 1)]
    [InlineData(int.MaxValue, 7, 1)]
    public void NonLoopingStep_HoldsEndpointValues(int time, int value, int key)
    {
        var sample = Parse([2, 1, 1, 2, 0, 0, 0, 0, 10, 3, 7]).Sample(0, time, TestContext.Current.CancellationToken);
        Assert.Equal(time, sample.RequestedMilliseconds);
        Assert.Equal(time, sample.PeriodMillisecondsPosition);
        Assert.Equal(key, sample.KeyIndex);
        Assert.Equal(key, sample.NextKeyIndex);
        Assert.Equal(value, Assert.Single(sample.Values));
        Assert.Equal(value << 16, Assert.Single(sample.FixedPointValues));
    }

    [Theory]
    [InlineData(10, 0, 3)]
    [InlineData(-1, 9, 7)]
    [InlineData(int.MinValue, 2, 3)]
    public void LoopingStep_NormalizesSignedMilliseconds(int time, int position, int value)
    {
        var sample = Parse([2, 1, 1, 2, 0, 0, 10, 0, 5, 3, 7]).Sample(0, time, TestContext.Current.CancellationToken);
        Assert.Equal(position, sample.PeriodMillisecondsPosition);
        Assert.Equal(value, Assert.Single(sample.Values));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(-100)]
    public void LinearLoop_InterpolatesAcrossThePeriodBeforeFirstAuthoredKey(int time)
    {
        var sample = Parse([2, 1, 1, 2, 0, 1, 100, 20, 80, 10, 50]).Sample(0, time, TestContext.Current.CancellationToken);
        Assert.Equal(0, sample.PeriodMillisecondsPosition);
        Assert.Equal(1, sample.KeyIndex);
        Assert.Equal(0, sample.NextKeyIndex);
        Assert.Equal(30, Assert.Single(sample.Values));
    }

    [Theory]
    [InlineData(5, -1, -1)]
    [InlineData(2, -2, 1)]
    public void LinearComponents_UseNativeSignedRounding(int time, int first, int second)
    {
        var sample = Parse([2, 1, 2, 2, 0, 1, 0, 0, 10, -3, 2, 2, -3]).Sample(0, time, TestContext.Current.CancellationToken);
        Assert.Equal([first, second], sample.Values);
        Assert.Equal(0, sample.KeyIndex);
        Assert.Equal(1, sample.NextKeyIndex);
    }

    [Fact]
    public void FractionalSourceValues_AreConvertedToNativeSixteenBitFraction()
    {
        var sample = Parse([1, 1, 2, 2, 2, 0, 0, 0, 3, -3]).Sample(0, 0, TestContext.Current.CancellationToken);
        Assert.Equal([49152, -49152], sample.FixedPointValues);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(2, 5)]
    [InlineData(3, 3)]
    [InlineData(4, 17)]
    [InlineData(6, -1)]
    [InlineData(7, -1)]
    [InlineData(8, 0)]
    [InlineData(9, 32768)]
    public void InvalidHeaderTimesOrStorage_AreRejected(int index, int value)
    {
        int[] source = [2, 1, 1, 2, 0, 0, 0, 0, 10, 3, 7];
        source[index] = value;
        Assert.Throws<InvalidDataException>(() => Parse(source));
    }

    [Fact]
    public void UnknownInterpolationAndNonClosingArrays_AreExplicitFailures()
    {
        Assert.Throws<NotSupportedException>(() => Parse([1, 1, 1, 2, 0, 2, 0, 0, 4]));
        Assert.Throws<InvalidDataException>(() => Parse([1, 1, 1, 2, 0, 0, 0, 0]));
        Assert.Throws<InvalidDataException>(() => Parse([1, 1, 1, 2, 0, 0, 0, 0, 4, 5]));
        Assert.Throws<InvalidDataException>(() => Parse([2, 1, 1, 2, 0, 0, 10, 0, 10, 3, 7]));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    [InlineData(0, 2)]
    [InlineData(2, 0)]
    public void RemainingAggregateBudgets_AreCheckedBeforeChannelAllocation(int keys, int values)
    {
        Assert.Throws<InvalidDataException>(() =>
            ThawAnimationTable.Parse(Binding, [2, 1, 1, 2, 0, 0, 0, 0, 10, 3, 7], keys, values, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void BudgetsOnlyLowerAndLargeDimensionsDoNotAllocate()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ThawAnimationTable.Parse(Binding, [], 40_001, token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => ThawAnimationTable.Parse(Binding, [], maximumValues: 100_001, token: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => Parse([32767, 32767, 4, 2, 0, 0, 0]));
        Assert.Equal(2,
            ThawAnimationTable.Parse(Binding, [2, 1, 1, 2, 0, 0, 0, 0, 10, 3, 7], 2, 2, TestContext.Current.CancellationToken).KeyMilliseconds.Count);
    }

    [Fact]
    public void CancellationAndInvalidTrack_AreNotSuccessfulSamples()
    {
        Assert.Throws<OperationCanceledException>(() =>
            ThawAnimationTable.Parse(Binding, [], token: new CancellationToken(true)));
        var table = Parse([1, 1, 1, 2, 0, 0, 0, 0, 4]);
        Assert.Throws<OperationCanceledException>(() => table.Sample(0, 0, new CancellationToken(true)));
        Assert.Throws<ArgumentOutOfRangeException>(() => table.Sample(-1, 0, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => table.Sample(1, 0, TestContext.Current.CancellationToken));
    }

    private static ThawAnimationTable Parse(int[] source)
    {
        return ThawAnimationTable.Parse(Binding, source);
    }
}