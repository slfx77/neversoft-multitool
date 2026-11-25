// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

public sealed class Thps3Ps2ParkContentTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(4096)]
    [InlineData(8193)]
    public void IdenticalContentsCompareThroughPartialReadsAndRetireBothCursors(int length)
    {
        var bytes = Enumerable.Range(0, length).Select(static index => (byte)(index % 251)).ToArray();
        var selected = new Source(bytes);
        var direct = new Source((byte[])bytes.Clone());

        Assert.True(Thps3Ps2ParkContent.Matches(selected, direct, TestContext.Current.CancellationToken));
        Assert.Equal(1, selected.Closed);
        Assert.Equal(1, direct.Closed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4096)]
    [InlineData(8192)]
    public void DifferingEditorContentIsNotAComponentEvenAtTheSameLength(int changedOffset)
    {
        var selected = new Source(new byte[8193]);
        var bytes = new byte[8193];
        bytes[changedOffset] = 1;
        var direct = new Source(bytes);

        Assert.False(Thps3Ps2ParkContent.Matches(selected, direct, TestContext.Current.CancellationToken));
        Assert.Equal(1, selected.Closed);
        Assert.Equal(1, direct.Closed);
    }

    [Fact]
    public void DifferentLengthsRetainTheDirectCopyWithoutReadingPayloads()
    {
        var selected = new Source([1]);
        var direct = new Source([1, 2]);

        Assert.False(Thps3Ps2ParkContent.Matches(selected, direct, TestContext.Current.CancellationToken));
        Assert.Equal(0, selected.Reads);
        Assert.Equal(0, direct.Reads);
        Assert.Equal(1, selected.Closed);
        Assert.Equal(1, direct.Closed);
    }

    [Fact]
    public void CancellationDuringComparisonRetiresBothCursors()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var selected = new Source(new byte[8193]) { AfterRead = cancellation.Cancel };
        var direct = new Source(new byte[8193]);

        Assert.ThrowsAny<OperationCanceledException>(() => Thps3Ps2ParkContent.Matches(selected, direct, cancellation.Token));
        Assert.Equal(1, selected.Closed);
        Assert.Equal(1, direct.Closed);
    }

    [Fact]
    public void FailedSecondOpenRetiresTheFirstCursor()
    {
        var selected = new Source([1]);
        var direct = new Source([1]) { FailOpen = true };

        Assert.Throws<IOException>(() => Thps3Ps2ParkContent.Matches(selected, direct, TestContext.Current.CancellationToken));
        Assert.Equal(1, selected.Closed);
        Assert.Equal(0, direct.Closed);
    }

    [Fact]
    public void FailedRetirementCannotPublishAContentMatch()
    {
        var selected = new Source([1]) { FailClose = true };
        var direct = new Source([1]);

        Assert.Throws<IOException>(() => Thps3Ps2ParkContent.Matches(selected, direct, TestContext.Current.CancellationToken));
        Assert.Equal(1, selected.Closed);
        Assert.Equal(1, direct.Closed);
    }

    private sealed class Source(byte[] bytes) : AssetSource
    {
        internal int Closed { get; private set; }
        internal int Reads { get; private set; }
        internal Action? AfterRead { get; init; }
        internal bool FailOpen { get; init; }
        internal bool FailClose { get; init; }
        public override string DisplayName => EntryName;
        public override string EntryName => "Levels/Sk3Ed_Bch_Sky/Sk3Ed_Bch_Sky.bsp";
        public override byte[] ReadBytes() => throw new InvalidOperationException("Comparison must use read cursors.");
        public override bool CompanionExists(string nameWithExtension) => throw new NotSupportedException();
        public override byte[]? TryReadCompanion(string nameWithExtension) => throw new NotSupportedException();
        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null) => throw new NotSupportedException();

        public override Stream OpenRead(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FailOpen)
            {
                throw new IOException("Refused direct read.");
            }
            return new Cursor(this, bytes);
        }

        private sealed class Cursor(Source source, byte[] bytes) : MemoryStream(bytes, writable: false)
        {
            public override int Read(Span<byte> buffer)
            {
                var count = base.Read(buffer[..Math.Min(buffer.Length, 19)]);
                source.Reads++;
                source.AfterRead?.Invoke();
                return count;
            }

            protected override void Dispose(bool disposing)
            {
                base.Dispose(disposing);
                if (disposing)
                {
                    source.Closed++;
                    if (source.FailClose)
                    {
                        throw new IOException("Refused cursor retirement.");
                    }
                }
            }
        }
    }
}
