namespace NeversoftMultitool.Core.Rendering;

/// <summary>Builds ordered PS2 frames without coupling the renderer's resource lifetime to one game.</summary>
internal sealed class Ps2RasterFrameSource
{
    private readonly ThawWorldzoneGpuScene? _worldzone;

    internal Ps2RasterFrameSource(ThawWorldzoneGpuScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _worldzone = scene;
        TextureBytes = scene.TextureBytes;
        HasAnimatedUv = scene.HasAnimatedUv;
    }

    internal Ps2RasterFrameSource(RwBspGpuScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        RenderWare = scene;
        TextureBytes = scene.TextureBytes;
        HasAnimatedUv = scene.HasAnimatedUv;
    }

    internal ReadOnlyMemory<byte> TextureBytes { get; }
    internal bool HasAnimatedUv { get; }
    internal RwBspGpuScene? RenderWare { get; }

    /// <summary>The result borrows storage until its upload ends; the caller owns storage reuse.</summary>
    internal ThawWorldzoneGpuFrame BuildFrame(ViewPose pose, uint gameTimeMilliseconds,
        ThawWorldzoneGpuFrameStorage storage, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(storage);
        token.ThrowIfCancellationRequested();
        return _worldzone is { } worldzone
            ? worldzone.BuildFrame(new ThawWorldzonePerspective(pose), gameTimeMilliseconds, storage, token)
            : RenderWare!.BuildFrame(RwBspRasterCamera.FromViewPose(pose), unchecked((int)gameTimeMilliseconds), storage, token);
    }
}
