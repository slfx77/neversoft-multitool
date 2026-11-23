using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Supplies independent small on-disk-format payloads and records reads without permitting path reopening.</summary>
internal sealed class DdmObservedParserFixtureSource : AssetSource
{
    /// <summary>The observed primary triangle payload.</summary>
    private readonly byte[] _primary = CreateDdm("sample");

    /// <summary>Gets mutable companion presence and bytes for source-replacement and optional-bank checks.</summary>
    internal Dictionary<string, byte[]> Companions { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sample.psx"] = CreatePsx("sample", 8192, 0, -655360)
    };

    /// <summary>Gets physical metadata descriptors that deliberately need not name existing files.</summary>
    internal Dictionary<string, string> CompanionPaths { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets or sets the optional physical descriptor without allowing source bytes to be reopened by path.</summary>
    internal string? PhysicalPrimary { get; init; }

    /// <summary>Gets every primary or companion content read, including absent companions.</summary>
    internal List<string> Reads { get; } = [];

    /// <summary>Gets or sets source replacement simulated immediately after the original primary read.</summary>
    internal Action? AfterPrimaryRead { get; init; }

    /// <summary>Gets a virtual original archive occurrence identity.</summary>
    public override string DisplayName => "synthetic.wad::frontend/sample.ddm";

    /// <summary>Gets the original basename.</summary>
    public override string EntryName => "sample.ddm";

    /// <summary>Gets the optional physical metadata descriptor.</summary>
    public override string? FileSystemPath => PhysicalPrimary;

    /// <summary>Reads the exact authored primary bytes through the observed API.</summary>
    /// <returns>The primary payload.</returns>
    public override byte[] ReadBytes()
    {
        Reads.Add("primary");
        AfterPrimaryRead?.Invoke();
        return _primary;
    }

    /// <summary>Checks declared companion presence without reading its content.</summary>
    /// <param name="nameWithExtension">The requested basename.</param>
    /// <returns>True only for a supplied payload.</returns>
    public override bool CompanionExists(string nameWithExtension) => Companions.ContainsKey(nameWithExtension);

    /// <summary>Records the exact requested companion, including absent-content decisions.</summary>
    /// <param name="nameWithExtension">The requested basename.</param>
    /// <returns>The supplied original bytes, or null.</returns>
    public override byte[]? TryReadCompanion(string nameWithExtension)
    {
        Reads.Add(nameWithExtension);
        return Companions.GetValueOrDefault(nameWithExtension);
    }

    /// <summary>Resolves ordered suffix candidates using the same observed exact-name reads.</summary>
    /// <param name="stem">The requested stem.</param>
    /// <param name="extensions">The ordered candidate suffixes.</param>
    /// <param name="subdirs">Unused optional directories in this virtual source.</param>
    /// <returns>The first supplied payload, or null.</returns>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions, IReadOnlyList<string>? subdirs = null)
    {
        foreach (var extension in extensions)
        {
            if (TryReadCompanion(stem + extension) is { } bytes)
            {
                return bytes;
            }
        }
        return null;
    }

    /// <summary>Returns metadata only; parsing must use the content supplied above.</summary>
    /// <param name="nameWithExtension">The requested basename.</param>
    /// <returns>The optional descriptor.</returns>
    public override string? TryResolveCompanionPath(string nameWithExtension) => CompanionPaths.GetValueOrDefault(nameWithExtension);

    /// <summary>Creates one opaque untextured triangle using the documented DDM record layout.</summary>
    /// <param name="name">The original mesh name joined to its PSX hash.</param>
    /// <returns>A complete 428-byte DDM fixture.</returns>
    internal static byte[] CreateDdm(string name) => CreateDdm(name, [0, 1, 2]);

    /// <summary>Creates the same three-point object with the supplied original strip words.</summary>
    internal static byte[] CreateDdm(string name, ReadOnlySpan<ushort> strip, string textureName = "No_Texture_Map")
    {
        var dataSize = checked((uint)(422 + strip.Length * sizeof(ushort)));
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write(1u);
        writer.Write(dataSize);
        writer.Write(1u);
        writer.Write(20u);
        writer.Write(dataSize - 20u);
        writer.Write(0u);
        writer.Write(QbKey.Hash(name));
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(0u);
        writer.Write(0u);
        WriteName(writer, name, 64);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(2f);
        writer.Write(2f);
        writer.Write(2f);
        writer.Write(2f);
        writer.Write(1u);
        writer.Write(3u);
        writer.Write((uint)strip.Length);
        writer.Write(1u);
        WriteName(writer, "opaque", 64);
        WriteName(writer, textureName, 64);
        writer.Write(0u);
        writer.Write(uint.MaxValue);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(0u);
        WriteVertex(writer, 0, 0);
        WriteVertex(writer, 2, 0);
        WriteVertex(writer, 0, 2);
        foreach (var index in strip) writer.Write(index);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write(checked((ushort)strip.Length));
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>Creates one authored 20.12 fixed-point layout placement and its exact mesh-name hash.</summary>
    /// <param name="name">The independently named DDM mesh.</param>
    /// <param name="x">The authored fixed-point X coordinate.</param>
    /// <param name="y">The authored fixed-point Y coordinate.</param>
    /// <param name="z">The authored fixed-point Z coordinate.</param>
    /// <returns>A complete 64-byte PSX v6 layout fixture.</returns>
    internal static byte[] CreatePsx(string name, int x, int y, int z)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write((ushort)6);
        writer.Write((ushort)2);
        writer.Write(56u);
        writer.Write(1u);
        writer.Write(0u);
        writer.Write(x);
        writer.Write(y);
        writer.Write(z);
        writer.Write(0u);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((short)0);
        writer.Write((short)0);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(1u);
        writer.Write(0u);
        writer.Write(uint.MaxValue);
        writer.Write(QbKey.Hash(name));
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>Creates an empty valid DDX table to prove the parser observes present texture-bank bytes.</summary>
    /// <returns>A complete 16-byte empty DDX fixture.</returns>
    internal static byte[] CreateEmptyDdx() => [0, 0, 0, 0, 16, 0, 0, 0, 16, 0, 0, 0, 0, 0, 0, 0];

    /// <summary>Writes one fixed-width ASCII source name without relying on the production parser.</summary>
    /// <param name="writer">The synthetic record writer.</param>
    /// <param name="name">The short ASCII name.</param>
    /// <param name="width">The declared source field length.</param>
    private static void WriteName(BinaryWriter writer, string name, int width)
    {
        var bytes = Encoding.ASCII.GetBytes(name);
        writer.Write(bytes);
        writer.Write(new byte[width - bytes.Length]);
    }

    /// <summary>Writes one rigid source vertex with authored normal, color and UV values.</summary>
    /// <param name="writer">The synthetic record writer.</param>
    /// <param name="x">The source X coordinate.</param>
    /// <param name="y">The source Y coordinate.</param>
    private static void WriteVertex(BinaryWriter writer, float x, float y)
    {
        writer.Write(x);
        writer.Write(y);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(1f);
        writer.Write(uint.MaxValue);
        writer.Write(0f);
        writer.Write(0f);
    }
}
