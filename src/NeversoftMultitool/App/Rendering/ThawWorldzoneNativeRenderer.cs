// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using Microsoft.UI.Dispatching;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.WinUI.Direct3D12;
using Slfx77.Multitool.WinUI.Rendering;

namespace NeversoftMultitool.Rendering;

/// <summary>Prepares the most recent camera request off the UI thread and presents through Shared's frame owner.</summary>
internal sealed class ThawWorldzoneNativeRenderer : INativeViewportRenderer
{
    private readonly Ps2RasterFrameSource _scene;
    private readonly DispatcherQueue _dispatcher;
    private readonly Func<float, int, int, ViewPose?> _advanceCamera;
    private readonly Func<bool> _cameraIsMoving;
    private readonly CancellationTokenSource _lifetime;
    private readonly CancellationToken _token;
    private readonly ThawWorldzoneNativePipelines _pipelines = new();
    private readonly ThawWorldzoneGpuFrameStorage[] _frameStorage = [new(), new()];
    private Direct3D12RenderContext? _context;
    private ThawWorldzoneNativeBuffers? _buffers;
    private FrameRequest? _latest;
    private FrameRequest? _building;
    private PreparedFrame? _prepared;
    private FrameRequest? _presented;
    private Task _preparation = Task.CompletedTask;
    private long? _animationTick;
    private double _animationMilliseconds;
    private bool _closed;
    private bool _pipelinesDisposed;
    private OriginalHardwareLook _originalHardware = OriginalHardwareLook.Default;

    internal ThawWorldzoneNativeRenderer(Ps2RasterFrameSource scene, DispatcherQueue dispatcher,
        Func<float, int, int, ViewPose?> advanceCamera, Func<bool> cameraIsMoving, CancellationToken sourceCancellation)
    {
        _scene = scene;
        _dispatcher = dispatcher;
        _advanceCamera = advanceCamera;
        _cameraIsMoving = cameraIsMoving;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(sourceCancellation);
        _token = _lifetime.Token;
    }

    internal Exception? Failure { get; private set; }
    internal ViewPose? LastPresentedView => _presented?.View;
    internal void SuspendAnimation() => _animationTick = null;

    /// <summary>
    ///     Gets or sets the original hardware's limits this renderer copies: of them, a PS2 zone has reduced colours. A
    ///     change records the prepared frame again at the next frame the viewport asks for.
    /// </summary>
    internal OriginalHardwareLook OriginalHardware
    {
        get => _originalHardware;
        set
        {
            if (_originalHardware != value)
            {
                _originalHardware = value;
                _presented = null;
            }
        }
    }

    internal void StopPreparation()
    {
        if (!_closed)
        {
            _lifetime.Cancel();
        }
    }

    internal Task DrainPreparationAsync() => _preparation;

    public NativeViewportRenderState State
    {
        get
        {
            if (_closed || _token.IsCancellationRequested)
            {
                return NativeViewportRenderState.Empty;
            }

            if (Failure is not null)
            {
                return NativeViewportRenderState.Faulted;
            }

            return _context is null ? NativeViewportRenderState.Preparing : NativeViewportRenderState.Ready;
        }
    }

    public bool RequiresContinuousFrames => State == NativeViewportRenderState.Ready &&
        (_scene.HasAnimatedUv || _cameraIsMoving());

    public event EventHandler? StateChanged;

    public void Initialize(INativeViewportGraphicsLease graphics)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        _token.ThrowIfCancellationRequested();
        var context = Direct3D12RenderContext.FromLease(graphics);
        context.Prepare(this, static (in Direct3D12PreparationContext preparation, ThawWorldzoneNativeRenderer self) =>
        {
            self._pipelines.Initialize(preparation.Device, self._token);
            self._buffers = new ThawWorldzoneNativeBuffers(preparation.Device, self._scene.TextureBytes);
        }, _token);
        _context = context;
    }

    public bool Render(INativeViewportSurface surface, in NativeViewportFrame frame)
    {
        if (State != NativeViewportRenderState.Ready || _context is not { } context)
        {
            return false;
        }

        var width = checked((int)surface.PixelWidth);
        var height = checked((int)surface.PixelHeight);
        if (_advanceCamera(frame.DeltaSeconds, width, height) is not { } view)
        {
            return false;
        }

        var request = new FrameRequest(frame.Generation, view with { Width = width, Height = height },
            AnimationTime(frame.Timestamp));
        _latest = request;
        StartPreparation();
        if (_prepared is not { } prepared || !prepared.Request.MatchesSurface(request) || _presented == prepared.Request)
        {
            return false;
        }

        var presented = context.Render(surface, in frame, (Owner: this, Frame: prepared.Geometry),
            static (in Direct3D12FrameContext recording, (ThawWorldzoneNativeRenderer Owner, ThawWorldzoneGpuFrame Frame) work) =>
            {
                var buffers = work.Owner._buffers!;
                var upload = buffers.Write(in recording, work.Frame);
                work.Owner._pipelines.Record(in recording, work.Frame, buffers.Texture,
                    upload.Triangles, upload.Draws, upload.Tiles, upload.Pixels,
                    work.Owner._originalHardware.ReducedColors);
            }, _token);
        if (presented)
        {
            _presented = prepared.Request;
        }

        return presented;
    }

    private uint AnimationTime(long timestamp)
    {
        if (!_scene.HasAnimatedUv)
        {
            return 0;
        }

        if (_animationTick is { } previous)
        {
            _animationMilliseconds += Stopwatch.GetElapsedTime(previous, timestamp).TotalMilliseconds;
        }
        _animationTick = timestamp;
        return unchecked((uint)(long)_animationMilliseconds);
    }

    private void StartPreparation()
    {
        if (_building is not null || _latest is not { } latest || _prepared?.Request == latest)
        {
            return;
        }

        _building = latest;
        // The UI uploads the published slot synchronously. The worker owns the other slot
        // until CompletePreparation publishes it on this same dispatcher.
        var storageIndex = _prepared?.StorageIndex == 0 ? 1 : 0;
        _preparation = PrepareAsync(latest, storageIndex);
    }

    private async Task PrepareAsync(FrameRequest request, int storageIndex)
    {
        ThawWorldzoneGpuFrame? geometry = null;
        Exception? failure = null;
        try
        {
            geometry = await Task.Run(() => _scene.BuildFrame(request.View,
                request.GameTimeMilliseconds, _frameStorage[storageIndex], _token), _token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        _dispatcher.TryEnqueue(() => CompletePreparation(request, storageIndex, geometry, failure));
    }

    private void CompletePreparation(FrameRequest request, int storageIndex, ThawWorldzoneGpuFrame? geometry, Exception? failure)
    {
        if (_closed || _token.IsCancellationRequested || _building != request)
        {
            return;
        }

        _building = null;
        if (_latest is { } latest && request.MatchesSurface(latest))
        {
            // A camera move can queue a newer request while this GPU input is being prepared.
            // The same surface generation can present the completed view while the next one is built.
            _prepared = geometry is null ? null : new PreparedFrame(request, geometry, storageIndex);
            Failure = failure;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (!_closed)
        {
            _closed = true;
            _lifetime.Cancel();
            _lifetime.Dispose();
            _latest = null;
            _prepared = null;
        }

        // NativeViewportSession has retired the last submitted frame before this call.
        _buffers?.Dispose();
        _buffers = null;
        if (!_pipelinesDisposed)
        {
            _pipelines.Dispose();
            _pipelinesDisposed = true;
        }
    }

    private readonly record struct FrameRequest(long Generation, ViewPose View, uint GameTimeMilliseconds)
    {
        internal bool MatchesSurface(FrameRequest other) => Generation == other.Generation &&
            View.Width == other.View.Width && View.Height == other.View.Height;
    }

    private sealed record PreparedFrame(FrameRequest Request, ThawWorldzoneGpuFrame Geometry, int StorageIndex);
}
