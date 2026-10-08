using NeversoftMultitool.Core.Formats;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Texture;

/// <summary>Owns only synthetic thumbnail inputs and a dedicated cache under TestOutput.</summary>
internal sealed class TextureBrowserThumbnailFixture : IDisposable
{
    private readonly string _directory;

    internal TextureBrowserThumbnailFixture()
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }

        Assert.NotNull(repository);
        _directory = Path.Combine(repository.FullName, "TestOutput", "texture-browser-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        InputPath = Path.Combine(_directory, "SAMPLE.PSX");
        CachePath = Path.Combine(_directory, "cache");
        Cache = new ApplicationThumbnailCache("NmtTextureBrowserTests", CachePath);
    }

    internal string InputPath { get; }
    internal string CachePath { get; }
    internal ApplicationThumbnailCache Cache { get; }

    internal int StoredThumbnails() => Directory.Exists(CachePath)
        ? Directory.EnumerateFiles(CachePath, "*.thumb", SearchOption.AllDirectories).Count() : 0;

    internal static DecodedImage Pixel(byte red) => new(1, 1, new byte[] { red, 0, 0, 255 });

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    internal sealed class Source : AssetSource
    {
        internal byte[] Primary { get; set; } = [11];
        internal byte[] Companion { get; set; } = [23];
        internal bool RejectReadBytes { get; init; }
        internal bool ForwardOnly { get; init; }
        internal long? DeclaredLength { get; init; }
        internal Action? OnRead { get; init; }
        internal int OpenCount { get; private set; }
        internal int ReadCount { get; private set; }
        internal int DisposedStreams { get; private set; }
        public override string DisplayName => "archive.wad::SAMPLE.PSX";
        public override string EntryName => "SAMPLE.PSX";

        public override byte[] ReadBytes()
        {
            if (RejectReadBytes)
            {
                throw new InvalidOperationException("The original source must not be reopened during captured decoding.");
            }

            return Primary;
        }

        public override Stream OpenRead(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OpenCount++;
            return new Input(this);
        }

        public override bool CompanionExists(string nameWithExtension) => true;
        public override byte[]? TryReadCompanion(string nameWithExtension) => Companion;
        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null) => Companion;

        private sealed class Input(Source source) : MemoryStream(source.Primary, writable: false)
        {
            private bool _disposed;
            public override bool CanSeek => !source.ForwardOnly;
            public override long Length => source.DeclaredLength ?? base.Length;

            public override int Read(Span<byte> buffer)
            {
                source.ReadCount++;
                var read = base.Read(buffer);
                source.OnRead?.Invoke();
                return read;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && !_disposed)
                {
                    source.DisposedStreams++;
                    _disposed = true;
                }

                base.Dispose(disposing);
            }
        }
    }
}
