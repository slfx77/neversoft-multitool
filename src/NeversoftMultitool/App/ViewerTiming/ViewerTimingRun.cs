// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;

namespace NeversoftMultitool;

/// <summary>Runs every file's viewer-timing phases in one native view and writes their rows.</summary>
/// <remarks>
///     Runs on the window's UI thread. Each file is scanned once and prepared for each adoption with the Models
///     tab's own preparation, presentation and playback calls. The first failure writes that phase's failure row
///     and stops the run. Each original file stays open until the window has retired the view.
/// </remarks>
internal sealed class ViewerTimingRun
{
    /// <summary>How many composition ticks a state capture waits for a current presented frame.</summary>
    private const int CaptureAttempts = 60;

    private readonly List<NativeSceneAdoptionTiming> _adoptions = [];
    private readonly List<MediaInputOwner> _inputs = [];
    private readonly NativeScenePresenter _presenter;
    private readonly ViewerTimingStartup _startup;
    private readonly NativeSceneView _view;
    private int _adoptionsBegun;
    private TaskCompletionSource? _adoptionSignal;

    /// <summary>Borrows the window's presenter and view for one run.</summary>
    /// <param name="startup">The plan, and where the run reports rows and failures.</param>
    /// <param name="presenter">The Models tab's presenter type, bound to the window's native preview.</param>
    /// <param name="view">The presenter's native view.</param>
    internal ViewerTimingRun(ViewerTimingStartup startup, NativeScenePresenter presenter, NativeSceneView view)
    {
        _startup = startup;
        _presenter = presenter;
        _view = view;
    }

    /// <summary>Runs every file in order until the last row is written or a phase fails.</summary>
    /// <param name="token">Ends the run at the deadline or when the window is asked to close.</param>
    /// <returns>Completion after the output is closed; failures are recorded on the startup, not thrown.</returns>
    internal async Task RunAsync(CancellationToken token)
    {
        var plan = _startup.Plan;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        Action<object, BrowserSnapshot?, long, Exception> presentationFailed = (_, _, _, failure) =>
        {
            _startup.Fail(failure);
            stop.Cancel();
        };
        Directory.CreateDirectory(Path.GetDirectoryName(plan.JsonPath)!);
        await using var writer = new StreamWriter(plan.JsonPath, false, new UTF8Encoding(false));
        writer.NewLine = "\n";
        _view.AdoptionTimed += OnAdoptionTimed;
        _presenter.PresentationFailed += presentationFailed;
        try
        {
            foreach (var file in plan.Files)
            {
                if (!await RunFileAsync(file, writer, stop.Token))
                {
                    return;
                }
            }
        }
        finally
        {
            _presenter.PresentationFailed -= presentationFailed;
            _view.AdoptionTimed -= OnAdoptionTimed;
        }
    }

    /// <summary>Releases every original file, newest first, after the window has retired the native view.</summary>
    /// <returns>Completion after release; a release failure is recorded on the startup.</returns>
    internal async Task RetireInputsAsync()
    {
        Exception? failure = null;
        for (var index = _inputs.Count - 1; index >= 0; index--)
        {
            failure = await MeshNativePngRenderer.RetireInputsAsync(_inputs[index], failure);
        }

        _inputs.Clear();
        if (failure is not null)
        {
            _startup.Fail(failure);
        }
    }

    /// <summary>Writes one file's rows, or its failure row.</summary>
    /// <returns>True when every phase wrote its row.</returns>
    private async Task<bool> RunFileAsync(string file, StreamWriter writer, CancellationToken token)
    {
        var plan = _startup.Plan;
        var phase = ViewerTimingPlan.AdoptionCold;
        try
        {
            var entry = await OpenAsync(file, token);
            await WriteAsync(writer, ViewerTimingRows.Adoption(file, phase, await AdoptAsync(entry, token)), token);
            phase = ViewerTimingPlan.AdoptionWarm;
            await WriteAsync(writer, ViewerTimingRows.Adoption(file, phase, await AdoptAsync(entry, token)), token);
            phase = ViewerTimingPlan.Orbit;
            var surface = await CaptureStateAsync(token);
            await WriteAsync(writer,
                ViewerTimingRows.Frames(file, phase, plan.Seconds, await OrbitAsync(surface, token), true), token);
            phase = ViewerTimingPlan.Fly;
            await WriteAsync(writer, ViewerTimingRows.Skipped(file, phase, plan.Seconds,
                ViewerTimingPlan.FlySkipReason), token);
            phase = ViewerTimingPlan.Idle;
            var idle = await MeasureAsync(surface, null, token);
            // Left alone, only a playing document asks for a frame on every tick and is held to the floor.
            await WriteAsync(writer, ViewerTimingRows.Frames(file, phase, plan.Seconds, idle, idle.Playing), token);
            return true;
        }
        catch (Exception error)
        {
            if (DdxCompanionTextureCache.GetRetirement(error) is { } pending)
            {
                // A failed companion reader drains before the original file it read from is released.
                _inputs.Add(new MediaInputOwner(pending));
            }

            // Only the deadline cancels the run without recording a failure first.
            if (error is OperationCanceledException && token.IsCancellationRequested && _startup.Failure is null)
            {
                _startup.Fail(new TimeoutException(string.Format(CultureInfo.InvariantCulture,
                    "The run reached its deadline of {0:0} s.", plan.Deadline.TotalSeconds)));
            }

            _startup.Fail(error);
            var row = ViewerTimingRows.Failure(file, phase, plan.SecondsFor(phase), _startup.Failure!);
            await writer.WriteLineAsync(row.AsMemory(), CancellationToken.None);
            await writer.FlushAsync(CancellationToken.None);
            return false;
        }
    }

    /// <summary>Holds the original file open, read-shared, and scans it as the Models tab scans a loose file.</summary>
    private async Task<MeshFileEntry> OpenAsync(string file, CancellationToken token)
    {
        var source = new FileSystemAssetSource(file);
        _inputs.Add(new MediaInputOwner(new ExploreArchiveOwner(source.OpenRead(token))));
        return await Task.Run(() => MeshConverterTabFileScanner.ScanFile(source, token), token) ??
               throw new NotSupportedException("The mesh scanner does not admit this file.");
    }

    /// <summary>Prepares the file as the Models tab does, then adopts it and waits for its first presented frame.</summary>
    private async Task<ViewerTimingAdoption> AdoptAsync(MeshFileEntry entry, CancellationToken token)
    {
        // The window showed nothing before the run, so its first adoption meets a fresh device and shader cache.
        var processCold = _adoptionsBegun++ == 0;
        var started = Stopwatch.GetTimestamp();
        var result = await Task.Run(() => Prepare(entry, token), token);
        var preparation = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var scene = result.SharedScene!;
        var timeline = MeshNativeScenePresentation.CreateTimeline(scene, token);
        var presentation = MeshNativeScenePresentation.Create(scene, result, timeline, null);
        // The Models tab passes no level walk height: its model view never treats a file as a level.
        var shown = await _presenter.TryShowAsync(_ => Task.FromResult<NativeScenePresentation?>(presentation), null, false,
            MeshNativeScenePresentation.WalkEyeHeight(result, MeshLevelPolicy.ResolveWalkEyeHeight(entry.LevelFacts, false)),
            null, token);
        if (!shown)
        {
            throw _view.Snapshot.Failure ?? new InvalidOperationException("Native scene adoption was rejected.");
        }

        var request = _view.Snapshot.RequestIdentity;
        MeshNativeScenePresentation.SeekShopIdle(_view, result, token);
        _presenter.SetPresentationActive(true);
        if (!result.HasNdsSelectionAnimation)
        {
            MeshNativeScenePresentation.StartAnimation(_view, presentation);
        }

        var timing = await WaitForAdoptionAsync(request, started, token);
        return new ViewerTimingAdoption(timing.RequestIdentity, timing.Ordinal, processCold,
            timing.AdmissionMilliseconds, timing.RetirementMilliseconds, timing.PreparationMilliseconds,
            timing.FramingMilliseconds, timing.LoadMilliseconds, timing.DeviceResourcesMilliseconds,
            timing.FirstFrameMilliseconds, timing.TotalMilliseconds, timing.ShaderCompilations,
            timing.ShaderCacheHits, timing.PipelinesCreated, timing.PipelinesReused, preparation);
    }

    /// <summary>The Models tab's preparation call, then its material admission, on a worker.</summary>
    /// <exception cref="NotSupportedException">The tab would show this file outside the native model view.</exception>
    private static MeshPreviewResult Prepare(MeshFileEntry entry, CancellationToken token)
    {
        var result = MeshNativeScenePresentation.WithOpeningCamera(entry, MeshConverterTabFileConverter.PreparePreview(
            entry, gbaInspectionLight: MeshPreviewLighting.SkaterKey, cancellationToken: token, preferNative: true,
            encodeCompatibility: false, preferNativeWorld: true, animateNdsSelection: entry.NdsSkater is not null), token);
        if (result.NativeWorldCandidate)
        {
            throw new NotSupportedException(
                "The Models tab shows this placed world in its world view, which this command does not host.");
        }

        var scene = result.SharedScene ?? throw new NotSupportedException(result.UnsupportedReason ??
            "The Models tab shows this file without the native view.");
        NativeSceneMaterialAdmission.Validate(scene, scene.DefaultSceneIndex, token);
        return result;
    }

    /// <summary>Waits for the adoption report of one request; reports can arrive before the adoption call returns.</summary>
    /// <param name="requestIdentity">The view's identity of the adopted request.</param>
    /// <param name="started">The Stopwatch timestamp at which this adoption began.</param>
    /// <param name="token">Ends the wait with the run.</param>
    /// <exception cref="TimeoutException">No frame of the scene was presented within the adoption allowance.</exception>
    private async Task<NativeSceneAdoptionTiming> WaitForAdoptionAsync(long requestIdentity, long started,
        CancellationToken token)
    {
        while (true)
        {
            foreach (var timing in _adoptions)
            {
                if (timing.RequestIdentity == requestIdentity)
                {
                    return timing;
                }
            }

            var remaining = ViewerTimingPlan.AdoptionAllowance - Stopwatch.GetElapsedTime(started);
            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _adoptionSignal = signal;
            try
            {
                await signal.Task.WaitAsync(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, token);
            }
            catch (TimeoutException)
            {
                throw new TimeoutException(string.Format(CultureInfo.InvariantCulture,
                    "The adopted scene presented no frame within its allowance of {0:0} s.",
                    ViewerTimingPlan.AdoptionAllowance.TotalSeconds));
            }
        }
    }

    /// <summary>Keeps every adoption report the view raises during the run.</summary>
    private void OnAdoptionTimed(object? sender, NativeSceneAdoptionTiming timing)
    {
        _adoptions.Add(timing);
        _adoptionSignal?.TrySetResult();
    }

    /// <summary>Copies the presented camera, lighting and surface size, asking again while the proof is a frame behind.</summary>
    private async Task<SceneCaptureState> CaptureStateAsync(CancellationToken token)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return _view.CaptureState();
            }
            catch (InvalidOperationException) when (attempt < CaptureAttempts)
            {
                await Task.Delay(16, token);
            }
        }
    }

    /// <summary>Turns the camera steadily for the timed span, one recorded input after each composition tick.</summary>
    /// <remarks>
    ///     The presented camera turns around the bound camera's pivot; lens and lighting stay as presented. The pose
    ///     goes through the view's public appearance call, the only public camera entry. Unlike a pointer drag's own
    ///     camera commit, that call also ends the presenter's camera input binding for this scene on every input, so
    ///     the row names the entry and its latency is not a drag's latency.
    /// </remarks>
    private Task<ViewerTimingFrames> OrbitAsync(SceneCaptureState surface, CancellationToken token)
    {
        var pivot = (_presenter.CaptureCameraState() ??
                     throw new InvalidOperationException("The adopted view has no bound camera to turn.")).Camera.Pivot;
        var appearance = new NativeSceneAppearance(surface.Camera, surface.Lens, surface.Background,
                surface.LightDirection, surface.LightIntensity, surface.Ambient, surface.Wireframe)
            .WithPreferredAspectRatio(surface.PreferredAspectRatio);
        return MeasureAsync(surface, elapsed => _view.SetAppearance(appearance.WithCamera(
            ViewerTimingOrbit.PoseAt(surface.Camera, pivot, Vector3.UnitY, elapsed.TotalSeconds), surface.Lens)), token);
    }

    /// <summary>Measures one timed phase over a tick window, after a settle that keeps earlier frames out of it.</summary>
    /// <param name="surface">The presented surface, for its size.</param>
    /// <param name="input">Sends the camera for the time since the window opened, or null to leave the view alone.</param>
    /// <param name="token">Ends the phase with the run.</param>
    /// <returns>
    ///     The phase's statistics. An interval still open at the end counts as a stall only when frames were asked for
    ///     on every tick: by the inputs, or by a document whose clock played from start to end.
    /// </returns>
    /// <exception cref="TimeoutException">No composition tick ended the phase within its limit.</exception>
    private async Task<ViewerTimingFrames> MeasureAsync(SceneCaptureState surface, Action<TimeSpan>? input,
        CancellationToken token)
    {
        var plan = _startup.Plan;
        await Task.Delay(ViewerTimingPlan.Settle, token);
        var playing = _view.Snapshot.IsPlaying;
        var reading = await new ViewerTimingTickWindow(_view, TimeSpan.FromSeconds(plan.Seconds),
            plan.TimedPhaseLimit, input).RunAsync(token);
        // A clip that ended inside the phase stopped asking for frames, so only a clock that still plays counts.
        playing = playing && _view.Snapshot.IsPlaying;
        return reading.ToFrames(playing, input is null ? null : ViewerTimingPlan.OrbitInputEntry,
            input is not null || playing, surface.Width, surface.Height);
    }

    /// <summary>Writes one row, flushes it so a stopped process keeps it, and counts it.</summary>
    private async Task WriteAsync(StreamWriter writer, string row, CancellationToken token)
    {
        await writer.WriteLineAsync(row.AsMemory(), token);
        await writer.FlushAsync(token);
        _startup.RecordRow();
    }
}
