// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Rendering;
using NeversoftMultitool.Rendering;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.WinUI.Direct3D12;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Rendering;

namespace NeversoftMultitool;

/// <summary>Mounts a source-owned PS2 level renderer beside the retained placed-level presenter.</summary>
internal sealed class ThawWorldzoneLevelPreview
{
    private readonly ContentControl _host;
    private readonly ContentControl _preview = CreateSlot();
    private readonly ContentControl _settings = CreateSlot();
    private readonly Direct3D12Graphics _graphics;
    private readonly LocalizationController _localization;
    private Presentation? _current;
    private Task _clear = Task.CompletedTask;

    internal ThawWorldzoneLevelPreview(ContentControl host, ContentControl settings,
        Direct3D12Graphics graphics, LocalizationController localization)
    {
        _host = host;
        _graphics = graphics;
        _localization = localization;
        var views = new Grid();
        views.Children.Add(PlacedHost);
        views.Children.Add(_preview);
        host.Content = views;
        var controls = new Grid();
        controls.Children.Add(PlacedSettings);
        controls.Children.Add(_settings);
        settings.Content = controls;
    }

    internal ContentControl PlacedHost { get; } = CreateSlot();
    internal ContentControl PlacedSettings { get; } = CreateSlot();
    internal bool ResourcesRetired => _current is null;
    internal event Action<object, Exception>? PresentationFailed;
    internal event Action<object, ViewPose>? ViewCopied;

    internal void ShowPlacedHost() => _host.Visibility = Visibility.Visible;
    internal void HideLevelHost() => _host.Visibility = Visibility.Collapsed;
    internal CameraNavigationState? CaptureCamera() => _current?.Camera.CaptureCamera();
    internal bool IsCurrent(object identity) => _current is { Retiring: false } current && ReferenceEquals(current.Identity, identity);
    internal bool FocusViewport() => _current?.View.Focus(FocusState.Programmatic) == true;

    internal void SetPresentationActive(bool active)
    {
        if (_current is not { Retiring: false } current)
        {
            return;
        }
        current.Camera.SetPresentationActive(active);
        current.View.SetPresentationActive(active);
    }

    internal void Show(Ps2LevelPreviewSource source, object identity, CameraNavigationState? camera,
        bool active, CancellationToken token)
    {
        if (_current is not null)
        {
            throw new InvalidOperationException("The previous PS2 level viewport has not retired.");
        }

        token.ThrowIfCancellationRequested();
        var current = new Presentation(identity, source, camera, _localization, token);
        _current = current;
        var view = current.View;
        var input = current.Camera;
        view.StateChanged += OnStateChanged;
        view.Failed += OnFailed;
        view.PresentationSuspended += OnPresentationSuspended;
        input.FrameRequested += OnFrameRequested;
        input.CopyViewRequested += OnCopyViewRequested;
        SetPresentationActive(active);
        view.Configure(_graphics.ForPanel(view.Panel, "Neversoft Levels PS2"), current.Renderer);

        var layout = new Grid();
        layout.Children.Add(view);
        layout.Children.Add(current.Loading);
        _preview.Content = layout;
        _settings.Content = input.Settings;
        _preview.Visibility = Visibility.Visible;
        _settings.Visibility = Visibility.Visible;
        _host.Visibility = Visibility.Visible;
        OnStateChanged(view, EventArgs.Empty);
        if (current.Failure is { } failure)
        {
            throw new InvalidOperationException("The PS2 level viewport could not start.", failure);
        }
        current.Adopted = true;
    }

    internal Task ClearAsync()
    {
        if (_current is not { } current || !_clear.IsCompleted)
        {
            return _current is null ? Task.CompletedTask : _clear;
        }

        current.Retiring = true;
        current.Renderer.StopPreparation();
        current.Camera.SetPresentationActive(false);
        current.View.SetPresentationActive(false);
        _preview.Visibility = Visibility.Collapsed;
        _settings.Visibility = Visibility.Collapsed;
        _clear = FinishClearAsync(current);
        return _clear;
    }

    private async Task FinishClearAsync(Presentation current)
    {
        // Let any reentrant viewport callback leave the graphics session before disposing its resources.
        await Task.Yield();
        try
        {
            current.View.StateChanged -= OnStateChanged;
            current.View.Failed -= OnFailed;
            current.View.PresentationSuspended -= OnPresentationSuspended;
            current.Camera.FrameRequested -= OnFrameRequested;
            current.Camera.CopyViewRequested -= OnCopyViewRequested;
            await current.DisposeAsync();
            if (current.View.Session is { } session && (!session.IsRetired || session.RetirementPending ||
                session.CleanupPending || session.Surface is not null || session.Graphics is not null))
            {
                throw new InvalidOperationException("PS2 level viewport retirement is pending.");
            }

            _preview.Content = null;
            _settings.Content = null;
            _current = null;
            current.Retired.TrySetResult();
        }
        catch (Exception error)
        {
            throw new RetirementException(error, current.Retired.Task);
        }
    }

    private void OnFrameRequested(object? sender, EventArgs args)
    {
        if (_current is { Retiring: false } current && ReferenceEquals(sender, current.Camera))
        {
            current.View.Invalidate();
        }
    }

    private void OnCopyViewRequested(object? sender, EventArgs args)
    {
        if (_current is { Adopted: true, Retiring: false } current && ReferenceEquals(sender, current.Camera) &&
            current.View.HasPresentedFrame && current.Renderer.LastPresentedView is { } view)
        {
            ViewCopied?.Invoke(current.Identity, view);
        }
    }

    private void OnStateChanged(object? sender, EventArgs args)
    {
        if (_current is not { Retiring: false } current || !ReferenceEquals(sender, current.View))
        {
            return;
        }
        if (current.Renderer.Failure is { } error)
        {
            ReportFailure(current, error);
        }
        if (current.View.HasPresentedFrame)
        {
            current.Loading.IsActive = false;
            current.Loading.Visibility = Visibility.Collapsed;
        }
    }

    private void OnFailed(object? sender, NativeViewportFailureEventArgs args)
    {
        if (_current is { Retiring: false } current && ReferenceEquals(sender, current.View))
        {
            ReportFailure(current, args.Exception);
        }
    }

    private void OnPresentationSuspended(object? sender, EventArgs args)
    {
        if (_current is { } current && ReferenceEquals(sender, current.View))
        {
            current.Renderer.SuspendAnimation();
        }
    }

    private void ReportFailure(Presentation current, Exception error)
    {
        if (current.Failure is not null || current.Token.IsCancellationRequested)
        {
            return;
        }
        current.Failure = error;
        if (current.Adopted)
        {
            PresentationFailed?.Invoke(current.Identity, error);
        }
    }

    private static ContentControl CreateSlot() => new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch,
        IsTabStop = false,
        Visibility = Visibility.Collapsed
    };

    private sealed class Presentation : IAsyncDisposable
    {
        internal Presentation(object identity, Ps2LevelPreviewSource source, CameraNavigationState? camera,
            LocalizationController localization, CancellationToken token)
        {
            Identity = identity;
            Token = token;
            View = new NativeViewport();
            try
            {
                Camera = new ThawWorldzonePreviewCamera(View, source.Bounds, camera, localization, token);
                var input = Camera;
                Renderer = new ThawWorldzoneNativeRenderer(source.Scene, View.DispatcherQueue,
                    input.Advance, () => input.IsMoving, token);
            }
            catch
            {
                // The viewport session has not been configured yet. Release any partial setup synchronously.
                try
                {
                    Camera?.Dispose();
                }
                finally
                {
                    View.Dispose();
                }

                throw;
            }
        }

        internal object Identity { get; }
        internal NativeViewport View { get; }
        internal ThawWorldzonePreviewCamera Camera { get; }
        internal ThawWorldzoneNativeRenderer Renderer { get; }
        internal CancellationToken Token { get; }
        internal TaskCompletionSource Retired { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal ProgressRing Loading { get; } = new()
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsActive = true,
            IsHitTestVisible = false
        };
        internal Exception? Failure { get; set; }
        internal bool Adopted { get; set; }
        internal bool Retiring { get; set; }

        public async ValueTask DisposeAsync()
        {
            Camera.Dispose();
            try
            {
                View.Dispose();
                if (View.Session is null)
                {
                    Renderer.Dispose();
                }
            }
            finally
            {
                await Renderer.DrainPreparationAsync();
            }
        }
    }

    internal sealed class RetirementException(Exception cause, Task retirement)
        : InvalidOperationException("The PS2 level viewport could not retire.", cause)
    {
        internal bool Resolved => retirement.IsCompletedSuccessfully;
    }
}
