namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     One exact cue-to-compiled-target resolution. <see cref="RequireEffectIndex" />
///     fails closed unless the executable-pinned outcome is a single static
///     BFX effect.
/// </summary>
internal sealed record N64SfxCueReferencePlayback(
    string CueSource,
    string CueBankSha256,
    N64SfxCueRecord Cue,
    N64CompiledSfxAliasResolution AliasResolution,
    string Basis,
    string Fidelity,
    string AppliedCueFields,
    string UnappliedCueFields,
    byte? EffectScaleOverride,
    string CueVolumeApplicationBasis)
{
    public bool IsRenderable =>
        AliasResolution.Status == N64CompiledSfxAliasMapResolver.ResolvedStatus &&
        AliasResolution.EffectIndex.HasValue;

    public int RequireEffectIndex()
    {
        if (IsRenderable)
        {
            return AliasResolution.EffectIndex!.Value;
        }

        var identity =
            $"cue {CueSource} record {Cue.Index} alias 0x{Cue.AliasRaw:X8}";
        return AliasResolution.Status switch
        {
            N64CompiledSfxAliasMapResolver.ExplicitlyUnmappedStatus =>
                throw new InvalidDataException(
                    $"{identity} is an executable-pinned explicit no-play target"),
            N64CompiledSfxAliasMapResolver.DynamicOverrideStatus =>
                throw new InvalidDataException(
                    $"{identity} depends on live executable state and has no single " +
                    "reference-render target"),
            N64CompiledSfxAliasMapResolver.OutsidePinnedTableStatus =>
                throw new InvalidDataException(
                    $"{identity} is outside the executable-pinned alias table"),
            _ => throw new InvalidDataException(
                $"{identity} has unsupported compiled resolution status " +
                $"{AliasResolution.Status}")
        };
    }
}
