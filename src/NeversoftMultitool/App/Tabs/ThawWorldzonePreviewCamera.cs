// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using System.Numerics;
using Windows.System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.WinUI.Layout;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Rendering;

namespace NeversoftMultitool;

/// <summary>Adapts shared viewport navigation to THAW's original-coordinate perspective renderer.</summary>
internal sealed class ThawWorldzonePreviewCamera : IDisposable
{
    private const double MinimumRadius = 1d;
    private const string CopyCommand = "CopyView";
    private static readonly float DefaultFov = float.DegreesToRadians(ViewPose.DefaultFovDegrees);
    private static readonly ViewportCameraInputOptions InputOptions = ViewportCameraInputOptions.Default with
    {
        FrameDriven = true,
        InitialMode = CameraMotionMode.Fly,
        KeyCommands = new Dictionary<VirtualKey, string> { [VirtualKey.P] = CopyCommand }
    };

    private readonly NativeViewport _viewport;
    private readonly Bounds3 _bounds;
    private readonly float _radius;
    private readonly CancellationToken _token;
    private readonly ViewportCameraInput _input;
    private readonly ComboBoxItem _fly = new() { Tag = CameraMotionMode.Fly };
    private readonly ComboBoxItem _orbit = new() { Tag = CameraMotionMode.Orbit };
    private readonly ComboBox _selector = new();
    private readonly Button _frame = new();
    private readonly Button _copy = new();
    private CameraNavigationState? _suspendedCamera;
    private CameraMotionMode _mode = CameraMotionMode.Fly;
    private float _flySpeed;
    private int _width;
    private int _height;
    private bool _initialFraming;
    private bool _active = true;
    private bool _disposed;

    internal ThawWorldzonePreviewCamera(NativeViewport viewport, Bounds3 bounds, CameraNavigationState? camera = null,
        LocalizationController? localization = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        ArgumentNullException.ThrowIfNull(bounds);
        token.ThrowIfCancellationRequested();
        _viewport = viewport;
        _bounds = bounds;
        _radius = (float)Math.Max(bounds.Radius, MinimumRadius);
        _token = token;
        _flySpeed = _radius / 2;
        _initialFraming = camera is null;
        var startingCamera = camera is null
            ? FrameBounds(new Vector3(0.45f, 0.28f, -0.85f), Vector3.UnitY, DefaultFov)
            : CameraViewCommands.SetProjection(camera, CameraProjection.Perspective, DefaultFov);

        Settings = CreateSettings(localization);
        _input = new ViewportCameraInput(viewport, InputOptions);
        try
        {
            Bind(startingCamera);
            _input.FrameRequested += OnFrameRequested;
            _input.KeyCommand += OnKeyCommand;
            _input.StateChanged += OnInputChanged;
            _selector.SelectionChanged += OnModeChanged;
            _frame.Click += OnFrameClicked;
            _copy.Click += OnCopyClicked;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal FrameworkElement Settings { get; }
    internal bool IsMoving => !_disposed && _active && _input.RequiresContinuousFrames;
    internal event EventHandler? FrameRequested;
    internal event EventHandler? CopyViewRequested;

    internal CameraNavigationState? CaptureCamera() => _disposed || _token.IsCancellationRequested
        ? null
        : _input.State ?? _suspendedCamera;

    internal ViewPose? Advance(float seconds, int width, int height)
    {
        if (_disposed || !_active || _token.IsCancellationRequested || width < 16 || height < 16)
        {
            return null;
        }

        _width = width;
        _height = height;
        if (_initialFraming && _input.State is { } initial)
        {
            _initialFraming = false;
            _input.SetCamera(FrameBounds(-initial.Pose.Forward, initial.Pose.Up, initial.Lens.VerticalExtent));
        }

        if (_input.AdvanceFrame(seconds) is not { } state)
        {
            return null;
        }

        var forward = state.Pose.Forward;
        var yaw = MathF.Atan2(-forward.X, -forward.Z);
        var pitch = MathF.Asin(Math.Clamp(forward.Y, -1f, 1f));
        return new ViewPose(state.Pose.Position, float.RadiansToDegrees(yaw), float.RadiansToDegrees(pitch),
            float.RadiansToDegrees(state.Lens.VerticalExtent), width, height);
    }

    internal void SetMode(CameraMotionMode mode)
    {
        if (mode is not (CameraMotionMode.Fly or CameraMotionMode.Orbit))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        if (_disposed || _token.IsCancellationRequested)
        {
            return;
        }

        if (_input.IsBound)
        {
            _input.SetMode(mode);
        }

        _mode = mode;
        _selector.SelectedItem = mode == CameraMotionMode.Fly ? _fly : _orbit;
    }

    /// <summary>Fits the full level at the current viewing angle and field of view.</summary>
    internal void Reset()
    {
        if (!_active || CaptureCamera() is not { } state)
        {
            return;
        }

        _input.SetCamera(FrameBounds(-state.Pose.Forward, state.Pose.Up, state.Lens.VerticalExtent));
        RequestFrame();
    }

    /// <summary>Clears pending input and capture while retaining the camera, navigation mode, and fly speed.</summary>
    internal void SetPresentationActive(bool active)
    {
        if (_disposed || active == _active)
        {
            return;
        }

        _active = active;
        _selector.IsEnabled = _frame.IsEnabled = _copy.IsEnabled = active && !_token.IsCancellationRequested;
        if (!active)
        {
            _selector.IsDropDownOpen = false;
            _suspendedCamera = _input.State;
            if (_input.Motion is { } motion)
            {
                _mode = motion.Mode;
                _flySpeed = motion.FlySpeed;
            }

            _input.ClearBinding();
        }
        else if (_suspendedCamera is { } camera && !_token.IsCancellationRequested)
        {
            Bind(camera);
            _suspendedCamera = null;
            RequestFrame();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _input.FrameRequested -= OnFrameRequested;
        _input.KeyCommand -= OnKeyCommand;
        _input.StateChanged -= OnInputChanged;
        _selector.SelectionChanged -= OnModeChanged;
        _frame.Click -= OnFrameClicked;
        _copy.Click -= OnCopyClicked;
        _input.Dispose();
    }

    private void Bind(CameraNavigationState camera)
    {
        // Size the motion to the level while keeping all positions and movement in original units.
        var motion = new CameraMotionOptions(Vector3.UnitY, flySpeed: _flySpeed, walkSpeed: _radius / 8,
            minimumSpeed: _radius / 512, maximumFlySpeed: _radius * 24, maximumWalkSpeed: _radius * 2);
        _input.Bind(camera, motion, collision: null, sourceCancellation: _token);
        _input.SetMode(_mode);
    }

    private CameraNavigationState FrameBounds(Vector3 eyeDirection, Vector3 up, float fov)
    {
        var aspect = 1f;
        if (_width > 0 && _height > 0)
        {
            aspect = (float)_width / _height;
        }
        else if (_viewport.ActualWidth > 0 && _viewport.ActualHeight > 0)
        {
            aspect = (float)(_viewport.ActualWidth / _viewport.ActualHeight);
        }

        var frame = CameraFraming.Perspective(_bounds, eyeDirection, up, fov, aspect, minimumRadius: MinimumRadius);
        var maximumDistance = Math.Max(Vector3.Distance(frame.Pose.Position, _bounds.Center) * 20d, _radius * 40d);
        var minimumDistance = _radius * 0.01f;
        var limits = new CameraNavigationLimits(minimumDistance, maximumDistance, minimumDistance, _radius * 40f);
        return new CameraNavigationState(frame.Pose.Position, _bounds.Center, up, frame.Lens, limits);
    }

    private ResponsiveCommandPanel CreateSettings(LocalizationController? localization)
    {
        const string fly = "SceneCamera.Mode.Fly";
        const string orbit = "SceneCamera.Mode.Orbit";
        const string movement = "SceneCamera.Mode";
        const string frame = "SceneCamera.Frame";
        const string copy = "SceneRender.CopyCaptureCommand";
        var strings = localization?.Language.Catalog ?? SharedStrings.Create();
        ComboBoxCaption.SetText(_fly, strings.GetString(fly));
        ComboBoxCaption.SetText(_orbit, strings.GetString(orbit));
        AutomationProperties.SetName(_selector, strings.GetString(movement));
        _frame.Content = strings.GetString(frame);
        _copy.Content = strings.GetString(copy);
        localization?.BindChoice(_fly, catalog => catalog.GetString(fly));
        localization?.BindChoice(_orbit, catalog => catalog.GetString(orbit));
        localization?.Bind(_selector, AutomationProperties.NameProperty, movement);
        localization?.Bind(_frame, ContentControl.ContentProperty, frame);
        localization?.Bind(_copy, ContentControl.ContentProperty, copy);
        AutomationProperties.SetAutomationId(_selector, "Levels.Worldzone.Camera.Mode");
        AutomationProperties.SetAutomationId(_fly, "Levels.Worldzone.Camera.Mode.Fly");
        AutomationProperties.SetAutomationId(_orbit, "Levels.Worldzone.Camera.Mode.Orbit");
        AutomationProperties.SetAutomationId(_frame, "Levels.Worldzone.Camera.Frame");
        AutomationProperties.SetAutomationId(_copy, "Levels.Worldzone.Camera.CopyView");
        _selector.Items.Add(_fly);
        _selector.Items.Add(_orbit);
        _selector.SelectedItem = _fly;
        var settings = new ResponsiveCommandPanel();
        settings.Children.Add(_selector);
        settings.Children.Add(_frame);
        settings.Children.Add(_copy);
        return settings;
    }

    private void OnModeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_selector.SelectedItem is ComboBoxItem { Tag: CameraMotionMode mode } && mode != _mode)
        {
            SetMode(mode);
        }
    }

    private void OnInputChanged(object? sender, EventArgs args)
    {
        if (_active && _input.IsBound)
        {
            _mode = _input.Mode;
            _selector.SelectedItem = _mode == CameraMotionMode.Fly ? _fly : _orbit;
        }
    }

    private void OnKeyCommand(object? sender, ViewportKeyCommandEventArgs args)
    {
        if (args.Command == ViewportKeyCommand.Reframe)
        {
            Reset();
        }
        else if (args.Command == ViewportKeyCommand.Custom && args.CustomCommand == CopyCommand)
        {
            RequestCopy();
        }
    }

    private void OnFrameRequested(object? sender, EventArgs args) => RequestFrame();
    private void OnFrameClicked(object sender, RoutedEventArgs args) => Reset();
    private void OnCopyClicked(object sender, RoutedEventArgs args) => RequestCopy();

    private void RequestFrame()
    {
        if (_active && !_disposed && !_token.IsCancellationRequested)
        {
            FrameRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RequestCopy()
    {
        if (_active && !_disposed && !_token.IsCancellationRequested)
        {
            CopyViewRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
#endif
