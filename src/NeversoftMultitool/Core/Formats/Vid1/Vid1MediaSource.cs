#if WINDOWS_GUI
using System.Buffers;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>
///     Direct WinUI playback source for GameCube VID1 streams.
///     A dedicated worker thread decodes ahead into a bounded frame queue;
///     sample requests that outrun the decoder take a deferral instead of
///     blocking the media pipeline (the old synchronous design froze playback
///     whenever decode fell behind real time, and ended the stream outright on
///     any mid-stream decode hiccup). Seeks reposition on the worker: forward
///     seeks fast-forward the decoder, backward seeks restart it (VID1 frames
///     are inter-predicted with no random access), so scrubbing never stalls
///     the UI thread. Startup avoids stutter two ways: the pipeline's initial
///     Starting at position 0 reuses the pre-decoded queue instead of
///     repositioning (<see cref="Vid1StartupSeekPolicy" />), and every Starting
///     handshake holds a deferral until a small pre-roll of frames is queued.
/// </summary>
public sealed class Vid1MediaSource : IDisposable
{
    private const int QueueDepth = 24;
    // Extra slots cover samples still in flight while WinUI requests the next frame.
    private const int VideoBufferCount = QueueDepth + 8;
    // Frames the queue should hold before a Starting handshake completes
    // (~200 ms at 29.97 fps) — enough headroom that the reorder hold and an
    // occasional slow decode don't make the opening cadence uneven.
    private const int PrerollFrameCount = 6;
    // Safety valve: a short or broken file (or a decoder stall) must still
    // start rather than hold the pipeline's Starting handshake open forever.
    private static readonly TimeSpan PrerollTimeout = TimeSpan.FromMilliseconds(500);

    private readonly Vid1AudioExtractor.Vid1PcmAudio? _audio;
    private readonly Vid1VideoFile _file;
    private readonly double _frameRate;
    private readonly Queue<VideoBufferSlot> _freeVideoBuffers = new(VideoBufferCount);
    private readonly byte[] _lastGoodFrame;
    private readonly Vid1BgraPresentationFrameProvider _provider;
    private readonly object _sync = new();
    private readonly VideoBufferSlot[] _videoBuffers = new VideoBufferSlot[VideoBufferCount];
    private readonly Queue<QueuedVideoFrame> _videoQueue = new(VideoBufferCount);
    private int _audioByteOffset;
    private bool _disposed;
    private int _activeSeekIndex = -1;
    private readonly bool _traceStartup = Environment.GetEnvironmentVariable("NMT_VID_STARTUP_TRACE") is "1" or "buffered";
    private readonly List<StartupTrace>? _bufferedStartupTrace =
        Environment.GetEnvironmentVariable("NMT_VID_STARTUP_TRACE") == "buffered" ? new(2048) : null;
    private int _traceEvents;
    private int _bufferedTraceNext;
    private bool _endOfStream;
    private bool _hasLastGoodFrame;
    private int _nextDecodeIndex;
    private MediaStreamSourceSampleRequestDeferral? _pendingVideoDeferral;
    private MediaStreamSourceSampleRequest? _pendingVideoRequest;
    private int _pendingSeekIndex = -1;
    private bool _startHandled;
    private StartingRequest _startingRequest = new(0, TimeSpan.Zero);
    private long _configuredStartingVersion;
    private long _readyStartingVersion;
    private int _requestedPresentationIndex;

    /// <summary>Publishes native Starting identity before source mutation or a possible reentrant completion.</summary>
    internal event Action<Vid1MediaSource, TimeSpan?, long>? StartingRequested;

    /// <summary>Publishes a target sample's submission once per request, outside the decode lock.</summary>
    internal event Action<Vid1MediaSource, long>? StartingReady;

    /// <summary>The coherent explicit request published before its controller notification.</summary>
    internal StartingRequest CurrentStartingRequest => Volatile.Read(ref _startingRequest);

    /// <summary>An immutable native target and its source-owned request version.</summary>
    internal sealed record StartingRequest(long Version, TimeSpan Position);

    /// <summary>Reports whether the exact native request has delivered its target video sample.</summary>
    /// <param name="version">The source version received in StartingRequested.</param>
    /// <returns>True only after the target sample for that request is ready for the native pipeline.</returns>
    internal bool IsStartingReady(long version) =>
        !Volatile.Read(ref _disposed) && CurrentStartingRequest.Version == version &&
        Volatile.Read(ref _readyStartingVersion) == version;
    private MediaStreamSourceStartingRequestDeferral? _startingDeferral;
    private int _startingDeferralGeneration;
    private Timer? _startingDeferralTimer;
    private Thread? _worker;

    private Vid1MediaSource(Vid1VideoFile file, Vid1AudioExtractor.Vid1PcmAudio? audio)
    {
        _file = file;
        _audio = audio;
        _frameRate = file.FrameRate;
        var videoFrameByteLength = file.Width * file.Height * 4;
        _lastGoodFrame = new byte[videoFrameByteLength];
        _provider = new Vid1BgraPresentationFrameProvider(file, enableSeekAnchors: true);

        for (var i = 0; i < _videoBuffers.Length; i++)
        {
            var slot = new VideoBufferSlot(this, videoFrameByteLength);
            _videoBuffers[i] = slot;
            _freeVideoBuffers.Enqueue(slot);
        }
    }

    public void Dispose()
    {
        Thread? worker;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            TraceStartupLocked("dispose-buffers", _freeVideoBuffers.Count);
            _disposed = true;
            worker = _worker;
            _worker = null;
            CompletePendingVideoRequestLocked(deliver: false);
            CompleteStartingDeferralLocked();
            Monitor.PulseAll(_sync);
        }

        worker?.Join(TimeSpan.FromSeconds(3));

        lock (_sync)
        {
            RecycleQueuedVideoBuffersLocked();

            foreach (var slot in _videoBuffers)
            {
                if (slot.State == VideoBufferSlotState.InFlight)
                {
                    slot.ReleaseWhenAvailable = true;
                    continue;
                }

                slot.ReleaseToPool();
            }

            _freeVideoBuffers.Clear();
        }
        if (_bufferedStartupTrace is not null)
        {
            var first = _bufferedStartupTrace.Count == 2048 ? _bufferedTraceNext : 0;
            for (var index = 0; index < _bufferedStartupTrace.Count; index++)
            {
                WriteStartupTrace(_bufferedStartupTrace[(first + index) % _bufferedStartupTrace.Count]);
            }
            _bufferedStartupTrace.Clear();
        }
    }

    public static MediaSource? Create(string filePath) => Create(filePath, out _);

    /// <summary>Creates the media source and exposes its exact owner for source-owned command coordination.</summary>
    /// <param name="filePath">The VID file to decode.</param>
    /// <param name="owner">The corresponding owner, or null when parsing fails. The returned media source owns its lifetime.</param>
    /// <returns>The playable source, or null when the file is not a valid VID stream.</returns>
    internal static MediaSource? Create(string filePath, out Vid1MediaSource? owner)
    {
        owner = null;
        if (!Vid1VideoFile.TryParse(filePath, out var file, out _))
        {
            return null;
        }

        Vid1AudioExtractor.Vid1PcmAudio? audio = null;
        if (Vid1AudioExtractor.TryDecodeToPcm16(filePath, out var decodedAudio, out _))
        {
            audio = decodedAudio;
        }

        var source = new Vid1MediaSource(file!, audio);
        var videoProps = VideoEncodingProperties.CreateUncompressed(
            MediaEncodingSubtypes.Bgra8,
            (uint)file!.Width,
            (uint)file.Height);
        videoProps.FrameRate.Numerator = (uint)Math.Round(file.FrameRate * 100);
        videoProps.FrameRate.Denominator = 100;

        var videoDescriptor = new VideoStreamDescriptor(videoProps);
        MediaStreamSource streamSource;

        if (audio is { Pcm16.Length: > 0 })
        {
            var audioProps = AudioEncodingProperties.CreatePcm(
                (uint)audio.SampleRate,
                (uint)audio.Channels,
                16);
            var audioDescriptor = new AudioStreamDescriptor(audioProps);
            streamSource = new MediaStreamSource(videoDescriptor, audioDescriptor);
        }
        else
        {
            streamSource = new MediaStreamSource(videoDescriptor);
        }

        streamSource.CanSeek = true;
        streamSource.Duration = file.Duration;
        // Pre-roll is enforced via the Starting deferral (see OnStarting), not
        // BufferTime: pipeline-side buffering of uncompressed BGRA frames is
        // expensive and adds latency to every seek, not just the first start.
        streamSource.BufferTime = TimeSpan.Zero;
        streamSource.SampleRequested += source.OnSampleRequested;
        streamSource.Starting += source.OnStarting;
        streamSource.Closed += source.OnClosed;
        if (source._traceStartup)
        {
            streamSource.SampleRendered += source.OnSampleRendered;
            streamSource.Paused += source.OnPaused;
        }

        source.StartWorker();
        owner = source;
        return MediaSource.CreateFromMediaStreamSource(streamSource);
    }

    private void StartWorker()
    {
        var worker = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "Vid1 decode"
        };
        _worker = worker;
        worker.Start();
    }

    /// <summary>Continues a native null start without rewinding, or applies an explicit seek before releasing pre-roll.</summary>
    /// <param name="sender">The owned native stream whose timeline is starting.</param>
    /// <param name="args">Its explicit seek or null continuation request.</param>
    /// <remarks>A new Starting cancels outstanding sample requests; their deferrals must complete without consuming queued frames.</remarks>
    private void OnStarting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args)
    {
        var requestedPosition = args.Request.StartPosition;
        var version = requestedPosition is { } target
            ? PublishStartingRequest(target).Version : CurrentStartingRequest.Version;
        // Do not acquire the controller's ownership lock while holding the decode lock.
        StartingRequested?.Invoke(this, requestedPosition, version);
        lock (_sync)
        {
            TraceStartupLocked("starting", args.Request.StartPosition?.TotalSeconds);
            var canceledDeferral = _pendingVideoDeferral;
            _pendingVideoRequest = null;
            _pendingVideoDeferral = null;
            canceledDeferral?.Complete();

            if (args.Request.StartPosition is not { } position)
            {
                // Native resume requests use null: neither queue state nor the PCM offset may rewind.
                // Report the earliest upcoming timestamp across selected streams, including a seek
                // that the worker is already applying when this continuation arrives.
                var nextVideoIndex = _nextDecodeIndex;
                if (_pendingSeekIndex >= 0)
                {
                    nextVideoIndex = _pendingSeekIndex;
                }
                else if (_activeSeekIndex >= 0)
                {
                    nextVideoIndex = _activeSeekIndex;
                }
                else if (_videoQueue.Count > 0)
                {
                    nextVideoIndex = _videoQueue.Peek().PresentationIndex;
                }
                var actual = TimeSpan.FromSeconds(nextVideoIndex / _frameRate);
                if (_audio is { Pcm16.Length: > 0 })
                {
                    var audioPosition = TimeSpan.FromSeconds((double)_audioByteOffset / _audio.BytesPerSecond);
                    if (audioPosition < actual)
                    {
                        actual = audioPosition;
                    }
                }
                args.Request.SetActualStartPosition(actual);
                TraceStartupLocked("continue", actual.TotalSeconds);
                _startHandled = true;
                BeginStartingPrerollLocked(args.Request);
                Monitor.PulseAll(_sync);
                return;
            }

            var presentationIndex = Math.Clamp((int)(position.TotalSeconds * _frameRate),
                0, Math.Max(0, _file.FrameCount - 1));
            _configuredStartingVersion = version;
            _requestedPresentationIndex = presentationIndex;
            var requested = TimeSpan.FromSeconds(presentationIndex / _frameRate);
            _audioByteOffset = ComputeAudioOffset(requested);
            // PCM alignment can round its first sample slightly below the video timestamp.
            var actualStart = _audio is { Pcm16.Length: > 0 }
                ? TimeSpan.FromSeconds((double)_audioByteOffset / _audio.BytesPerSecond) : requested;
            args.Request.SetActualStartPosition(actualStart);

            var queueHeadIndex = _videoQueue.Count > 0 ? _videoQueue.Peek().PresentationIndex : -1;
            var redundantStart = Vid1StartupSeekPolicy.IsRedundantStartAtZero(
                presentationIndex, repositionPending: _pendingSeekIndex >= 0 || _activeSeekIndex >= 0,
                queueHeadIndex, startHandledBefore: _startHandled);
            _startHandled = true;
            if (!redundantStart)
            {
                _pendingSeekIndex = presentationIndex;
            }
            TraceStartupLocked(redundantStart ? "keep-initial" : "seek", actualStart.TotalSeconds);
            BeginStartingPrerollLocked(args.Request);
            Monitor.PulseAll(_sync);
        }
    }

    /// <summary>Publishes an explicit native target and version atomically before notifying consumers.</summary>
    /// <param name="position">The target from the native Starting request.</param>
    /// <returns>The exact immutable request installed by this invocation.</returns>
    private StartingRequest PublishStartingRequest(TimeSpan position)
    {
        var prior = CurrentStartingRequest;
        while (true)
        {
            var next = new StartingRequest(prior.Version + 1, position);
            var observed = Interlocked.CompareExchange(ref _startingRequest, next, prior);
            if (ReferenceEquals(observed, prior))
            {
                return next;
            }
            prior = observed;
        }
    }

    /// <summary>Records opt-in bounded native startup evidence without affecting normal playback output.</summary>
    /// <param name="eventName">The fixed diagnostic event name.</param>
    /// <param name="seconds">A requested, reported or sample timestamp, or native render lag.</param>
    /// <remarks>Requires the stream lock. Mode 1 writes the first 2048 records immediately; buffered mode keeps the latest 2048 until disposal.</remarks>
    private void TraceStartupLocked(string eventName, double? seconds = null)
    {
        if (!_traceStartup || _disposed || (_bufferedStartupTrace is null && _traceEvents >= 2048))
        {
            return;
        }
        var record = new StartupTrace(DateTime.UtcNow, eventName, seconds, _nextDecodeIndex,
            _videoQueue.Count > 0 ? _videoQueue.Peek().PresentationIndex : -1,
            _videoQueue.Count, _audioByteOffset, _pendingSeekIndex, _activeSeekIndex);
        if (_bufferedStartupTrace is not null)
        {
            if (_bufferedStartupTrace.Count < 2048)
            {
                _bufferedStartupTrace.Add(record);
            }
            else
            {
                _bufferedStartupTrace[_bufferedTraceNext] = record;
            }
            _bufferedTraceNext = (_bufferedTraceNext + 1) % 2048;
            return;
        }
        _traceEvents++;
        WriteStartupTrace(record);
    }

    /// <summary>Serializes a captured diagnostic record without reading mutable stream state.</summary>
    /// <param name="record">The bounded captured native event.</param>
    private static void WriteStartupTrace(StartupTrace record)
    {
        try
        {
            Console.Error.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"NMT_VID_STARTUP\t{record.Utc:O}\t{record.Event}\t{record.Seconds}\t{record.Next}\t{record.Head}\t{record.Count}\t{record.Audio}\t{record.Pending}\t{record.Active}"));
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // Optional diagnostic output must not interrupt an otherwise valid native stream.
        }
    }

    /// <summary>Records the native renderer's measured sample lag only when startup tracing was explicitly enabled.</summary>
    /// <param name="sender">The owned native stream publishing rendering feedback.</param>
    /// <param name="args">The platform's observed lag; this is independent of safe buffer reuse.</param>
    private void OnSampleRendered(MediaStreamSource sender, MediaStreamSourceSampleRenderedEventArgs args)
    {
        lock (_sync)
        {
            TraceStartupLocked("render-lag", args.SampleLag.TotalSeconds);
        }
    }

    /// <summary>Records native source suspension only when the bounded diagnostic was explicitly enabled.</summary>
    /// <param name="sender">The owned stream whose sample requests have paused.</param>
    /// <param name="args">The platform's unused event payload.</param>
    private void OnPaused(MediaStreamSource sender, object args)
    {
        lock (_sync)
        {
            TraceStartupLocked("paused");
        }
    }

    /// <summary>
    ///     Pre-roll: holds the Starting handshake open (via its deferral) until
    ///     the queue has <see cref="PrerollFrameCount" /> frames in hand, so the
    ///     first sample requests are served from a warm queue instead of racing
    ///     the decoder frame-by-frame. <see cref="PrerollTimeout" /> bounds the
    ///     wait so short or broken files still start.
    /// </summary>
    private void BeginStartingPrerollLocked(MediaStreamSourceStartingRequest request)
    {
        CompleteStartingDeferralLocked();

        if (_disposed)
        {
            return;
        }

        var repositioning = _pendingSeekIndex >= 0 || _activeSeekIndex >= 0;
        if (!repositioning && (_endOfStream || _videoQueue.Count >= PrerollFrameCount))
        {
            return;
        }

        _startingDeferral = request.GetDeferral();
        var generation = ++_startingDeferralGeneration;
        _startingDeferralTimer = new Timer(
            _ => OnStartingPrerollTimeout(generation),
            null,
            PrerollTimeout,
            Timeout.InfiniteTimeSpan);
    }

    private void OnStartingPrerollTimeout(int generation)
    {
        lock (_sync)
        {
            // A disposed Timer can still have a queued callback; the generation
            // check keeps it from completing a newer handshake early.
            if (generation != _startingDeferralGeneration)
            {
                return;
            }

            // The worker path already waits for repositioning. The timeout must do the same:
            // releasing it mid-seek lets PCM prefetch run ahead of the first video sample.
            // Worker completion, end-of-stream and disposal still retire this handshake.
            if (_pendingSeekIndex >= 0 || _activeSeekIndex >= 0)
            {
                TraceStartupLocked("preroll-await-seek");
                return;
            }
            CompleteStartingDeferralLocked();
        }
    }

    /// <summary>Worker → pipeline handoff once the pre-roll target is met (or the stream ended).</summary>
    private void TryCompleteStartingPrerollLocked()
    {
        if (_startingDeferral == null)
        {
            return;
        }

        // An unconsumed seek means the queue is about to be recycled — keep
        // holding until frames for the new position land.
        if (_pendingSeekIndex >= 0 || _activeSeekIndex >= 0)
        {
            return;
        }

        if (!_endOfStream && !_disposed && _videoQueue.Count < PrerollFrameCount)
        {
            return;
        }

        CompleteStartingDeferralLocked();
    }

    private void CompleteStartingDeferralLocked()
    {
        _startingDeferralGeneration++;
        _startingDeferralTimer?.Dispose();
        _startingDeferralTimer = null;
        var completedDeferral = _startingDeferral;
        _startingDeferral = null;
        if (completedDeferral is not null)
        {
            TraceStartupLocked("preroll-complete");
        }
        // Completing a native request can synchronously announce its successor.
        completedDeferral?.Complete();
    }

    private void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
    {
        if (args.Request.StreamDescriptor is VideoStreamDescriptor)
        {
            ProvideVideoSample(args.Request);
        }
        else if (args.Request.StreamDescriptor is AudioStreamDescriptor)
        {
            ProvideAudioSample(args.Request);
        }
    }

    private void ProvideVideoSample(MediaStreamSourceSampleRequest request)
    {
        lock (_sync)
        {
            TraceStartupLocked("video-request", _freeVideoBuffers.Count);
            if (_videoQueue.Count > 0)
            {
                DeliverVideoSampleLocked(request);
                return;
            }

            if (_endOfStream || _disposed)
            {
                request.Sample = null;
                return;
            }

            // Decoder hasn't caught up — defer; the worker completes this as
            // soon as the next frame lands in the queue.
            _pendingVideoRequest = request;
            _pendingVideoDeferral = request.GetDeferral();
            TraceStartupLocked("video-deferred", _freeVideoBuffers.Count);
            Monitor.PulseAll(_sync);
        }
    }

    private void DeliverVideoSampleLocked(MediaStreamSourceSampleRequest request)
    {
        var queued = _videoQueue.Dequeue();
        var slot = queued.Slot;
        var timestamp = TimeSpan.FromSeconds(queued.PresentationIndex / _frameRate);
        var sample = MediaStreamSample.CreateFromBuffer(slot.BufferView, timestamp);
        // These are complete decoded BGRA frames, independent of other native samples.
        sample.KeyFrame = true;
        slot.AttachToSample(sample);
        sample.Duration = TimeSpan.FromSeconds(1.0 / _frameRate);
        long readyVersion = 0;
        // Publish before assigning Sample: the native setter can synchronously complete the seek.
        if (queued.PresentationIndex == _requestedPresentationIndex && _pendingSeekIndex < 0 && _activeSeekIndex < 0)
        {
            if (_readyStartingVersion != _configuredStartingVersion)
            {
                readyVersion = _configuredStartingVersion;
            }
            Volatile.Write(ref _readyStartingVersion, _configuredStartingVersion);
        }
        request.Sample = sample;
        if (readyVersion != 0)
        {
            // The notification must not acquire a controller lock while this thread owns _sync.
            // Its captured version lets consumers reject a newer Starting or retired source.
            ThreadPool.QueueUserWorkItem(static state =>
                state.Source.StartingReady?.Invoke(state.Source, state.Version),
                (Source: this, Version: readyVersion), preferLocal: false);
        }
        TraceStartupLocked("video-sample", timestamp.TotalSeconds);
        Monitor.PulseAll(_sync);
    }

    /// <summary>Worker → pipeline handoff when a deferred request is waiting.</summary>
    private void CompletePendingVideoRequestLocked(bool deliver)
    {
        if (_pendingVideoDeferral == null)
        {
            return;
        }

        if (deliver && _videoQueue.Count == 0 && !_endOfStream)
        {
            return;
        }

        // Retire the exact request before either native call can request another sample.
        // Clearing these fields afterward would discard a reentrant successor request.
        var completedRequest = _pendingVideoRequest!;
        var completedDeferral = _pendingVideoDeferral;
        _pendingVideoRequest = null;
        _pendingVideoDeferral = null;
        try
        {
            if (deliver && _videoQueue.Count > 0)
            {
                DeliverVideoSampleLocked(completedRequest);
            }
            else
            {
                completedRequest.Sample = null;
            }
        }
        finally
        {
            completedDeferral.Complete();
        }
    }

    private void ProvideAudioSample(MediaStreamSourceSampleRequest request)
    {
        lock (_sync)
        {
            if (_audio == null || _audioByteOffset >= _audio.Pcm16.Length)
            {
                request.Sample = null;
                return;
            }

            var bytesPerVideoFrame = Math.Max(1, (int)(_audio.BytesPerSecond / _frameRate));
            bytesPerVideoFrame -= bytesPerVideoFrame % (_audio.Channels * 2);
            if (bytesPerVideoFrame <= 0)
            {
                bytesPerVideoFrame = _audio.Channels * 2;
            }

            var chunkSize = Math.Min(bytesPerVideoFrame, _audio.Pcm16.Length - _audioByteOffset);
            chunkSize -= chunkSize % (_audio.Channels * 2);
            if (chunkSize <= 0)
            {
                request.Sample = null;
                return;
            }

            var timestamp = TimeSpan.FromSeconds((double)_audioByteOffset / _audio.BytesPerSecond);
            var duration = TimeSpan.FromSeconds((double)chunkSize / _audio.BytesPerSecond);
            var sample = MediaStreamSample.CreateFromBuffer(_audio.Pcm16.AsBuffer(_audioByteOffset, chunkSize), timestamp);
            // PCM chunks are independently decodable; native seek cleanpoints are not VID bitstream I-frames.
            sample.KeyFrame = true;
            sample.Duration = duration;
            request.Sample = sample;

            _audioByteOffset += chunkSize;
            TraceStartupLocked("audio-sample", timestamp.TotalSeconds);
        }
    }

    private void OnClosed(MediaStreamSource sender, MediaStreamSourceClosedEventArgs args)
    {
        Dispose();
    }

    // ─── Decode worker ────────────────────────────────────────────────────

    private void WorkerLoop()
    {
        while (true)
        {
            VideoBufferSlot? slot = null;
            int seekTarget;

            lock (_sync)
            {
                while (true)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    seekTarget = _pendingSeekIndex;
                    if (seekTarget >= 0)
                    {
                        _pendingSeekIndex = -1;
                        _activeSeekIndex = seekTarget;
                        _endOfStream = false;
                        RecycleQueuedVideoBuffersLocked();
                        break;
                    }

                    if (!_endOfStream && _videoQueue.Count < QueueDepth && _freeVideoBuffers.Count > 0)
                    {
                        slot = _freeVideoBuffers.Dequeue();
                        slot.MarkQueued();
                        break;
                    }

                    Monitor.Wait(_sync);
                }
            }

            if (seekTarget >= 0)
            {
                Reposition(seekTarget);
                lock (_sync)
                {
                    _activeSeekIndex = -1;
                    TraceStartupLocked("reposition-complete", seekTarget / _frameRate);
                    TryCompleteStartingPrerollLocked();
                }
                continue;
            }

            DecodeIntoSlot(slot!);
        }
    }

    /// <summary>
    ///     Repositions via the provider's anchor-based seek: it resumes from
    ///     the nearest reference-state snapshot / intra frame instead of
    ///     re-decoding from frame 0, and fast-forwards with plane-only decodes.
    ///     A newer seek arriving mid-scan supersedes this one (polled via the
    ///     cancellation callback), so scrubbing stays responsive.
    /// </summary>
    private void Reposition(int targetIndex)
    {
        int resumedAt;
        try
        {
            resumedAt = _provider.SeekToEmissionOrdinal(targetIndex, () =>
            {
                lock (_sync)
                {
                    return _disposed || _pendingSeekIndex >= 0;
                }
            });
        }
        catch
        {
            resumedAt = -1;
        }

        if (resumedAt < 0)
        {
            lock (_sync)
            {
                _endOfStream = true;
                CompletePendingVideoRequestLocked(deliver: true);
                TryCompleteStartingPrerollLocked();
            }

            return;
        }

        _nextDecodeIndex = resumedAt;
        // The decode position moved; the previously captured frame no longer
        // matches the stream position, so the hiccup fallback must re-arm.
        _hasLastGoodFrame = false;
    }

    private void DecodeIntoSlot(VideoBufferSlot slot)
    {
        bool ok;
        try
        {
            ok = _provider.TryDecodeNextFrame(slot.WritableFrame, out _);
        }
        catch
        {
            ok = false;
        }

        lock (_sync)
        {
            if (_disposed)
            {
                slot.ReleaseToPool();
                return;
            }

            if (_pendingSeekIndex >= 0)
            {
                slot.MarkFree();
                _freeVideoBuffers.Enqueue(slot);
                return;
            }

            if (ok)
            {
                slot.WritableFrame.CopyTo(_lastGoodFrame);
                _hasLastGoodFrame = true;
                _videoQueue.Enqueue(new QueuedVideoFrame(_nextDecodeIndex++, slot));
            }
            else if (_nextDecodeIndex < _file.FrameCount && _hasLastGoodFrame)
            {
                TraceStartupLocked("decode-held", _nextDecodeIndex);
                // Mid-stream decode hiccup: hold the last good frame instead of
                // ending playback (the old behavior made such files "not play").
                _lastGoodFrame.CopyTo(slot.WritableFrame);
                _videoQueue.Enqueue(new QueuedVideoFrame(_nextDecodeIndex++, slot));
            }
            else
            {
                slot.MarkFree();
                _freeVideoBuffers.Enqueue(slot);
                _endOfStream = true;
            }

            CompletePendingVideoRequestLocked(deliver: true);
            TryCompleteStartingPrerollLocked();
            Monitor.PulseAll(_sync);
        }
    }

    private void RecycleQueuedVideoBuffersLocked()
    {
        while (_videoQueue.Count > 0)
        {
            var slot = _videoQueue.Dequeue().Slot;
            if (_disposed)
            {
                slot.ReleaseToPool();
                continue;
            }

            slot.MarkFree();
            _freeVideoBuffers.Enqueue(slot);
        }
    }

    private void OnVideoSlotProcessed(VideoBufferSlot slot)
    {
        lock (_sync)
        {
            if (_disposed || slot.ReleaseWhenAvailable)
            {
                slot.ReleaseToPool();
                return;
            }

            slot.MarkFree();
            _freeVideoBuffers.Enqueue(slot);
            TraceStartupLocked("video-processed", _freeVideoBuffers.Count);
            Monitor.PulseAll(_sync);
        }
    }

    private int ComputeAudioOffset(TimeSpan position)
    {
        if (_audio == null)
        {
            return 0;
        }

        var offset = Math.Clamp(
            (int)(position.TotalSeconds * _audio.BytesPerSecond),
            0,
            _audio.Pcm16.Length);
        var alignment = _audio.Channels * 2;
        return offset - offset % alignment;
    }

    private enum VideoBufferSlotState
    {
        Free,
        Queued,
        InFlight,
        Released
    }

    private sealed class VideoBufferSlot
    {
        private readonly TypedEventHandler<MediaStreamSample, object> _processedHandler;

        public VideoBufferSlot(Vid1MediaSource owner, int frameByteLength)
        {
            Owner = owner;
            FrameByteLength = frameByteLength;
            Bgra8 = ArrayPool<byte>.Shared.Rent(frameByteLength);
            BufferView = Bgra8.AsBuffer(0, frameByteLength);
            _processedHandler = OnProcessed;
        }

        private int FrameByteLength { get; }
        private Vid1MediaSource Owner { get; }
        private byte[] Bgra8 { get; }
        public IBuffer BufferView { get; }
        public bool ReleaseWhenAvailable { get; set; }
        public VideoBufferSlotState State { get; private set; }
        public Span<byte> WritableFrame => Bgra8.AsSpan(0, FrameByteLength);

        public void MarkQueued()
        {
            ReleaseWhenAvailable = false;
            State = VideoBufferSlotState.Queued;
        }

        public void AttachToSample(MediaStreamSample sample)
        {
            State = VideoBufferSlotState.InFlight;
            sample.Processed += _processedHandler;
        }

        public void MarkFree()
        {
            ReleaseWhenAvailable = false;
            State = VideoBufferSlotState.Free;
        }

        public void ReleaseToPool()
        {
            if (State == VideoBufferSlotState.Released)
            {
                return;
            }

            ArrayPool<byte>.Shared.Return(Bgra8);
            ReleaseWhenAvailable = false;
            State = VideoBufferSlotState.Released;
        }

        private void OnProcessed(MediaStreamSample sender, object args)
        {
            sender.Processed -= _processedHandler;
            Owner.OnVideoSlotProcessed(this);
        }
    }

    private readonly record struct QueuedVideoFrame(
        int PresentationIndex,
        VideoBufferSlot Slot);

    private readonly record struct StartupTrace(DateTime Utc, string Event, double? Seconds,
        int Next, int Head, int Count, int Audio, int Pending, int Active);
}
#endif
