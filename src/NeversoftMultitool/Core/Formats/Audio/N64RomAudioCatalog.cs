using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Security.Cryptography;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.N64;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     One owned, executable-validated ROM snapshot. Enumeration resolves only metadata and
///     render plans; PCM is decoded on demand. This is isolated BFX/fixed-cue playback, not
///     a music sequencer or an emulation of live game state.
/// </summary>
internal sealed class N64RomAudioCatalog
{
    internal const int MinimumSampleRate = 1;
    internal const int MaximumSampleRate = 192_000;
    private readonly N64SoundToolsBank _bank;
    private readonly N64CompiledSfxAliasMap? _compiledAliasMap;
    private readonly N64SfxCueBankSource[] _cueBanks;
    private readonly Dictionary<N64RomAudioEntryId, N64RomAudioEntry> _entries = [];
    private readonly N64SoundToolsFxBank _fxBank;
    private readonly byte[] _fxData;

    private readonly Lock _gate = new();
    private readonly Dictionary<(int Effect, byte Scale), PreparedPlayback> _plans = [];
    private readonly byte[] _pointerData;
    private readonly byte[] _waveData;
    private IReadOnlyList<N64RomAudioEntry>? _catalog;

    private N64RomAudioCatalog(N64RomAudioIdentity identity, byte[] pointerData,
        byte[] waveData, byte[] fxData, IReadOnlyList<N64SfxCueBankSource> cueBanks,
        N64CompiledSfxAliasMap? compiledAliasMap, string? cueMapError = null)
    {
        Identity = identity;
        _pointerData = pointerData;
        _waveData = waveData;
        _fxData = fxData;
        _bank = N64SoundToolsBank.Parse(pointerData, waveData);
        _fxBank = N64SoundToolsFxBank.Parse(fxData, _bank.PointerBank);
        _cueBanks = cueBanks.OrderBy(static bank => bank.Source, StringComparer.Ordinal).ToArray();
        _compiledAliasMap = compiledAliasMap;
        CueMapUnavailableReason = cueMapError;
    }

    public N64RomAudioIdentity Identity { get; }
    public bool HasPinnedCueMap => _compiledAliasMap != null;
    public string? CueMapUnavailableReason { get; }

    public int EffectCount => _fxBank.EffectCount;

    public static N64RomAudioCatalog Open(string romPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return OpenOwned(File.ReadAllBytes(romPath), cancellationToken);
    }

    public static N64RomAudioCatalog Open(ReadOnlySpan<byte> rom, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return OpenOwned(rom.ToArray(), cancellationToken);
    }

    /// <summary>Reads one owned ROM array from the original asset cursor before running the unchanged catalog parser.</summary>
    /// <param name="source">The borrowed original ROM occurrence; its source or archive lease remains caller-owned.</param>
    /// <param name="cancellationToken">Cancels opening, bounded reads, retirement and existing parser boundaries.</param>
    /// <returns>The executable-validated catalog after the original cursor and any forward-only snapshot have retired.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="IOException">Source access, truncated input, the managed-array limit or owned-input retirement fails.</exception>
    /// <exception cref="NotSupportedException">A forward-only input exceeds the managed-array limit.</exception>
    /// <exception cref="InvalidDataException">The existing ROM or audio parser rejects the completely read input.</exception>
    /// <exception cref="OperationCanceledException">The request or original source read is canceled.</exception>
    /// <remarks>
    /// The existing carver requires random access, so one complete ROM array remains necessary. Stream-backed
    /// sources avoid ReadBytes followed by the span overload's second complete array. Seekable inputs borrow
    /// their remaining range; forward-only inputs use Shared's bounded disk snapshot and 64 KiB copy scratch.
    /// Legacy byte-only or compressed OpenRead implementations may still materialize their own payload.
    /// Complete input reads and original-cursor retirement precede parsing, preserving that admission boundary.
    /// </remarks>
    public static N64RomAudioCatalog Open(AssetSource source, CancellationToken cancellationToken = default)
    {
        var rom = AudioSourceInput.Execute(source, input =>
        {
            var bytes = new byte[checked((int)input.Length)];
            var offset = 0;
            while (offset < bytes.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = input.Read(bytes.AsSpan(offset, Math.Min(64 * 1024, bytes.Length - offset)));
                if (count == 0)
                {
                    throw new EndOfStreamException("The N64 ROM ended before its admitted extent.");
                }
                offset += count;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return bytes;
        }, Array.MaxLength, cancellationToken);
        return OpenOwned(rom, cancellationToken);
    }

    private static N64RomAudioCatalog OpenOwned(byte[] rom, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var magic = rom.Length >= 4 ? BinaryPrimitives.ReadUInt32BigEndian(rom) : 0;
        if (magic != 0x80371240)
        {
            throw new InvalidDataException(magic switch
            {
                0x37804012 => "N64 ROM (byteswapped .v64 — re-dump as .z64)",
                0x40123780 => "N64 ROM (little-endian .n64 — re-dump as .z64)",
                _ => "N64 audio requires a supported big-endian .z64 ROM, not a standalone audio file"
            });
        }

        if (!N64RomArchive.TryReadMasterDirectory(rom, out _, out _, out var bootTable))
        {
            throw new InvalidDataException("the ROM has no supported Edge of Reality master asset directory");
        }

        var boot = N64RomArchive.ExtractTable(rom, bootTable);
        var runtime = N64SoundToolsRuntimeProfileResolver.Resolve(rom, boot);
        cancellationToken.ThrowIfCancellationRequested();
        // The current carver has no cancellation parameter. Observe cancellation at its
        // boundaries and throughout the following selectors, never publish a partial catalog.
        if (!N64AssetCarver.TryCarve(rom, out var assets))
        {
            throw new InvalidDataException("the ROM has no supported Edge of Reality master asset directory");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var wave = N64RomAudioSelectors.SelectWavePair(assets, cancellationToken);
        var fx = N64RomAudioSelectors.SelectFxSources(assets, cancellationToken);
        if (!wave.PointerData.AsSpan().SequenceEqual(fx.PointerData))
        {
            throw new InvalidDataException("ROM wave and BFX selectors did not resolve the same PTR bank");
        }

        var cues = N64RomAudioSelectors.SelectCueBanks(assets, cancellationToken);
        N64CompiledSfxAliasMap? map = null;
        string? cueMapError = null;
        try
        {
            N64CompiledSfxAliasMapResolver.TryResolve(boot, fx.FxBank.EffectCount, out map);
        }
        catch (InvalidDataException ex)
        {
            // Cue-map damage does not remove the old independently validated BFX route.
            // It does prevent every cue from acquiring a fabricated reference target.
            cueMapError = ex.Message;
        }

        var identity = new N64RomAudioIdentity(Convert.ToHexString(SHA256.HashData(rom)),
            rom.Length, runtime, wave.PointerSource, wave.WaveSource, fx.FxBankSource);
        cancellationToken.ThrowIfCancellationRequested();
        var catalog = new N64RomAudioCatalog(identity, wave.PointerData, wave.WaveData, fx.FxBankData,
            cues, map, cueMapError);
        cancellationToken.ThrowIfCancellationRequested();
        return catalog;
    }

    /// <summary>
    ///     Internal deterministic-test seam for already validated provenance. Public opening
    ///     never uses caller-supplied runtime evidence. All mutable input buffers are detached.
    /// </summary>
    internal static N64RomAudioCatalog CreateForValidatedSources(N64RomAudioIdentity identity,
        byte[] pointerData, byte[] waveData, byte[] fxData,
        IReadOnlyList<N64SfxCueBankSource> cueBanks, N64CompiledSfxAliasMap? compiledAliasMap = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(cueBanks);
        var cues = new List<N64SfxCueBankSource>();
        foreach (var cue in cueBanks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            cues.Add(cue with { Bank = CopyCueBank(cue.Bank) });
        }

        var map = compiledAliasMap == null
            ? null
            : compiledAliasMap with
            {
                StaticTableRaw = compiledAliasMap.StaticTableRaw.ToArray(),
                AllowedRoutingFlagsRaw = compiledAliasMap.AllowedRoutingFlagsRaw?.ToFrozenSet(),
                PinnedEvidenceRanges = compiledAliasMap.PinnedEvidenceRanges.ToArray(),
                ContextualResolutions = compiledAliasMap.ContextualResolutions.ToFrozenDictionary(),
                DynamicOverrideRules = compiledAliasMap.DynamicOverrideRules.ToFrozenDictionary(),
                DynamicTargetRules = compiledAliasMap.DynamicTargetRules.ToFrozenDictionary()
            };
        var result = new N64RomAudioCatalog(identity, pointerData.ToArray(), waveData.ToArray(),
            fxData.ToArray(), cues, map);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    public IReadOnlyList<N64RomAudioEntry> Enumerate(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_catalog != null)
            {
                return _catalog;
            }

            var rows = new List<N64RomAudioEntry>();
            for (var index = 0; index < EffectCount; index++)
            {
                rows.Add(GetEffect(index, cancellationToken));
            }

            foreach (var bank in _cueBanks)
            {
                for (var index = 0; index < bank.Bank.Records.Count; index++)
                {
                    rows.Add(GetCue(bank.Source, index, cancellationToken));
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            return _catalog = Array.AsReadOnly(rows.ToArray());
        }
    }

    public N64RomAudioEntry GetEffect(int index, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if ((uint)index >= (uint)EffectCount)
        {
            throw new InvalidDataException($"Sound Tools effect index {index} is outside 0..{EffectCount - 1}");
        }

        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = new N64RomAudioEntryId(Identity.RomSha256, N64RomAudioEntryKind.Effect, index);
            if (_entries.TryGetValue(id, out var entry))
            {
                return entry;
            }

            var plan = Prepare(index, N64SoundToolsEffectControlTimelineResolver.DefaultEffectScale, cancellationToken);
            entry = MakeEntry(id, $"BFX effect {index}", plan, index, null,
                $"effects/effect_{index:D4}.wav");
            _entries.Add(id, entry);
            return entry;
        }
    }

    public N64RomAudioEntry GetCue(string exactSource, int index, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var bankOrdinal = FindCueBank(exactSource);
        var bank = _cueBanks[bankOrdinal].Bank;
        if ((uint)index >= (uint)bank.Records.Count)
        {
            throw new InvalidDataException(
                $"cue record index {index} is outside 0..{bank.Records.Count - 1} for {exactSource}");
        }

        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = new N64RomAudioEntryId(Identity.RomSha256, N64RomAudioEntryKind.Cue, index, exactSource);
            if (_entries.TryGetValue(id, out var entry))
            {
                return entry;
            }

            N64SfxCueReferencePlayback? cue = null;
            PreparedPlayback plan;
            if (_compiledAliasMap == null)
            {
                plan = new PreparedPlayback(null, null, CueMapUnavailableReason == null
                        ? N64RomAudioEntryStatus.NoPinnedCueMap
                        : N64RomAudioEntryStatus.Invalid,
                    CueMapUnavailableReason ??
                    "cue playback requires a ROM with an exact executable-pinned cue alias map");
            }
            else
            {
                try
                {
                    cue = N64SfxCueReferencePlaybackResolver.Resolve(exactSource, bank, index, _compiledAliasMap);
                    if (cue.IsRenderable)
                    {
                        plan = Prepare(cue.RequireEffectIndex(), cue.EffectScaleOverride ??
                                                                 N64SoundToolsEffectControlTimelineResolver
                                                                     .DefaultEffectScale, cancellationToken);
                    }
                    else
                    {
                        var status = cue.AliasResolution.Status switch
                        {
                            N64CompiledSfxAliasMapResolver.ExplicitlyUnmappedStatus => N64RomAudioEntryStatus
                                .ExplicitNoPlay,
                            N64CompiledSfxAliasMapResolver.DynamicOverrideStatus => N64RomAudioEntryStatus
                                .RuntimeStateRequired,
                            N64CompiledSfxAliasMapResolver.OutsidePinnedTableStatus => N64RomAudioEntryStatus
                                .OutsidePinnedTable,
                            _ => N64RomAudioEntryStatus.Invalid
                        };
                        string reason;
                        try
                        {
                            cue.RequireEffectIndex();
                            reason = "unsupported cue reference";
                        }
                        catch (InvalidDataException ex)
                        {
                            reason = ex.Message;
                        }

                        plan = new PreparedPlayback(null, null, status, reason);
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
                {
                    plan = new PreparedPlayback(null, null, N64RomAudioEntryStatus.Invalid, ex.Message);
                }
            }

            entry = MakeEntry(id, $"Cue {exactSource} record {index}", plan, cue?.AliasResolution.EffectIndex,
                    cue, $"cues/bank_{bankOrdinal:D3}/record_{index:D4}.wav") with
            {
                CueBankSha256 = bank.SerializedSha256,
                CueAliasRaw = bank.Records[index].AliasRaw
            };
            _entries.Add(id, entry);
            return entry;
        }
    }

    public N64RomAudioRenderResult Render(N64RomAudioEntryId id, CancellationToken cancellationToken = default)
    {
        var prepared = PrepareRender(id, cancellationToken);
        var decoded = N64AdpcmDecoder.Decode(prepared.EncodedMono.Span, prepared.Playback.PointerWave.Book);
        cancellationToken.ThrowIfCancellationRequested();
        var rendered = N64SoundToolsEffectPcmRenderer.RenderPrepared(decoded, prepared.Playback,
            prepared.Plan, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return new N64RomAudioRenderResult(prepared.Entry, prepared.Playback, rendered,
            prepared.CueReference, prepared.WavLoop);
    }

    /// <summary>Completes original selection, fresh metadata, complete encoded validation and render-plan admission before output.</summary>
    internal N64RomAudioPreparedRender PrepareRender(N64RomAudioEntryId id,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(id.RomSha256, Identity.RomSha256, StringComparison.Ordinal))
        {
            throw new InvalidDataException("N64 audio selection belongs to a different ROM snapshot");
        }

        var entry = id.Kind switch
        {
            N64RomAudioEntryKind.Effect when id.CueSource == null => GetEffect(id.Index, cancellationToken),
            N64RomAudioEntryKind.Cue when id.CueSource != null => GetCue(id.CueSource, id.Index, cancellationToken),
            _ => throw new InvalidDataException("invalid typed N64 audio selection")
        };
        if (!entry.IsPlayable)
        {
            throw new InvalidDataException(entry.UnavailableReason ?? "N64 audio selection is not playable");
        }

        // Results expose the existing rich metadata records. Use fresh parsed metadata so
        // mutating a returned predictor book or cue byte array cannot change this snapshot.
        var pointer = N64SoundToolsBank.ParsePointer(_pointerData);
        var fx = N64SoundToolsFxBank.Parse(_fxData, pointer);
        var cue = id.Kind == N64RomAudioEntryKind.Cue
            ? N64SfxCueReferencePlaybackResolver.Resolve(id.CueSource!,
                CopyCueBank(_cueBanks[FindCueBank(id.CueSource!)].Bank), id.Index, _compiledAliasMap!)
            : null;
        var playback = N64SoundToolsEffectPlaybackResolver.Resolve(fx, pointer, entry.EffectIndex!.Value,
            Identity.RuntimeProfile.MixerProfile.AiFrequencyReturnHz,
            cue?.EffectScaleOverride ?? N64SoundToolsEffectControlTimelineResolver.DefaultEffectScale);
        var wave = playback.PointerWave;
        cancellationToken.ThrowIfCancellationRequested();
        // The immutable catalog owns this slice for the entire synchronous consumer. Check all
        // frame headers, including tails a finite effect will never play, before its publisher runs.
        var encoded = _waveData.AsMemory((int)wave.WaveBase, (int)wave.WaveLength);
        var decodedFrames = N64AdpcmDecoder.ValidateEncodedFrames(encoded.Span, wave.Book, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var plan = N64SoundToolsEffectPcmRenderer.Prepare(decodedFrames, playback, cancellationToken);
        Pcm16WavLoop? wavLoop = plan.Loop is { } loop
            ? new Pcm16WavLoop(checked((uint)loop.StartSampleFrame), checked((uint)(loop.EndSampleFrameExclusive - 1)),
                0)
            : null;
        cancellationToken.ThrowIfCancellationRequested();
        return new N64RomAudioPreparedRender(entry, playback, encoded, decodedFrames, plan, cue, wavLoop);
    }

    private int FindCueBank(string exactSource)
    {
        var matches = 0;
        var matchingIndex = -1;
        for (var index = 0; index < _cueBanks.Length; index++)
        {
            if (!string.Equals(_cueBanks[index].Source, exactSource, StringComparison.Ordinal))
            {
                continue;
            }

            matches++;
            matchingIndex = index;
        }

        if (matches == 1)
        {
            return matchingIndex;
        }

        throw new InvalidDataException(
            $"--cue-bank must exactly match one carved cue source reported by n64-sfx-inspect; found {matches} matches for {exactSource}");
    }

    private PreparedPlayback Prepare(int effectIndex, byte scale, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = (effectIndex, scale);
        if (_plans.TryGetValue(key, out var cached))
        {
            return cached;
        }

        N64SoundToolsEffectPlayback? playback = null;
        PreparedPlayback result;
        try
        {
            if ((uint)effectIndex >= (uint)EffectCount)
            {
                throw new InvalidDataException(
                    $"Sound Tools effect index {effectIndex} is outside 0..{EffectCount - 1}");
            }

            var component = _fxBank.Components[effectIndex];
            if (N64SoundToolsFxInitialWaveResolver.Resolve(_fxBank, _bank.PointerBank, component) == null)
            {
                result = Unsupported($"Sound Tools effect {effectIndex} has no proven initial-wave binding");
            }
            else if (N64SoundToolsFxInitialEventResolver.Resolve(_fxBank, _bank.PointerBank, component) is not { } note)
            {
                result = Unsupported($"Sound Tools effect {effectIndex} has no proven initial note event");
            }
            else if (N64SoundToolsFxContinuationResolver.Resolve(_fxBank, _bank.PointerBank, component) == null)
            {
                result = Unsupported($"Sound Tools effect {effectIndex} has an unresolved continuation");
            }
            else if (note.NoteKind != N64SoundToolsFxInitialEventResolver.NoteKind)
            {
                result = Unsupported($"Sound Tools effect {effectIndex} begins with a rest, not a playable note");
            }
            else
            {
                playback = N64SoundToolsEffectPlaybackResolver.Resolve(_fxBank, _bank.PointerBank, effectIndex,
                    Identity.RuntimeProfile.MixerProfile.AiFrequencyReturnHz, scale);
                if (playback.VelocitySilencedByPitchLimit)
                {
                    result = new PreparedPlayback(playback, null, N64RomAudioEntryStatus.PitchLimitSilenced,
                        $"Sound Tools effect {effectIndex} exceeds the runtime 2.0 pitch-ratio limit and is silenced");
                }
                else if (playback.NearestWavRateHz is < MinimumSampleRate or > MaximumSampleRate)
                {
                    result = new PreparedPlayback(playback, null, N64RomAudioEntryStatus.OutputLimit,
                        $"resolved WAV playback rate {playback.NearestWavRateHz} Hz is outside the CLI policy range {MinimumSampleRate}..{MaximumSampleRate}");
                }
                else if (playback.PointerWave.Loop is { CountRaw: not uint.MaxValue } storedLoop)
                {
                    result = new PreparedPlayback(playback, null, N64RomAudioEntryStatus.UnsupportedPlayback,
                        $"PTR wave {playback.PointerWave.Index} has finite ALADPCM loop count 0x{storedLoop.CountRaw:X8}; source-exact offline materialization is not proven");
                }
                else
                {
                    var decodedFrames = checked((int)(playback.PointerWave.WaveLength /
                        N64AdpcmDecoder.FrameSize * N64AdpcmDecoder.SamplesPerFrame));
                    var plan = N64SoundToolsEffectPcmRenderer.CreatePlan(playback, decodedFrames);
                    try
                    {
                        ValidateRenderedWavBounds(plan.OutputSampleFrameCount, playback.NearestWavRateHz, 2,
                            plan.Loop != null);
                        result = new PreparedPlayback(playback, plan, N64RomAudioEntryStatus.Playable, null);
                    }
                    catch (InvalidDataException ex)
                    {
                        result = new PreparedPlayback(playback, plan, N64RomAudioEntryStatus.OutputLimit, ex.Message);
                    }
                }
            }
        }
        catch (OverflowException ex)
        {
            result = new PreparedPlayback(playback, null, N64RomAudioEntryStatus.OutputLimit, ex.Message);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        {
            result = new PreparedPlayback(playback, null, N64RomAudioEntryStatus.Invalid, ex.Message);
        }

        cancellationToken.ThrowIfCancellationRequested();
        _plans.Add(key, result);
        return result;
    }

    private static PreparedPlayback Unsupported(string reason)
    {
        return new PreparedPlayback(null, null, N64RomAudioEntryStatus.UnsupportedPlayback, reason);
    }

    private static N64RomAudioEntry MakeEntry(N64RomAudioEntryId id, string name, PreparedPlayback prepared,
        int? effectIndex, N64SfxCueReferencePlayback? cue, string relativePath)
    {
        return new N64RomAudioEntry(id, name, prepared.Status, prepared.Reason, cue?.EffectScaleOverride == 0,
            prepared.Playback?.NearestWavRateHz ?? 0, prepared.Plan?.OutputSampleFrameCount ?? 0,
            checked((int)(prepared.Playback?.PointerWave.WaveLength ?? 0)), prepared.Playback == null ? 0 : 2,
            effectIndex, prepared.Playback?.PointerWaveIndex, cue?.CueBankSha256, cue?.Cue.AliasRaw,
            cue?.AliasResolution.Status, relativePath);
    }

    internal static void ValidateRenderedWavBounds(int sampleFrameCount, int sampleRate, int channels, bool hasLoop)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sampleFrameCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        var interleavedSamples = checked((long)sampleFrameCount * channels);
        var dataSize = checked(interleavedSamples * sizeof(short));
        var riffSize = checked(36L + dataSize + (hasLoop ? 68L : 0L));
        var blockAlign = checked(channels * sizeof(short));
        _ = checked((long)sampleRate * blockAlign);
        if (interleavedSamples > Array.MaxLength || dataSize > Array.MaxLength ||
            riffSize > int.MaxValue)
        {
            throw new InvalidDataException("rendered PCM16 effect exceeds the supported RIFF/array size");
        }
    }

    private static N64SfxCueBank CopyCueBank(N64SfxCueBank bank)
    {
        var data = new byte[checked(bank.Records.Count * N64SfxCueBank.RecordSize + N64SfxCueBank.TerminatorSize)];
        for (var index = 0; index < bank.Records.Count; index++)
        {
            var raw = bank.Records[index].RecordRaw;
            if (raw.Count != N64SfxCueBank.RecordSize)
            {
                throw new InvalidDataException("N64 cue snapshot has an incomplete raw record");
            }

            for (var byteIndex = 0; byteIndex < raw.Count; byteIndex++)
            {
                data[index * N64SfxCueBank.RecordSize + byteIndex] = raw[byteIndex];
            }
        }

        if (bank.TerminatorRaw.Count != N64SfxCueBank.TerminatorSize)
        {
            throw new InvalidDataException("N64 cue snapshot has an incomplete terminator");
        }

        for (var index = 0; index < N64SfxCueBank.TerminatorSize; index++)
        {
            data[data.Length - N64SfxCueBank.TerminatorSize + index] = bank.TerminatorRaw[index];
        }

        var copy = N64SfxCueBank.Parse(data);
        if (copy.SerializedSize != bank.SerializedSize || copy.SerializedSha256 != bank.SerializedSha256)
        {
            throw new InvalidDataException("N64 cue snapshot does not match its serialized identity");
        }

        return copy;
    }

    private sealed record PreparedPlayback(
        N64SoundToolsEffectPlayback? Playback,
        N64SoundToolsEffectRenderPlan? Plan,
        N64RomAudioEntryStatus Status,
        string? Reason);
}
