using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps12AudioSequencerTests(TestPaths paths)
{
    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 277)]
    public void NativeInitializationPreservesTheOriginalTitlesDifferentClearBehavior(bool sequel, int cleared)
    {
        var catalog = Catalog(sequel);
        var seed = Enumerable.Repeat((byte)0x5A, 288).ToArray();
        var sequencer = GbcThps12AudioSequencer.Restore(catalog, 1, seed);
        var result = sequencer.InvokeNativeInitialize(cancellationToken: TestContext.Current.CancellationToken);
        var state = result.State.NativeBytes;
        Assert.Equal(cleared, state.Skip(4).Count(value => value == 0));
        Assert.Equal(sequel ? (byte)0 : (byte)0x5A, state[5]);
        Assert.Equal(sequel ? (byte)0 : (byte)0x5A, state[287]);
        Assert.Equal(new byte[] { 0x80, 0x80, 0x80, 0x80 }, state.Take(4));
        Assert.Equal(new ushort[] { 0xFF12, 0xFF17, 0xFF1C, 0xFF21, 0xFF25, 0xFF24, 0xFF26 },
            result.Writes.Select(write => write.Register));
    }

    [Fact]
    public void WarmInitializationWritesHaveGlobalOwnershipAfterMusicWork()
    {
        var sequencer = GbcThps12AudioSequencer.CreateCold(Catalog(false));
        sequencer.SelectMusic(2);
        sequencer.EnqueueVBlank();
        Assert.Contains(sequencer.DrainPendingWork(cancellationToken: TestContext.Current.CancellationToken).Writes, write => write.IsMusic);
        var initialized = sequencer.InvokeNativeInitialize(cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotEmpty(initialized.Writes);
        Assert.All(initialized.Writes, write =>
        {
            Assert.Equal(GbcThps12AudioSequencer.WorkPhase.Initialize, write.Phase);
            Assert.Null(write.Channel);
            Assert.False(write.IsMusic);
            Assert.Null(write.CommandAddress);
        });
    }

    [Fact]
    public void MusicRequestsPreserveMappingUntilNativeVBlankAndSequelStopKeepsSelectedBank()
    {
        var first = GbcThps12AudioSequencer.CreateCold(Catalog(false));
        first.SelectMusic(1);
        Assert.Equal(8, first.CaptureState().SelectedBank);
        Assert.Equal(1, first.CaptureState().MappedBank);
        Assert.Equal(1, first.CaptureState().NativeBytes[1]);
        first.EnqueueVBlank();
        Assert.Equal(8, first.CaptureState().MappedBank);
        first.SelectMusic(0);
        Assert.Equal(1, first.CaptureState().SelectedBank);
        Assert.Equal(8, first.CaptureState().MappedBank);
        var second = GbcThps12AudioSequencer.CreateCold(Catalog(true), 2);
        second.SelectMusic(0);
        second.EnqueueVBlank();
        Assert.Equal(2, second.CaptureState().SelectedBank);
        Assert.Equal(2, second.CaptureState().MappedBank);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StartingMusicRetainsLoopAndReturnFieldsUntilItsCommandsRun(bool sequel)
    {
        var catalog = Catalog(sequel);
        var seed = GbcThps12AudioSequencer.CreateCold(catalog).CaptureState().NativeBytes.ToArray();
        for (var channel = 0; channel < 4; channel++)
        {
            var at = 0x9C + channel * 0x21;
            seed[at + 5] = 0xA1;
            seed[at + 6] = 0xB2;
            seed[at + 7] = 0x34;
            seed[at + 8] = 0x56;
        }

        var sequencer = GbcThps12AudioSequencer.Restore(catalog, 1, seed);
        sequencer.SelectMusic(2);
        sequencer.EnqueueVBlank();
        var result = sequencer.StepPendingPhase(cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(result.Drained);
        Assert.Equal(GbcThps12AudioSequencer.PendingPhase.RateCheck, result.State.NextPhase);
        for (var channel = 0; channel < 4; channel++)
        {
            var at = 0x9C + channel * 0x21;
            Assert.Equal(new byte[] { 0xA1, 0xB2, 0x34, 0x56 }, result.State.NativeBytes.Skip(at + 5).Take(4));
        }
    }

    [Fact]
    public void PendingPhasesInterleaveAndByteCountersWrap()
    {
        var catalog = Catalog(false);
        var sequencer = GbcThps12AudioSequencer.CreateCold(catalog);
        sequencer.EnqueueVBlank();
        sequencer.EnqueueVBlank();
        foreach (var expected in new[] { (1, 6), (1, 5), (0, 5), (0, 4), (0, 3), (0, 2), (0, 1), (0, 0) })
        {
            var result = sequencer.StepPendingPhase(cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(result.Drained);
            Assert.Equal(expected.Item1, result.State.NativeBytes[0x12]);
            Assert.Equal(expected.Item2, result.State.NativeBytes[0x13]);
        }

        Assert.True(sequencer.StepPendingPhase(cancellationToken: TestContext.Current.CancellationToken).Drained);
        var bytes = sequencer.CaptureState().NativeBytes.ToArray();
        bytes[0x12] = 0xFF;
        bytes[0x13] = 0xFE;
        sequencer = GbcThps12AudioSequencer.Restore(catalog, 1, bytes);
        sequencer.EnqueueVBlank();
        Assert.Equal(0, sequencer.CaptureState().NativeBytes[0x12]);
        Assert.Equal(1, sequencer.CaptureState().NativeBytes[0x13]);
        Assert.Empty(sequencer.DrainPendingWork(cancellationToken: TestContext.Current.CancellationToken).Writes); // Only a rate pass remains.
    }

    [Fact]
    public void FailedBoundsMalformedSourceAndCancellationRestoreCompleteEntryCheckpoint()
    {
        var catalog = Catalog(false);
        var sequencer = GbcThps12AudioSequencer.CreateCold(catalog);
        sequencer.SelectMusic(1);
        sequencer.RequestEffect(1);
        sequencer.EnqueueVBlank();
        var before = sequencer.CaptureState();
        Assert.Throws<InvalidDataException>(() =>
            sequencer.DrainPendingWork(new GbcThps12AudioSequencer.ExecutionBounds(MaxRegisterWrites: 1), TestContext.Current.CancellationToken));
        EqualState(before, sequencer.CaptureState());
        Assert.Throws<InvalidDataException>(() =>
            sequencer.DrainPendingWork(new GbcThps12AudioSequencer.ExecutionBounds(MaxPhases: 1), TestContext.Current.CancellationToken));
        EqualState(before, sequencer.CaptureState());
        Assert.Throws<OperationCanceledException>(() =>
            sequencer.DrainPendingWork(cancellationToken: new CancellationToken(true)));
        EqualState(before, sequencer.CaptureState());
        var malformed = GbcThps12AudioSequencer.CreateCold(catalog).CaptureState().NativeBytes.ToArray();
        malformed[0x18] = 0x80;
        malformed[0x1B] = malformed[0x1C] = 0xFF;
        malformed[0x12] = 1;
        malformed[0x13] = 3;
        var invalid = GbcThps12AudioSequencer.Restore(catalog, 1, malformed);
        var invalidBefore = invalid.CaptureState();
        Assert.Throws<InvalidDataException>(() => invalid.DrainPendingWork(cancellationToken: TestContext.Current.CancellationToken));
        EqualState(invalidBefore, invalid.CaptureState());
    }

    [Fact]
    public void SnapshotsInputsAndReturnedWriteListsRemainIsolated()
    {
        var catalog = Catalog(true);
        var seed = GbcThps12AudioSequencer.CreateCold(catalog).CaptureState().NativeBytes.ToArray();
        var sequencer = GbcThps12AudioSequencer.Restore(catalog, 1, seed);
        var saved = sequencer.CaptureState();
        Array.Fill(seed, (byte)0xFF);
        EqualState(saved, sequencer.CaptureState());
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)saved.NativeBytes)[0] = 0);
        sequencer.EnqueueVBlank();
        var writes = sequencer.DrainPendingWork(cancellationToken: TestContext.Current.CancellationToken).Writes;
        Assert.Throws<NotSupportedException>(() => ((IList<GbcThps12AudioSequencer.RegisterWrite>)writes).Clear());
        var retained = writes.ToArray();
        sequencer.EnqueueVBlank();
        sequencer.DrainPendingWork(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(retained, writes);
        Assert.Equal(0, saved.NativeBytes[0x12]);
    }

    [Fact]
    public void SourceEffectPrioritiesAcceptRepeatsAndInvalidPublicInputsReject()
    {
        var catalog = Catalog(true);
        var sequencer = GbcThps12AudioSequencer.CreateCold(catalog);
        Assert.Equal(GbcThps12AudioSequencer.EffectRequestResult.Accepted, sequencer.RequestEffect(2));
        Assert.Equal(GbcThps12AudioSequencer.EffectRequestResult.Accepted, sequencer.RequestEffect(2));
        Assert.Equal(2, sequencer.CaptureState().NativeBytes[2]);
        Assert.Equal(1, sequencer.CaptureState().NativeBytes[0x17]);
        Assert.Throws<ArgumentOutOfRangeException>(() => sequencer.SelectMusic(15));
        Assert.Throws<ArgumentOutOfRangeException>(() => sequencer.RequestEffect(32));
        Assert.Throws<ArgumentOutOfRangeException>(() => GbcThps12AudioSequencer.Restore(catalog, 8, new byte[288]));
        Assert.Throws<ArgumentException>(() => GbcThps12AudioSequencer.Restore(catalog, 1, new byte[287]));
        Assert.Throws<InvalidDataException>(() =>
            GbcThps12AudioSequencer.Restore(catalog, sequencer.CaptureState() with { RomSha256 = "wrong" }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            sequencer.DrainPendingWork(new GbcThps12AudioSequencer.ExecutionBounds(0), TestContext.Current.CancellationToken));
    }

    private GbcThps12AudioCatalog Catalog(bool sequel)
    {
        var path = paths.FindSampleFile(
            sequel ? "Tony Hawk's Pro Skater 2 (GBC - Variants)" : "Tony Hawk's Pro Skater (GBC - Variants)",
            "game.gbc");
        Assert.SkipWhen(path == null, "GBC cartridge not available");
        return GbcThps12AudioCatalog.Load(File.ReadAllBytes(path));
    }

    private static void EqualState(GbcThps12AudioSequencer.Snapshot expected, GbcThps12AudioSequencer.Snapshot actual)
    {
        Assert.Equal(expected.RomSha256, actual.RomSha256);
        Assert.Equal(expected.MappedBank, actual.MappedBank);
        Assert.Equal(expected.SelectedBank, actual.SelectedBank);
        Assert.Equal(expected.SelectedMusic, actual.SelectedMusic);
        Assert.Equal(expected.NextPhase, actual.NextPhase);
        Assert.Equal(expected.WriteOrdinal, actual.WriteOrdinal);
        Assert.Equal(expected.NativeBytes, actual.NativeBytes);
    }
}