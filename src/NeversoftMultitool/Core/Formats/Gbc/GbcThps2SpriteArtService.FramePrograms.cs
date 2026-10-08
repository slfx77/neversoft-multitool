namespace NeversoftMultitool.Core.Formats.Gbc;

public sealed partial class GbcThps2SpriteArtService
{
    /// <summary>
    ///     One explicit original 2AA6 call for the fixed skater. Queued/prepared art and all decoder buffers
    ///     remain intact; C021 and the actual ROM bank become 4. The frame-program counter is independent
    ///     of the general-script counter. Native restoration clears both histories.
    /// </summary>
    public FrameProgramCallResult AdvanceFrameProgramCall(GbcThps2FrameProgramCatalog programs,
        GbcThps2FrameProgramSequencer.ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var ordinal = checked(_ordinal + 1);
        var state = _state.Clone();
        var sequencer = GbcThps2FrameProgramSequencer.Restore(programs, CaptureState().CopyScriptContract(),
            state.FrameProgramCommandOrdinal);
        var result = sequencer.AdvanceCall(bounds, token);
        var contract = result.State.CopyNativeBytes();
        contract.AsSpan(0, 39).CopyTo(state.Control);
        contract.AsSpan(39, 3).CopyTo(state.Control.AsSpan(40));
        state.Control[43] = contract[42];
        state.Control[108] = state.Control[113] = 4;
        state.FrameProgramCommandOrdinal = result.State.CommandOrdinal;
        token.ThrowIfCancellationRequested();
        _state = state;
        _ordinal = ordinal;
        return new FrameProgramCallResult(CaptureState(), result);
    }

    public sealed record FrameProgramCallResult(Snapshot State, GbcThps2FrameProgramSequencer.OperationResult Program);
}
