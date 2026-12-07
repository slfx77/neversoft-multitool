// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using NeversoftMultitool.CLI;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using Slfx77.Multitool.WinUI.Rendering;

namespace NeversoftMultitool;

/// <summary>What one tick window measured.</summary>
/// <param name="Statistics">The view's frame statistics from the opening tick to the closing tick.</param>
/// <param name="LastDrawCount">The newest frame's draws, or null when no frame was kept or the renderer did not count.</param>
/// <param name="Ticks">Composition ticks after the opening one, the closing one included.</param>
/// <param name="Inputs">Inputs recorded inside the window.</param>
internal readonly record struct ViewerTimingTickReading(
    NativeViewportFrameStatisticsSnapshot Statistics,
    int? LastDrawCount,
    long Ticks,
    long Inputs)
{
    /// <summary>Turns the reading into a timed row's statistics.</summary>
    /// <param name="playing">Whether the document's clock played from the phase's start to its end.</param>
    /// <param name="inputEntry">The view call the phase's inputs went through, or null when it sent none.</param>
    /// <param name="framesAsked">
    ///     Whether a frame was asked for on every tick, so an interval still open at the read counts as a stall when
    ///     it is long enough.
    /// </param>
    /// <param name="width">The presented surface width in physical pixels.</param>
    /// <param name="height">The presented surface height in physical pixels.</param>
    /// <returns>The statistics; the extremes of a phase without frames are not a number.</returns>
    internal ViewerTimingFrames ToFrames(bool playing, string? inputEntry, bool framesAsked, int width, int height)
    {
        var any = Statistics.FrameCount > 0;
        var frames = new ViewerTimingFrames(playing, Statistics.FrameCount, Ticks,
            Statistics.ElapsedMilliseconds / 1000, Statistics.AverageFramesPerSecond,
            Statistics.AverageIntervalMilliseconds, any ? Statistics.LongestIntervalMilliseconds : double.NaN,
            Statistics.StallCount, Statistics.AverageCallbackMilliseconds,
            any ? Statistics.MaximumCallbackMilliseconds : double.NaN, Statistics.AverageRenderMilliseconds,
            Statistics.AverageUpdateAndRecordMilliseconds, Statistics.AveragePresentMilliseconds,
            Statistics.AverageFenceWaitMilliseconds, inputEntry, Inputs, Statistics.InputLatencyCount,
            Statistics.AverageInputLatencyMilliseconds, Statistics.MaximumInputLatencyMilliseconds, LastDrawCount,
            width, height);
        if (!framesAsked)
        {
            return frames;
        }

        var open = Stopwatch.GetElapsedTime(
            any ? Statistics.LastPresentTimestamp : Statistics.WindowStartTimestamp, Statistics.ReadTimestamp);
        return frames.WithOpenInterval(open.TotalMilliseconds, NativeViewportFrameStatistics.StallMilliseconds);
    }
}

/// <summary>Measures one timed phase over a statistics window that opens and closes on composition ticks.</summary>
/// <remarks>
///     <para>
///         The first tick only primes: it sends the phase's starting input, unrecorded, so a still view has its frame
///         loop attached before the window opens. The second tick opens the window and the first tick at or after the
///         span closes it. Every tick from the opening one to the last before the close posts one recorded input. The
///         view presents at most one frame a tick, so a view that keeps up presents exactly as many frames as the
///         window has ticks, whether its frame callback runs before this handler (a playing document, whose loop was
///         attached first) or after it (a still one).
///     </para>
///     <para>
///         A recorded input is posted to the dispatcher queue instead of being sent inside the tick. It then arrives
///         between two ticks, as a pointer event does, and a later tick's frame shows it in both handler orders, so
///         the latency is about one composition interval plus the frame for a still and for a playing document alike.
///         A still view's last input is shown one tick after the window closes and adds no latency sample.
///     </para>
///     <para>Without an input the handler only counts ticks and never touches the view.</para>
/// </remarks>
internal sealed class ViewerTimingTickWindow
{
    private readonly Stopwatch _clock = new();

    private readonly TaskCompletionSource<ViewerTimingTickReading> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly TimeSpan _duration;
    private readonly Action<TimeSpan>? _input;
    private readonly DispatcherQueueHandler _issue;
    private readonly TimeSpan _limit;
    private readonly NativeSceneView _view;
    private long _inputs;
    private bool _primed;
    private long _ticks;

    /// <summary>Prepares a window over one view; nothing is subscribed until it runs.</summary>
    /// <param name="view">The view whose frame statistics are read.</param>
    /// <param name="duration">The span the window stays open.</param>
    /// <param name="limit">The longest the whole wait may take, priming included.</param>
    /// <param name="input">
    ///     Sends the view's camera for the time since the window opened, zero while priming; null for a phase that
    ///     sends nothing.
    /// </param>
    internal ViewerTimingTickWindow(NativeSceneView view, TimeSpan duration, TimeSpan limit, Action<TimeSpan>? input)
    {
        _view = view;
        _duration = duration;
        _limit = limit;
        _input = input;
        _issue = Issue;
    }

    /// <summary>Runs the window on the view's UI thread and reads it on the tick that closes it.</summary>
    /// <param name="token">Ends the wait with the run.</param>
    /// <returns>The statistics, tick count and input count of the window.</returns>
    /// <exception cref="TimeoutException">No tick closed the window within the limit.</exception>
    internal async Task<ViewerTimingTickReading> RunAsync(CancellationToken token)
    {
        CompositionTarget.Rendering += OnTick;
        try
        {
            return await _completion.Task.WaitAsync(_limit, token);
        }
        catch (TimeoutException) when (!_completion.Task.IsCompleted)
        {
            throw new TimeoutException(string.Format(CultureInfo.InvariantCulture,
                "The phase did not end within {0:0.###} s: composition ticks stopped or one frame held the UI thread.",
                _limit.TotalSeconds));
        }
        finally
        {
            CompositionTarget.Rendering -= OnTick;
            // An input still queued behind the last tick finds the window closed and sends nothing.
            _completion.TrySetCanceled();
        }
    }

    /// <summary>Primes, opens, counts or closes the window on one composition tick.</summary>
    private void OnTick(object? sender, object args)
    {
        if (_completion.Task.IsCompleted)
        {
            return;
        }

        try
        {
            if (!_primed)
            {
                // Sent inside the tick, not posted: the loop must be attached by the tick that opens the window.
                _primed = true;
                _input?.Invoke(TimeSpan.Zero);
                return;
            }

            if (_clock.IsRunning)
            {
                _ticks++;
                if (_clock.Elapsed >= _duration)
                {
                    _completion.TrySetResult(Read());
                    return;
                }
            }
            else
            {
                _view.FrameStatistics.ReadAndReset();
                _clock.Start();
            }

            if (_input is not null && !_view.DispatcherQueue.TryEnqueue(_issue))
            {
                throw new InvalidOperationException("The view's dispatcher queue no longer accepts work.");
            }
        }
        catch (Exception failure)
        {
            _completion.TrySetException(failure);
        }
    }

    /// <summary>Records one input at the moment it is issued, then sends it, unless the window has closed.</summary>
    /// <remarks>Runs from the dispatcher queue, behind the tick that posted it; a failure ends the phase.</remarks>
    private void Issue()
    {
        if (_completion.Task.IsCompleted)
        {
            return;
        }

        try
        {
            _view.FrameStatistics.RecordInput();
            _inputs++;
            _input!(_clock.Elapsed);
        }
        catch (Exception failure)
        {
            _completion.TrySetException(failure);
        }
    }

    /// <summary>Reads the newest frame's draw count, then the window's statistics, starting a new window.</summary>
    private ViewerTimingTickReading Read()
    {
        var statistics = _view.FrameStatistics;
        var newest = new NativeViewportFrameTiming[1];
        var kept = statistics.CopyFrames(newest);
        var window = statistics.ReadAndReset();
        int? draws = kept == 1 && newest[0].DrawCount >= 0 ? newest[0].DrawCount : null;
        return new ViewerTimingTickReading(window, draws, _ticks, _inputs);
    }
}
