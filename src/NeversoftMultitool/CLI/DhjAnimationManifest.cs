using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record DhjAnimationManifest(
    int SchemaVersion,
    string ModelSource,
    string ModelSha256,
    byte[] OriginalModel,
    MascotCapsuleModel Model,
    string ActionSource,
    string ActionSha256,
    byte[] OriginalAction,
    MascotCapsuleActionTable Action,
    int SelectedAction,
    uint InitialPatternMask,
    IReadOnlyDictionary<string, string> SourceClassSha256,
    string TimingPolicy,
    string RuntimeLimits,
    string MaterialPolicy,
    string? TextureSource,
    string? TextureSha256,
    byte[]? OriginalTexture,
    int? TextureWidth,
    int? TextureHeight,
    DhjAnimationTimeline Timeline,
    IReadOnlyList<DhjPoseRecord> Poses);
