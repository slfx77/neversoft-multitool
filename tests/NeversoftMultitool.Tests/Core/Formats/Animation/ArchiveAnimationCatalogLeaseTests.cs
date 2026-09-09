using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class ArchiveAnimationCatalogLeaseTests
{
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "DisposeOnUsingVariable",
        Justification = "Repeated owner and lease disposal verifies delayed shutdown and idempotency; scoped disposal still cleans up on assertion failure.")]
    public void ActiveLease_DefersCatalogShutdownAndBothDisposalsAreIdempotent()
    {
        var clipBytes = BuildUncompressedPlatformClip();
        using var fixture = WriteArchive(("anims/idle.ska.ps2", clipBytes));
        using var catalog = OpenCatalog(fixture.Path);
        var probe = Assert.Single(catalog.Probes);
        using var lease = catalog.AcquireLease();

        catalog.Dispose();
        catalog.Dispose();

        Assert.Equal(clipBytes, probe.Source.ReadBytes());

        lease.Dispose();
        lease.Dispose();

        AssertUnreadable(probe);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "DisposeOnUsingVariable",
        Justification = "Early owner disposal verifies acquisition rejection while an existing lease keeps the probe readable.")]
    public void AcquireLease_AfterDisposeIsRejectedEvenWhileExistingLeaseKeepsProbeAlive()
    {
        var clipBytes = BuildUncompressedPlatformClip();
        using var fixture = WriteArchive(("anims/idle.ska.ps2", clipBytes));
        using var catalog = OpenCatalog(fixture.Path);
        var probe = Assert.Single(catalog.Probes);
        using var existingLease = catalog.AcquireLease();

        catalog.Dispose();

        Assert.Throws<ObjectDisposedException>(() =>
        {
            using var unexpectedLease = catalog.AcquireLease();
        });
        Assert.Equal(clipBytes, probe.Source.ReadBytes());
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "DisposeOnUsingVariable",
        Justification = "Owner disposal, repeated first-lease release, and final release verify reference counting and idempotent cleanup.")]
    public void MultipleLeases_KeepEveryProbeReadableUntilFinalLeaseEnds()
    {
        var firstBytes = BuildUncompressedPlatformClip(1f);
        var secondBytes = BuildUncompressedPlatformClip(2f);
        using var fixture = WriteArchive(
            ("anims/first.ska.ps2", firstBytes),
            ("anims/second.ska.ps2", secondBytes));
        using var catalog = OpenCatalog(fixture.Path);
        Assert.Equal(2, catalog.Probes.Count);
        var probes = catalog.Probes.ToDictionary(
            static probe => probe.Source.EntryName,
            StringComparer.OrdinalIgnoreCase);
        using var firstLease = catalog.AcquireLease();
        using var secondLease = catalog.AcquireLease();

        catalog.Dispose();
        firstLease.Dispose();
        firstLease.Dispose();

        Assert.Equal(firstBytes, probes["first.ska.ps2"].Source.ReadBytes());
        Assert.Equal(secondBytes, probes["second.ska.ps2"].Source.ReadBytes());

        secondLease.Dispose();

        AssertUnreadable(probes["first.ska.ps2"]);
        AssertUnreadable(probes["second.ska.ps2"]);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "DisposeOnUsingVariable",
        Justification = "Early owner and lease disposal verify exactly when the nested archive probe becomes unreadable.")]
    public void NestedPreProbe_LeaseKeepsRootAndWeakBufferedChildAliveUntilRelease()
    {
        var clipBytes = BuildUncompressedPlatformClip();
        var nestedPre = BuildCompressedPreV3(("anims/nested.ska.ps2", clipBytes));
        using var fixture = WriteArchive(("packs/inner.pre", nestedPre));
        using var catalog = OpenCatalog(fixture.Path);
        var probe = Assert.Single(catalog.Probes);
        var source = Assert.IsType<ArchiveAssetSource>(probe.Source);
        Assert.Equal(1, source.Backend.FileSystem.NestingDepth);
        using var lease = catalog.AcquireLease();

        catalog.Dispose();

        Assert.Equal(clipBytes, probe.Source.ReadBytes());

        lease.Dispose();
        CollectWeakArchiveBuffers();

        AssertUnreadable(probe);
    }

    private static ArchiveAnimationCatalog OpenCatalog(string path)
    {
        return ArchiveAnimationCatalog.Open(
            path,
            1,
            cancellationToken: TestContext.Current.CancellationToken);
    }

    private static void AssertUnreadable(AnimationProbe probe)
    {
        Assert.ThrowsAny<Exception>(() => probe.Source.ReadBytes());
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S1215",
        Justification = "Forced collection verifies that releasing a catalog lease releases its weakly held archive buffers.")]
    private static void CollectWeakArchiveBuffers()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
    }

    private static byte[] BuildUncompressedPlatformClip(float duration = 1f)
    {
        var data = new byte[0x20];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), SkaFile.FlagPlatform);
        BinaryPrimitives.WriteUInt32LittleEndian(
            data.AsSpan(8), BitConverter.SingleToUInt32Bits(duration));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 1);
        return data;
    }

    /// <summary>PRE v3 (0xABCD0003) with stored, uncompressed entries.</summary>
    private static byte[] BuildCompressedPreV3(params (string Name, byte[] Data)[] files)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0);
        writer.Write(0xABCD0003u);
        writer.Write(files.Length);

        foreach (var (name, data) in files)
        {
            var nameBytes = Encoding.ASCII.GetBytes(name + "\0");
            writer.Write(data.Length);
            writer.Write(0);
            writer.Write((short)nameBytes.Length);
            writer.Write((short)0);
            writer.Write(0u);
            writer.Write(nameBytes);
            writer.Write(data);
            writer.Write(new byte[(4 - data.Length % 4) % 4]);
        }

        var bytes = stream.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes, bytes.Length);
        return bytes;
    }

    private static ArchiveFixture WriteArchive(params (string Name, byte[] Data)[] files)
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"NsMultitool_AnimationCatalogLease_{Guid.NewGuid():N}.prx");
        File.WriteAllBytes(path, BuildCompressedPreV3(files));
        return new ArchiveFixture(path);
    }

    private sealed class ArchiveFixture(string path) : IDisposable
    {
        public string Path { get; } = path;

        public void Dispose()
        {
            if (File.Exists(Path))
            {
                File.Delete(Path);
            }
        }
    }
}