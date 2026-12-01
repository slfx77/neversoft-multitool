// SPDX-License-Identifier: 0BSD

using System.Diagnostics;

namespace NeversoftMultitool;

/// <summary>Samples an authored level clock without queuing late preview frames.</summary>
internal sealed class LevelMapPlayback
{
    private CancellationTokenSource? _active;

    internal bool IsPlaying => _active is not null;

    internal async Task RunAsync(int startMilliseconds, Func<int, CancellationToken, Task> render,
        Func<bool> isCurrent, Action refresh)
    {
        if (_active is not null)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        _active = cancellation;
        try
        {
            refresh();
            var clock = Stopwatch.StartNew();
            while (!token.IsCancellationRequested && isCurrent())
            {
                var elapsed = startMilliseconds + clock.ElapsedMilliseconds;
                var milliseconds = (int)Math.Min(elapsed, int.MaxValue);
                await render(milliseconds, token);
                if (milliseconds == int.MaxValue)
                {
                    break;
                }

                // Render the current clock after a slow frame rather than queuing missed frames.
                await Task.Delay(33, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_active, cancellation))
            {
                _active = null;
                refresh();
            }
        }
    }

    internal void Stop()
    {
        var active = _active;
        _active = null;
        active?.Cancel();
    }
}
