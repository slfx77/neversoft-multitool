using System.Runtime.ExceptionServices;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Retains VID1's decode-ahead cadence independently of native sample ownership.</summary>
/// <remarks>
/// Normal frames use twenty-four queued frames and thirty-two output slots. The explicit pixel budget includes
/// all output slots and the last-good recovery image; larger frames reduce capacity, never their dimensions.
/// Read and seek calls are serialized by the owning decoded-media session. Disposal drains the worker.
/// </remarks>
internal sealed class Vid1DecodeQueue : IAsyncDisposable
{
    private static readonly TimeSpan PrerollTimeout = TimeSpan.FromMilliseconds(500);
    private readonly object _gate = new();
    private readonly int _width;
    private readonly int _height;
    private readonly int _frameCount;
    private readonly double _frameRate;
    private readonly Func<Memory<byte>, CancellationToken, bool> _decode;
    private readonly Func<int, CancellationToken, int> _seek;
    private readonly TimeProvider _time;
    private readonly Queue<byte[]> _free = new();
    private readonly Queue<(int Ordinal, byte[] Pixels)> _frames = new();
    private readonly byte[] _lastGood;
    private TaskCompletionSource _changed = NewSignal();
    private TaskCompletionSource<int> _positioned = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource _generation = new();
    private Task _worker = Task.CompletedTask;
    private Task? _stopping;
    private byte[]? _borrowed;
    private Exception? _failure;
    private bool _hasLastGood;
    private bool _ended;
    private bool _faulted;
    private bool _disposed;

    /// <summary>Allocates the bounded output pool and starts one serialized codec worker at presentation ordinal zero.</summary>
    /// <param name="width">Original coded width, without poster limits.</param>
    /// <param name="height">Original coded height.</param>
    /// <param name="frameCount">Declared presentation frame count.</param>
    /// <param name="frameRate">The existing decoder's positive frame rate.</param>
    /// <param name="decode">Writes one BGRA frame; false retains the legacy last-good-frame recovery policy.</param>
    /// <param name="seek">Resets interrupted codec state and returns the actual resumed presentation ordinal.</param>
    /// <param name="timeProvider">Clock for the six-frame, full reduced queue or 500 ms readiness gate.</param>
    /// <param name="maximumBufferBytes">Total output-pool and last-good pixel budget; codec reference planes are separate.</param>
    internal Vid1DecodeQueue(int width, int height, int frameCount, double frameRate,
        Func<Memory<byte>, CancellationToken, bool> decode, Func<int, CancellationToken, int> seek,
        TimeProvider? timeProvider = null, long maximumBufferBytes = 128 * 1024 * 1024)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameCount);
        if (!double.IsFinite(frameRate) || frameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameRate));
        }
        ArgumentNullException.ThrowIfNull(decode);
        ArgumentNullException.ThrowIfNull(seek);
        var bytes = AdmitFrameBytes(width, height, maximumBufferBytes);
        BufferCapacity = (int)Math.Min(32, maximumBufferBytes / bytes - 1);
        QueueCapacity = Math.Min(24, BufferCapacity);
        AllocatedPixelBytes = (BufferCapacity + 1L) * bytes;
        _width = width;
        _height = height;
        _frameCount = frameCount;
        _frameRate = frameRate;
        _decode = decode;
        _seek = seek;
        _time = timeProvider ?? TimeProvider.System;
        _lastGood = new byte[bytes];
        for (var index = 0; index < BufferCapacity; index++)
        {
            _free.Enqueue(new byte[bytes]);
        }
        Start(0, reposition: false);
    }

    /// <summary>The ready-frame bound after applying the explicit pixel budget.</summary>
    internal int QueueCapacity { get; }
    /// <summary>The allocated output-slot count, separate from the recovery image and codec reference planes.</summary>
    internal int BufferCapacity { get; }
    /// <summary>Exact retained bytes in output slots plus the recovery image.</summary>
    internal long AllocatedPixelBytes { get; }
    /// <summary>The current complete-frame count, observed without reading a mutable queue.</summary>
    internal int QueuedFrameCount { get { lock (_gate) { return _frames.Count; } } }

    /// <summary>Admits original dimensions before allocating codec planes or the queue's pixel storage.</summary>
    internal static int AdmitFrameBytes(int width, int height, long maximumBufferBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var bytes = checked((long)width * height * 4);
        if (bytes > Array.MaxLength || maximumBufferBytes / bytes < 2)
        {
            throw new NotSupportedException("VID1 pixels require an output slot and recovery frame within the pixel budget.");
        }
        return (int)bytes;
    }

    /// <summary>Waits for six frames or a full reduced queue, codec EOF, or the existing 500 ms readiness timeout.</summary>
    /// <param name="cancellationToken">Cancels and drains decode-ahead before returning cancellation.</param>
    internal async Task PrimeAsync(CancellationToken cancellationToken = default)
    {
        Validate(cancellationToken);
        try
        {
            await WaitForPrerollAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _faulted = true;
            await StopAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Returns one borrowed RGBA slot; the worker cannot recycle it until the next read or seek.</summary>
    /// <param name="cancellationToken">Cancels waiting and drains the current decode generation.</param>
    /// <returns>An emission-ordinal frame or null after the declared/recovered stream ends.</returns>
    internal async ValueTask<VideoFrame?> ReadAsync(CancellationToken cancellationToken = default)
    {
        Validate(cancellationToken);
        lock (_gate)
        {
            RecycleBorrowed();
            Signal();
        }
        try
        {
            while (true)
            {
                Task changed;
                lock (_gate)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    cancellationToken.ThrowIfCancellationRequested();
                    ThrowWorkerFailure();
                    if (_frames.TryDequeue(out var frame))
                    {
                        _borrowed = frame.Pixels;
                        Signal();
                        return new VideoFrame(new DecodedImage(_width, _height, frame.Pixels),
                            TimeSpan.FromSeconds(frame.Ordinal / _frameRate), TimeSpan.FromSeconds(1.0 / _frameRate));
                    }
                    if (_ended)
                    {
                        return null;
                    }
                    changed = _changed.Task;
                }
                await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            _faulted = true;
            await StopAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Drains old work, discards old slots and waits for the actual seek plus its capacity-aware readiness gate.</summary>
    /// <param name="target">The clamped presentation ordinal to resume.</param>
    /// <param name="cancellationToken">Cancels replay and drains the worker before completion.</param>
    /// <returns>The provider's actual resumed ordinal.</returns>
    internal async Task<int> SeekAsync(int target, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegative(target);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(target, _frameCount);
        _faulted = true;
        await StopAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            RecycleBorrowed();
            while (_frames.TryDequeue(out var frame))
            {
                _free.Enqueue(frame.Pixels);
            }
            _hasLastGood = false;
            _ended = false;
            _failure = null;
            _generation.Dispose();
            _generation = new CancellationTokenSource();
            _positioned = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            _stopping = null;
            Start(target, reposition: true);
        }
        try
        {
            await WaitForPrerollAsync(cancellationToken).ConfigureAwait(false);
            var actual = await _positioned.Task.ConfigureAwait(false);
            _faulted = false;
            return actual;
        }
        catch
        {
            await StopAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Retires prefetch after a canceled audio operation; a successful seek can start a new generation.</summary>
    internal Task CancelAsync()
    {
        _faulted = true;
        return StopAsync();
    }

    /// <summary>Stops admission and waits for every codec call before releasing the reusable slots.</summary>
    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            _disposed = true;
            Signal();
        }
        await StopAsync().ConfigureAwait(false);
        lock (_gate)
        {
            _borrowed = null;
            _frames.Clear();
            _free.Clear();
            _generation.Dispose();
        }
    }

    /// <summary>Creates a continuation-safe broadcast signal, always accessed under the queue lock.</summary>
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Notifies all current readers, readiness waits and the blocked producer.</summary>
    private void Signal()
    {
        var previous = _changed;
        _changed = NewSignal();
        previous.TrySetResult();
    }

    /// <summary>Returns a previously borrowed slot only at the next serialized read/seek boundary.</summary>
    private void RecycleBorrowed()
    {
        if (_borrowed is not null)
        {
            _free.Enqueue(_borrowed);
            _borrowed = null;
        }
    }

    /// <summary>Rejects closed or interrupted generations before any cursor or sample ownership changes.</summary>
    private void Validate(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_faulted)
        {
            throw new InvalidOperationException("Seek the VID1 decoder after an interrupted operation.");
        }
    }

    /// <summary>Preserves a worker failure's original exception and stack at the next consumer boundary.</summary>
    private void ThrowWorkerFailure()
    {
        if (_failure is not null)
        {
            ExceptionDispatchInfo.Capture(_failure).Throw();
        }
    }

    /// <summary>Starts the sole worker; the prior generation has already drained before a seek calls this method.</summary>
    private void Start(int target, bool reposition)
    {
        var token = _generation.Token;
        _worker = Task.Run(() => ProduceAsync(target, reposition, token), CancellationToken.None);
    }

    /// <summary>Runs frame decoding off the caller thread, pausing whenever either queue capacity or free slots is exhausted.</summary>
    private async Task ProduceAsync(int target, bool reposition, CancellationToken token)
    {
        byte[]? slot = null;
        try
        {
            var ordinal = reposition ? _seek(target, token) : 0;
            token.ThrowIfCancellationRequested();
            if (ordinal < 0 || ordinal >= _frameCount)
            {
                throw new InvalidDataException("VID1 could not reach the requested presentation frame.");
            }
            _positioned.TrySetResult(ordinal);
            while (true)
            {
                Task? changed = null;
                lock (_gate)
                {
                    token.ThrowIfCancellationRequested();
                    if (ordinal >= _frameCount)
                    {
                        _ended = true;
                        Signal();
                        return;
                    }
                    if (_frames.Count >= QueueCapacity || !_free.TryDequeue(out slot))
                    {
                        changed = _changed.Task;
                    }
                }
                if (changed is not null)
                {
                    await changed.WaitAsync(token).ConfigureAwait(false);
                    continue;
                }
                bool decoded;
                try
                {
                    decoded = _decode(slot!, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    decoded = false;
                }
                token.ThrowIfCancellationRequested();
                if (decoded)
                {
                    for (var offset = 0; offset < slot!.Length; offset += 4)
                    {
                        if ((offset & 0xFFFF) == 0)
                        {
                            token.ThrowIfCancellationRequested();
                        }
                        (slot[offset], slot[offset + 2]) = (slot[offset + 2], slot[offset]);
                    }
                    slot.CopyTo(_lastGood, 0);
                    _hasLastGood = true;
                }
                else if (_hasLastGood)
                {
                    _lastGood.CopyTo(slot!, 0);
                }
                else
                {
                    lock (_gate)
                    {
                        _ended = true;
                        Signal();
                    }
                    return;
                }
                lock (_gate)
                {
                    token.ThrowIfCancellationRequested();
                    _frames.Enqueue((ordinal++, slot!));
                    slot = null;
                    Signal();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _positioned.TrySetCanceled(token);
        }
        catch (Exception failure)
        {
            lock (_gate)
            {
                _failure = failure;
                _ended = true;
            }
            _positioned.TrySetException(failure);
        }
        finally
        {
            lock (_gate)
            {
                if (slot is not null)
                {
                    _free.Enqueue(slot);
                }
                Signal();
            }
        }
    }

    /// <summary>Uses the existing readiness deadline without consuming frames or moving the audio cursor.</summary>
    private async Task WaitForPrerollAsync(CancellationToken cancellationToken)
    {
        using var timerCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var timeout = Task.Delay(PrerollTimeout, _time, timerCancellation.Token);
        try
        {
            await _positioned.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            while (true)
            {
                Task changed;
                lock (_gate)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    ThrowWorkerFailure();
                    if (_frames.Count >= Math.Min(6, QueueCapacity) || _ended || timeout.IsCompleted)
                    {
                        return;
                    }
                    changed = _changed.Task;
                }
                await Task.WhenAny(changed, timeout).WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            await timerCancellation.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Shares one cancellation/drain attempt for the current generation.</summary>
    private Task StopAsync()
    {
        lock (_gate)
        {
            return _stopping ??= StopWorkerAsync(_generation, _worker);
        }
    }

    /// <summary>Waits for cooperative codec cancellation before declaring its buffers or inputs retired.</summary>
    private static async Task StopWorkerAsync(CancellationTokenSource cancellation, Task worker)
    {
        await cancellation.CancelAsync().ConfigureAwait(false);
        await worker.ConfigureAwait(false);
    }
}
