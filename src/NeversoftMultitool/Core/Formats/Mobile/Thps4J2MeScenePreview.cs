namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record Thps4J2MeScenePreview(
    int SceneIndex,
    string BackgroundName,
    int Facing,
    int Sequence,
    int Step,
    IReadOnlyList<int> SequenceFrames,
    int SpriteIndex,
    int SourceX,
    int BoxX,
    int BoxY,
    int DrawX,
    int DrawY,
    int SpriteWidth,
    int SpriteHeight,
    byte[] Background,
    byte[] Rider,
    byte[] Composite);
