using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>
///     Session ownership tests do not instantiate WinUI or claim MediaPlayer playback.
///     The injected loader makes cancellation and retry deterministic without decoding
///     a ROM in every lifecycle case; the corpus witness exercises the real cache.
/// </summary>
public sealed class N64RomAudioSessionTests(TestPaths paths)
{
    [Fact]
    public void Construction_IsLazyAndRejectsMissingDependencies()
    {
        var source = new CountingSource(() => throw new InvalidOperationException("Unexpected read"));
        var loads = 0;
        using var session = new N64RomAudioSession(source, (_, _) =>
        {
            loads++;
            throw new InvalidOperationException("Unexpected load");
        });
        Assert.Equal(0, loads);
        Assert.Equal(0, source.ReadCount);
        Assert.Throws<ArgumentNullException>(() => new N64RomAudioSession(null!));
        Assert.Throws<ArgumentNullException>(() => new N64RomAudioSession(source, null!));
    }

    [Fact]
    public void PreCanceledCalls_DoNotReadOrInvokeTheLoader()
    {
        var source = new CountingSource(() => []);
        var loads = 0;
        using var session = new N64RomAudioSession(source, (_, _) =>
        {
            loads++;
            throw new InvalidOperationException("Canceled call reached the loader");
        });
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => session.GetCatalog(canceled.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => session.Enumerate(canceled.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => session.Render(default, canceled.Token));
        Assert.Equal(0, loads);
        Assert.Equal(0, source.ReadCount);
    }

    [Fact]
    public void DisposedBeforeFirstUse_IsIdempotentAndCannotLoadAnyRoute()
    {
        var source = new CountingSource(() => []);
        var loads = 0;
        var session = new N64RomAudioSession(source, (_, _) =>
        {
            loads++;
            throw new InvalidOperationException("Disposed session reached the loader");
        });
        session.Dispose();
        session.Dispose();

        AssertStopped(() => session.GetCatalog());
        AssertStopped(() => session.Enumerate());
        AssertStopped(() => session.Render(default));
        Assert.Equal(0, loads);
        Assert.Equal(0, source.ReadCount);
    }

    [Fact]
    public void FailedLoad_DoesNotInstallAPartialCatalogOrPoisonRetry()
    {
        var source = new CountingSource(() => []);
        var loads = 0;
        using var session = new N64RomAudioSession(source, (receivedSource, token) =>
        {
            Assert.Same(source, receivedSource);
            Assert.False(token.IsCancellationRequested);
            if (++loads == 1)
            {
                throw new IOException("first attempt");
            }

            throw new InvalidDataException("fresh second attempt");
        });

        Assert.Equal("first attempt", Assert.Throws<IOException>(() => session.GetCatalog(TestContext.Current.CancellationToken)).Message);
        Assert.Equal("fresh second attempt", Assert.Throws<InvalidDataException>(() => session.Enumerate(TestContext.Current.CancellationToken)).Message);
        Assert.Equal(2, loads);
        Assert.Equal(0, source.ReadCount);
    }

    [Fact]
    public async Task CallerCancellation_StopsLoadWithoutCancelingTheSessionLifetime()
    {
        var source = new CountingSource(() => []);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var loads = 0;
        using var session = new N64RomAudioSession(source, (_, token) =>
        {
            if (Interlocked.Increment(ref loads) == 1)
            {
                entered.Set();
                release.Wait(token);
                token.ThrowIfCancellationRequested();
            }

            Assert.False(token.IsCancellationRequested);
            throw new InvalidDataException("uncanceled retry");
        });
        using var caller = new CancellationTokenSource();
        var active = Task.Run(() => Record.Exception(() => session.GetCatalog(caller.Token)), CancellationToken.None);
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5), cancellationToken: TestContext.Current.CancellationToken), "Loader was not entered");
            await caller.CancelAsync();
            Assert.IsAssignableFrom<OperationCanceledException>(await active.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.Equal("uncanceled retry", Assert.Throws<InvalidDataException>(() => session.GetCatalog(TestContext.Current.CancellationToken)).Message);
            Assert.Equal(2, loads);
        }
        finally
        {
            release.Set();
            await active.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        }
    }

    [Fact]
    public async Task Dispose_CancelsAnActiveLoaderAndBlocksStalePublication()
    {
        var source = new CountingSource(() => []);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var loads = 0;
        var session = new N64RomAudioSession(source, (_, token) =>
        {
            Interlocked.Increment(ref loads);
            entered.Set();
            release.Wait(token);
            token.ThrowIfCancellationRequested();
            throw new InvalidDataException("Loader escaped lifetime cancellation");
        });
        var active = Task.Run(() => Record.Exception(() => session.Enumerate(TestContext.Current.CancellationToken)));
        Task? disposal = null;
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5), cancellationToken: TestContext.Current.CancellationToken), "Loader was not entered");
            disposal = Task.Run(session.Dispose, CancellationToken.None);
            await disposal.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.IsAssignableFrom<OperationCanceledException>(await active.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            AssertStopped(() => session.GetCatalog());
            AssertStopped(() => session.Render(default));
            Assert.Equal(1, loads);
        }
        finally
        {
            // A broken lock/cancellation implementation must not strand a test
            // worker after the assertion deadline has reported its failure.
            release.Set();
            await active.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
            if (disposal != null)
            {
                await disposal.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
            }

            session.Dispose();
        }
    }

    [Fact]
    public async Task CanceledConcurrentCaller_DoesNotCancelTheActiveLoad()
    {
        var source = new CountingSource(() => []);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var loads = 0;
        using var session = new N64RomAudioSession(source, (_, token) =>
        {
            Interlocked.Increment(ref loads);
            entered.Set();
            release.Wait(token);
            Assert.False(token.IsCancellationRequested);
            throw new IOException("active load finished independently");
        });
        var active = Task.Run(() => Record.Exception(() => session.GetCatalog(TestContext.Current.CancellationToken)));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5), cancellationToken: TestContext.Current.CancellationToken), "Loader was not entered");
            using var caller = new CancellationTokenSource();
            var waiting = Task.Run(() => Record.Exception(() => session.Enumerate(caller.Token)), CancellationToken.None);
            await caller.CancelAsync();
            Assert.IsAssignableFrom<OperationCanceledException>(await waiting.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.False(active.IsCompleted);
            Assert.Equal(1, loads);
            release.Set();
            Assert.IsType<IOException>(await active.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        }
        finally
        {
            release.Set();
            await active.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        }
    }

    [Fact]
    public void DefaultLoader_UsesTheFullAssetBytesWithoutCompanionGuesses()
    {
        var source = new CountingSource(() => new byte[64]);
        using var session = new N64RomAudioSession(source);
        Assert.Throws<InvalidDataException>(() => session.Enumerate(TestContext.Current.CancellationToken));
        Assert.Equal(1, source.ReadCount);
    }

    [CorpusFact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "DisposeOnUsingVariable",
        Justification = "Early session disposal verifies post-dispose rejection and cancellation of stale publication; the late loader is joined before scope cleanup.")]
    public async Task RealRom_ConcurrentMetadataEnumerationAndRenderReuseOneOwnedCatalog()
    {
        var romPath = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (2001-8-21, N64 - Final)",
            "Tony Hawk's Pro Skater 2 (USA).z64");
        Assert.SkipWhen(romPath == null, "THPS2 final N64 ROM is unavailable");
        // No FileSystemPath: this also checks the full-ROM archive-backed route,
        // rather than accidentally taking a loose-file-only shortcut.
        var source = new CountingSource(() => File.ReadAllBytes(romPath));
        using var session = new N64RomAudioSession(source);
        var catalogs = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() => session.GetCatalog(TestContext.Current.CancellationToken))));
        Assert.All(catalogs, catalog => Assert.Same(catalogs[0], catalog));
        Assert.Equal(1, source.ReadCount);

        var entries = session.Enumerate(TestContext.Current.CancellationToken);
        Assert.NotEmpty(entries);
        Assert.Contains(entries, entry => !entry.IsPlayable);
        var selected = entries.First(entry => entry.IsPlayable);
        var actual = session.Render(selected.Id, TestContext.Current.CancellationToken);
        var expected = catalogs[0].Render(selected.Id, TestContext.Current.CancellationToken);
        Assert.Equal(selected.Id, actual.Entry.Id);
        Assert.Equal(expected.Rendered.SampleRateHz, actual.Rendered.SampleRateHz);
        Assert.Equal(expected.Rendered.ChannelCount, actual.Rendered.ChannelCount);
        Assert.Equal(expected.Rendered.InterleavedPcm16, actual.Rendered.InterleavedPcm16);
        Assert.Equal(1, source.ReadCount);

        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        Assert.ThrowsAny<OperationCanceledException>(() => session.GetCatalog(canceled.Token));
        session.Dispose();
        AssertStopped(() => session.GetCatalog());
        AssertStopped(() => session.Render(selected.Id));
        Assert.Equal(1, source.ReadCount);

        // Even a loader that returns a valid catalog after ignoring its token
        // cannot publish that snapshot into a disposed session.
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var lateSession = new N64RomAudioSession(source, (_, _) =>
        {
            entered.Set();
            release.Wait(CancellationToken.None);
            return catalogs[0];
        });
        var late = Task.Run(() => Record.Exception(() => lateSession.GetCatalog()), CancellationToken.None);
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)), "Late loader was not entered");
            lateSession.Dispose();
            release.Set();
            Assert.IsAssignableFrom<OperationCanceledException>(await late.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            AssertStopped(() => lateSession.Enumerate());
            Assert.Equal(1, source.ReadCount);
        }
        finally
        {
            release.Set();
            await late.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        }
    }

    private static void AssertStopped([JetBrains.Annotations.InstantHandle] Action action)
    {
        var error = Record.Exception(action);
        Assert.True(error is ObjectDisposedException or OperationCanceledException,
            $"Disposed session must reject work before loading, got {error?.GetType().Name ?? "success"}");
    }

    private sealed class CountingSource(Func<byte[]> read) : AssetSource
    {
        private int _reads;
        public int ReadCount => Volatile.Read(ref _reads);
        public override string DisplayName => "fixture.pre::roms/fixture.z64";
        public override string EntryName => "fixture.z64";

        public override byte[] ReadBytes()
        {
            Interlocked.Increment(ref _reads);
            return read();
        }

        public override bool CompanionExists(string nameWithExtension)
        {
            throw new InvalidOperationException("Full-ROM session must not search for companion banks");
        }

        public override byte[] TryReadCompanion(string nameWithExtension)
        {
            throw new InvalidOperationException("Full-ROM session must not search for companion banks");
        }

        public override byte[] TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null)
        {
            throw new InvalidOperationException("Full-ROM session must not search for companion banks");
        }
    }
}