using System.Buffers.Binary;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

public sealed class NgageSceneWorkBudgetTests
{
    [Fact]
    public void RepeatedHiddenObjectsRejectBeforeDecodingTheMeshPayload()
    {
        const int objects = 2048;
        var pointer = 12 + objects * 36 + 8;
        var bytes = new byte[pointer + 28 + 24];
        U32(0, 0x00020004);
        U32(8, objects);
        U32(12 + objects * 36, 1);
        U32(16 + objects * 36, pointer);
        for (var i = 0; i < objects; i++)
        {
            U32(12 + i * 36, uint.MaxValue);
        }

        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(pointer), ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(pointer + 2), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(pointer + 6), 1024);
        var error = Assert.Throws<InvalidDataException>(() => NgageSceneWorkBudget.Inspect(bytes, TestContext.Current.CancellationToken));
        Assert.Contains("pre-expansion work budget", error.Message);
        Assert.Throws<OperationCanceledException>(() =>
            NgageSceneWorkBudget.Inspect(bytes, new CancellationToken(true)));

        void U32(int offset, long value)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), checked((uint)value));
        }
    }

    [Fact]
    public void HiddenTriggerPlacementsAndItemsSubstitutionsAreChargedBeforeSceneExpansion()
    {
        var small = new NgageSceneWorkBudget.Counts(2, 20, 20, 10);
        var large = new NgageSceneWorkBudget.Counts(1, 2000, 2000, 2000);
        Assert.Equal(40, NgageSceneWorkBudget.CheckScene(small, small, null, 0, 0, token: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => NgageSceneWorkBudget.CheckScene(small, large, small, 0, 1000, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => NgageSceneWorkBudget.CheckScene(small, null, null, 2001, 1000, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => NgageSceneWorkBudget.CheckScene(small, new NgageSceneWorkBudget.Counts(2000, 20, 20, 10), large, 0, 0, TestContext.Current.CancellationToken));
    }
}