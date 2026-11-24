using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Tests.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Supplies a real tiny DDM plus independently encoded DDS/DDX companions and records source read boundaries.</summary>
internal sealed class DdxOrdinaryCompanionFixture : AssetSource, IDisposable
{
    /// <summary>Gets the original textured triangle bytes.</summary>
    internal byte[] Primary { get; } = CreateDdm();
    /// <summary>Gets or sets the original byte-only dictionary, including null for absence.</summary>
    internal byte[]? DictionaryBytes { get; set; }
    /// <summary>Gets or sets an optional real companion descriptor for path-precedence tests.</summary>
    internal string? CompanionPath { get; init; }
    /// <summary>Gets or sets an action invoked within each admitted source read.</summary>
    internal Action<string>? OnRead { get; set; }
    /// <summary>Gets the ordered primary and companion read requests.</summary>
    internal List<string> Reads { get; } = [];
    /// <summary>Gets how often the original path lookup was used.</summary>
    internal int PathRequests { get; private set; }
    /// <summary>Gets whether the caller explicitly retired this source.</summary>
    internal bool Disposed { get; private set; }

    /// <inheritdoc />
    public override string DisplayName => "fixture.pre::models/sample.ddm";
    /// <inheritdoc />
    public override string EntryName => "sample.ddm";

    /// <summary>Returns the same primary bytes until the caller retires the source.</summary>
    /// <returns>The original triangle payload.</returns>
    public override byte[] ReadBytes()
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        Reads.Add("primary");
        OnRead?.Invoke("primary");
        return Primary;
    }

    /// <summary>Records the exact DDX/LIT/PSX requests while preserving missing-companion decisions.</summary>
    /// <param name="nameWithExtension">The original requested basename.</param>
    /// <returns>The original DDX array or null for missing content.</returns>
    public override byte[]? TryReadCompanion(string nameWithExtension)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        Reads.Add(nameWithExtension);
        OnRead?.Invoke(nameWithExtension);
        return nameWithExtension switch
        {
            "sample.ddx" => DictionaryBytes,
            "sample.lit" => null,
            // The parser reads the optional PSX texture-state companion after lighting (c451c0aa).
            "sample.psx" => null,
            _ => throw new InvalidOperationException("Unexpected ordinary DDM companion.")
        };
    }

    /// <summary>Rejects alternate discovery outside the ordinary DDM companion contract.</summary>
    /// <param name="stem">Unexpected stem.</param>
    /// <param name="extensions">Unexpected suffix choices.</param>
    /// <param name="subdirs">Unexpected directory choices.</param>
    /// <returns>No payload.</returns>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) => throw new NotSupportedException();

    /// <summary>Returns the optional descriptor without reading its bytes.</summary>
    /// <param name="nameWithExtension">The original requested basename.</param>
    /// <returns>The configured DDX path or null.</returns>
    public override string? TryResolveCompanionPath(string nameWithExtension)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        PathRequests++;
        return nameWithExtension == "sample.ddx" ? CompanionPath : null;
    }

    /// <summary>Rejects existence-only discovery outside the byte/path contract.</summary>
    /// <param name="nameWithExtension">Unexpected basename.</param>
    /// <returns>No existence result.</returns>
    public override bool CompanionExists(string nameWithExtension) => throw new NotSupportedException();

    /// <summary>Marks caller-owned source retirement without owning any archive or snapshot.</summary>
    public void Dispose() => Disposed = true;

    /// <summary>Reuses the independent DDM encoder and names its existing material's texture Used.</summary>
    /// <returns>A complete triangle with the unchanged source coordinate and material layout.</returns>
    internal static byte[] CreateDdm()
    {
        var bytes = DdmObservedParserFixtureSource.CreateDdm("sample");
        bytes.AsSpan(220, 64).Clear();
        Encoding.ASCII.GetBytes("Used").CopyTo(bytes, 220);
        return bytes;
    }

    /// <summary>Builds one used surface, an invalid duplicate and an unused raw entry in original table order.</summary>
    /// <param name="red">The used texture's red channel.</param>
    /// <returns>A valid DDX catalog whose case-insensitive first-wins names are Used and unused.</returns>
    internal static byte[] CreateDictionary(byte red = 64) => DdxRetainedFixture.Build(
        ("Used.dds", CreateDds(red)), ("USED.dds", new byte[] { 99 }), ("unused.dds", new byte[] { 7, 8, 9 }));

    /// <summary>Encodes one standard uncompressed BGRA DDS pixel without the production image writer.</summary>
    /// <param name="red">The original pixel's red channel.</param>
    /// <returns>A 128-byte header and one opaque pixel with green128 and blue192.</returns>
    private static byte[] CreateDds(byte red)
    {
        var bytes = new byte[132];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0), 0x20534444);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 124);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 0x100F);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(76), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(80), 0x41);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(88), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(92), 0x00FF0000);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(96), 0x0000FF00);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(100), 0x000000FF);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(104), 0xFF000000);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(108), 0x1000);
        bytes[128] = 192;
        bytes[129] = 128;
        bytes[130] = red;
        bytes[131] = 255;
        return bytes;
    }
}
