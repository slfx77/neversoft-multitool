namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     One THPS1 source-pool object and the shared script/artwork state at explicit, untimed call boundaries.
///     Evidence: tools/research/gbc/THPS1-SPRITE-BRIDGE.md. Other objects and gameplay scheduling remain external.
/// </summary>
public sealed class GbcThps1SpriteBridge
{
    private static readonly ushort[] OwnerAddresses = [0xC93B, 0xC981, 0xC9A4, 0xC9C7];
    private static readonly Dictionary<ushort, int> ArtIndices = GbcThps1SpriteArtService.StateSegments
        .Where(value => value.Address.HasValue)
        .SelectMany(value => Enumerable.Range(0, value.Bytes)
            .Select(index => ((ushort)(value.Address!.Value + index), value.Offset + index)))
        .ToDictionary(value => value.Item1, value => value.Item2);

    private static readonly (int Script, int Art)[] Aliases = GbcThps1SpriteSequencer.GlobalAddresses
        .Select((address, index) => (Address: address, Index: index + GbcThps1SpriteSequencer.ObjectBytes))
        .Where(value => ArtIndices.ContainsKey(value.Address))
        .Select(value => (value.Index, ArtIndices[value.Address])).ToArray();

    private readonly GbcThps1SpriteCatalog _artCatalog;
    private readonly GbcThps1SpriteProgramCatalog _programCatalog;
    private GbcThps1SpriteArtService.Snapshot _artwork;
    private GbcThps1SpriteSequencer.Snapshot _script;

    private GbcThps1SpriteBridge(GbcThps1SpriteProgramCatalog programCatalog, GbcThps1SpriteCatalog artCatalog,
        ushort objectAddress, GbcThps1SpriteSequencer.Snapshot script, GbcThps1SpriteArtService.Snapshot artwork)
    {
        ArgumentNullException.ThrowIfNull(programCatalog);
        ArgumentNullException.ThrowIfNull(artCatalog);
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(artwork);
        if (!ObjectAddresses.Contains(objectAddress))
        {
            throw new ArgumentOutOfRangeException(nameof(objectAddress),
                "THPS1 bridge object must be one of the 29 aligned source-pool objects");
        }

        _programCatalog = programCatalog;
        _artCatalog = artCatalog;
        ObjectAddress = objectAddress;
        var owner = Array.IndexOf(OwnerAddresses, objectAddress);
        FixedOwnerSlot = owner < 0 ? null : owner;
        ValidateAliases(script, artwork);
        _script = script;
        _artwork = artwork;
    }

    public static IReadOnlyList<ushort> ObjectAddresses { get; } = Array.AsReadOnly(
        Enumerable.Range(0, 29).Select(index => (ushort)(0xC800 + index * 35)).ToArray());

    public static IReadOnlyList<ushort> SharedGlobalAddresses { get; } = Array.AsReadOnly(
        GbcThps1SpriteSequencer.GlobalAddresses.Where(ArtIndices.ContainsKey).ToArray());

    public ushort ObjectAddress { get; }
    public int? FixedOwnerSlot { get; }

    public static GbcThps1SpriteBridge Restore(GbcThps1SpriteProgramCatalog programCatalog,
        GbcThps1SpriteCatalog artCatalog, ushort objectAddress, ReadOnlySpan<byte> scriptContract,
        ReadOnlySpan<byte> artworkControl, ulong commandOrdinal = 0, ulong operationOrdinal = 0)
    {
        var script = GbcThps1SpriteSequencer.Restore(programCatalog, scriptContract, commandOrdinal).CaptureState();
        var artwork = GbcThps1SpriteArtService.Restore(artCatalog, artworkControl, operationOrdinal).CaptureState();
        return new GbcThps1SpriteBridge(programCatalog, artCatalog, objectAddress, script, artwork);
    }

    public static GbcThps1SpriteBridge Restore(GbcThps1SpriteProgramCatalog programCatalog,
        GbcThps1SpriteCatalog artCatalog, ushort objectAddress, GbcThps1SpriteSequencer.Snapshot script,
        GbcThps1SpriteArtService.Snapshot artwork)
    {
        return new GbcThps1SpriteBridge(programCatalog, artCatalog, objectAddress, script, artwork);
    }

    public static GbcThps1SpriteBridge Restore(GbcThps1SpriteProgramCatalog programCatalog,
        GbcThps1SpriteCatalog artCatalog, Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return Restore(programCatalog, artCatalog, snapshot.ObjectAddress, snapshot.Script, snapshot.Artwork);
    }

    public Snapshot CaptureState()
    {
        return new Snapshot(ObjectAddress, _script, _artwork);
    }

    /// <summary>Restores consistent native views and clears artwork acceptance identities.</summary>
    public void RestoreNativeState(ReadOnlySpan<byte> scriptContract, ReadOnlySpan<byte> artworkControl,
        ulong commandOrdinal = 0, ulong operationOrdinal = 0)
    {
        var script = GbcThps1SpriteSequencer.Restore(_programCatalog, scriptContract, commandOrdinal).CaptureState();
        var artwork = GbcThps1SpriteArtService.Restore(_artCatalog, artworkControl, operationOrdinal).CaptureState();
        ValidateAliases(script, artwork);
        _script = script;
        _artwork = artwork;
    }

    public ScriptCallResult AdvanceScriptCall(GbcThps1SpriteSequencer.ExecutionBounds? bounds = null,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var sequencer = GbcThps1SpriteSequencer.Restore(_programCatalog, _script);
        var result = sequencer.AdvanceCall(bounds, token);
        var scriptBytes = result.State.CopyNativeBytes();
        var artBytes = _artwork.CopyNativeControl();
        foreach (var alias in Aliases)
        {
            artBytes[alias.Art] = scriptBytes[alias.Script];
        }

        var applied = _artwork.AppliedOwnership.ToArray();
        if (FixedOwnerSlot is { } owner)
        {
            artBytes[167 + owner] = scriptBytes[4];
            if (result.Commands.Any(command => command.Opcode == 0x18))
            {
                // Direct geometry frame writes establish no new artwork acceptance,
                // even when the native byte happens to equal a previous accepted frame.
                applied[owner] = null;
            }
        }

        // Original 2C7C selects bank 2 even for calls that wait or stop.
        artBytes[ArtIndices[0xC021]] = artBytes[172] = 2;
        if (result.Commands.Any(command => command.Opcode is 0x44 or 0x46))
        {
            // Original 2EE7/2F20 store the palette slot before their busy gates.
            // None of the 21 source-used handlers changes byte 29; opcode 0E
            // clears only object byte 0. This remains the slot at every visit.
            artBytes[ArtIndices[0xFFFA]] = scriptBytes[29];
        }

        var artwork = new GbcThps1SpriteArtService.Snapshot(artBytes, _artwork.OperationOrdinal, applied,
            _artwork.QueuedOwnership.ToArray(), _artwork.PreparedOwnership, _artwork.SubmittedOwnership);
        token.ThrowIfCancellationRequested();
        _script = result.State;
        _artwork = artwork;
        return new ScriptCallResult(CaptureState(), result);
    }

    public ArtworkCallResult RequestArt(int slot, byte frame,
        GbcThps1SpriteArtService.ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        return RunArtwork(service => service.RequestArt(slot, frame, bounds, token), token);
    }

    public ArtworkCallResult ServiceArt(GbcThps1SpriteArtService.ExecutionBounds? bounds = null,
        CancellationToken token = default)
    {
        return RunArtwork(service => service.ServiceArt(bounds, token), token);
    }

    public ArtworkCallResult PrepareTransfer(GbcThps1SpriteArtService.ExecutionBounds? bounds = null,
        CancellationToken token = default)
    {
        return RunArtwork(service => service.PrepareTransfer(bounds, token), token);
    }

    /// <summary>One original hardware-service call, submitting either prepared art or a pending palette.</summary>
    public ArtworkCallResult SubmitTransfer(GbcThps1SpriteArtService.ExecutionBounds? bounds = null,
        CancellationToken token = default)
    {
        return RunArtwork(service => service.SubmitTransfer(bounds, token), token);
    }

    private ArtworkCallResult RunArtwork(
        Func<GbcThps1SpriteArtService, GbcThps1SpriteArtService.OperationResult> operation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var service = GbcThps1SpriteArtService.Restore(_artCatalog, _artwork);
        var result = operation(service);
        var artBytes = result.State.CopyNativeControl();
        var scriptBytes = _script.CopyNativeBytes();
        foreach (var alias in Aliases)
        {
            scriptBytes[alias.Script] = artBytes[alias.Art];
        }

        if (FixedOwnerSlot is { } owner)
        {
            scriptBytes[4] = artBytes[167 + owner];
        }

        var script = GbcThps1SpriteSequencer.Restore(_programCatalog, scriptBytes, _script.CommandOrdinal).CaptureState();
        token.ThrowIfCancellationRequested();
        _script = script;
        _artwork = result.State;
        return new ArtworkCallResult(CaptureState(), result);
    }

    private void ValidateAliases(GbcThps1SpriteSequencer.Snapshot script,
        GbcThps1SpriteArtService.Snapshot artwork)
    {
        foreach (var address in SharedGlobalAddresses)
        {
            if (script.ReadGlobal(address) != artwork.ReadNative(address))
            {
                throw new ArgumentException($"THPS1 script and artwork views disagree at native address {address:X4}");
            }
        }

        if (FixedOwnerSlot is { } owner && script.NativeBytes[4] != artwork.NativeControl[167 + owner])
        {
            throw new ArgumentException("THPS1 script and fixed artwork owner disagree on their shared frame byte");
        }
    }

    public sealed record ScriptCallResult(Snapshot State, GbcThps1SpriteSequencer.OperationResult Script);
    public sealed record ArtworkCallResult(Snapshot State, GbcThps1SpriteArtService.OperationResult Artwork);

    public sealed class Snapshot
    {
        internal Snapshot(ushort objectAddress, GbcThps1SpriteSequencer.Snapshot script,
            GbcThps1SpriteArtService.Snapshot artwork)
        {
            ObjectAddress = objectAddress;
            Script = script;
            Artwork = artwork;
        }

        public ushort ObjectAddress { get; }
        public GbcThps1SpriteSequencer.Snapshot Script { get; }
        public GbcThps1SpriteArtService.Snapshot Artwork { get; }
    }
}
