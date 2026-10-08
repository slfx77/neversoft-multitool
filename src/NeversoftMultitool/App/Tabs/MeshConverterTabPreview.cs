using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Concurrency;
using Windows.ApplicationModel.DataTransfer;

namespace NeversoftMultitool;

/// <summary>Adapts game-specific static and animated previews to Shared's bounded, latest-only worker.</summary>
/// <remarks>
///     Both preview kinds share one preparation slot. Replacement invalidates publication immediately;
///     clear and shutdown await all admitted preparation before callers release borrowed source owners.
///     The compatibility renderer remains until each native rendering capability passes parity.
/// </remarks>
internal sealed class MeshConverterTabPreview : IDisposable, IAsyncDisposable
{
    private readonly ModelViewerControl _viewer;
    private readonly LatestOnlyJob _preparation = new(maximumConcurrency: 1);
    private string? _previewSourcePath;
    private bool _disposed;
    private long _requestGeneration;
    private Task? _shutdown;

    /// <summary>Connects one retained viewer to the common preparation owner.</summary>
    /// <param name="viewer">The pane's existing renderer, released by the pane after this controller drains.</param>
    public MeshConverterTabPreview(ModelViewerControl viewer)
    {
        _viewer = viewer;
        _viewer.ViewPoseCopied += OnViewPoseCopied;
    }

    /// <summary>Starts observed asynchronous retirement without blocking the UI context.</summary>
    public void Dispose() => _ = ObserveShutdownAsync();

    /// <summary>Rejects future work and waits for all conversions and renderer submissions.</summary>
    /// <returns>The retained shutdown task, including any cancellation or renderer failure.</returns>
    public ValueTask DisposeAsync()
    {
        if (_shutdown is null)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _shutdown = completion.Task;
            _disposed = true;
            _viewer.ViewPoseCopied -= OnViewPoseCopied;
            _ = CompleteShutdownAsync(completion);
        }
        return new ValueTask(_shutdown);
    }

    /// <summary>Reports failures from callers which cannot await teardown.</summary>
    private async Task ObserveShutdownAsync()
    {
        try { await DisposeAsync(); }
        catch (Exception error) { System.Diagnostics.Trace.TraceError("Mesh preview retirement failed: {0}", error); }
    }

    /// <summary>Invalidates the renderer immediately and drains preparations even if renderer clearing fails.</summary>
    /// <param name="completion">The shutdown promise already visible to reentrant callers.</param>
    private async Task CompleteShutdownAsync(TaskCompletionSource completion)
    {
        try
        {
            var drain = _preparation.DisposeAsync().AsTask();
            var clear = _viewer.ClearAsync();
            await Task.WhenAll(drain, clear);
            completion.TrySetResult();
        }
        catch (Exception error) { completion.TrySetException(error); }
    }

    /// <summary>Copies the current camera with its original source path for the existing capture command.</summary>
    private void OnViewPoseCopied(object? sender, CapturedView view)
    {
        var arguments = view.ToArguments();
        var text = _previewSourcePath is { Length: > 0 } source
            ? $"# {source}{Environment.NewLine}{arguments}"
            : arguments;
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        MainWindow.Instance?.SetStatus($"View copied: {arguments}");
    }

    /// <summary>Initializes the existing renderer unless shutdown has closed admission.</summary>
    public Task InitializeAsync() => _disposed ? Task.CompletedTask : _viewer.InitializeAsync();

    /// <summary>Preserves the content-based default camera and walk-height policy.</summary>
    internal static bool IsLevelModel(MeshFileEntry entry) => entry.IsLevelContent;

    /// <summary>Prepares a static model with copied visibility options and the caller's resolved rig.</summary>
    public Task<IReadOnlyList<ModelVisibilityGroup>?> LoadPreviewAsync(
        MeshFileEntry entry,
        WorldzoneTimeOfDay worldzoneTimeOfDay = WorldzoneTimeOfDay.All,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        bool preserveCamera = false,
        bool includeLevelObjects = true,
        XbxSkeletonSelection? xbxSkeletonSelection = null,
        bool includeCollisionOverlay = false)
    {
        var visibility = CopyVisibility(visibilityOverrides);
        var isLevel = IsLevelModel(entry);
        return RunPreviewAsync(entry, $"Converting {entry.FileName}...", token =>
        {
            var (bytes, triangles, groups) = MeshConverterTabFileConverter.ConvertToGlbPreview(
                entry, worldzoneTimeOfDay, visibilityOverrides: visibility,
                includeLevelObjects: includeLevelObjects, xbxSkeletonSelection: xbxSkeletonSelection,
                includeCollisionOverlay: includeCollisionOverlay, cancellationToken: token);
            return new MeshPreviewResult(bytes, triangles, groups, null,
                $"{entry.FormatDisplay} | {triangles:N0} triangles | {(bytes?.Length ?? 0) / 1024:N0} KB");
        }, isLevel, MeshLevelPolicy.ResolveWalkEyeHeight(entry.LevelFacts, isLevel), preserveCamera);
    }

    /// <summary>Prepares one complete animated preview while the caller retains animation and rig inputs.</summary>
    public Task<IReadOnlyList<ModelVisibilityGroup>?> LoadPreviewAsync(
        MeshFileEntry character,
        AnimationProbe animation,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        bool preserveCamera = false,
        SkaAnimationSourceRig? animationSourceRig = null,
        bool oneShot = false,
        XbxSkeletonSelection? retainedXbxTargetRig = null)
    {
        var visibility = CopyVisibility(visibilityOverrides);
        return RunPreviewAsync(character, $"Building preview for {animation.DisplayName}...", token =>
        {
            token.ThrowIfCancellationRequested();
            var result = CharacterAnimationConverter.BuildAnimatedGlb(character, [animation], visibility,
                animationSourceRig, oneShot, retainedXbxTargetRig);
            token.ThrowIfCancellationRequested();
            return new MeshPreviewResult(result.Triangles == 0 ? null : result.GlbBytes,
                result.Triangles, result.VisibilityGroups, result.Error ?? "Preview build returned no geometry.",
                $"{character.FormatDisplay} | {animation.DisplayName} | " +
                $"{animation.DurationSec:0.00} s | {result.Triangles:N0} triangles");
        }, false, null, preserveCamera);
    }

    /// <summary>Captures mutable view options before a background conversion can observe later UI changes.</summary>
    private static Dictionary<string, bool>? CopyVisibility(IReadOnlyDictionary<string, bool>? values) =>
        values is null ? null : new Dictionary<string, bool>(values, StringComparer.Ordinal);

    /// <summary>Runs conversion and renderer submission as one tracked, latest-only operation.</summary>
    /// <returns>Visibility groups only when this request still owns publication; null for obsolete or failed work.</returns>
    private async Task<IReadOnlyList<ModelVisibilityGroup>?> RunPreviewAsync(MeshFileEntry entry,
        string loadingMessage, Func<CancellationToken, MeshPreviewResult> prepare,
        bool isLevel, double? walkEyeHeight, bool preserveCamera)
    {
        if (_disposed)
        {
            return null;
        }
        _requestGeneration++;
        // Invalidate page-side parsing before waiting for an older conversion to relinquish the slot.
        var invalidate = _viewer.CancelPendingLoadAsync();
        IReadOnlyList<ModelVisibilityGroup>? groups = null;
        await _preparation.RunOnContextAsync(async token =>
        {
            try
            {
                await invalidate;
                token.ThrowIfCancellationRequested();
                _viewer.SetError(null);
                _viewer.SetInfo(loadingMessage);
                _viewer.SetLoading(true);
                await _viewer.SetViewerStatusAsync(loadingMessage);
                token.ThrowIfCancellationRequested();
                var result = await Task.Run(() => prepare(token), token);
                token.ThrowIfCancellationRequested();
                if (result.GlbBytes is not { Length: > 0 })
                {
                    await _viewer.ClearAsync();
                    token.ThrowIfCancellationRequested();
                    _viewer.SetInfo("No geometry in this file");
                    _viewer.SetError(result.Error);
                    await _viewer.SetViewerStatusAsync("No geometry");
                }
                else
                {
                    entry.TriangleCount = result.Triangles;
                    _viewer.SetInfo(result.Description);
                    _viewer.SetLoading(false);
                    _previewSourcePath = entry.FilePath;
                    await _viewer.LoadGlbAsync(result.GlbBytes, isLevel, walkEyeHeight, preserveCamera, token);
                }
                token.ThrowIfCancellationRequested();
                return result.VisibilityGroups;
            }
            catch (Exception error) when (error is not OperationCanceledException && !token.IsCancellationRequested)
            {
                await _viewer.ClearAsync();
                token.ThrowIfCancellationRequested();
                _viewer.SetError($"Preview failed: {error.Message}");
                await _viewer.SetViewerStatusAsync($"Error: {error.Message}");
                return null;
            }
            finally
            {
                if (!token.IsCancellationRequested && !_disposed)
                {
                    _viewer.SetLoading(false);
                }
            }
        }, result => groups = result);
        return groups;
    }

    /// <summary>Invalidates current output and drains every already admitted conversion, keeping admission open.</summary>
    /// <remarks>A newer selection may start during drainage; this clear never touches its eventual output.</remarks>
    public async Task ClearAsync()
    {
        _previewSourcePath = null;
        var generation = ++_requestGeneration;
        var drain = _preparation.CancelAndDrainAsync();
        var clear = generation == _requestGeneration ? _viewer.ClearAsync() : Task.CompletedTask;
        await Task.WhenAll(drain, clear);
    }
}
