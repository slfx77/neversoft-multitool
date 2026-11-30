using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Source-defined, unscrolled Zodiac coordinates in the baked level image.</summary>
public static class ZodiacProjection
{
    public const int DefinitionTableOffset = 0xF8C2C;
    public const int DefinitionStride = 0x1624;
    public const int ProjectionRoutineOffset = 0x15330;

    private static readonly string[] Names =
        ["cal_coll", "alcatraz", "kona", "shipyard", "zoo", "london", "zone", "skatshop", "cellblock"];

    private static readonly string[] SceneHashes =
    [
        "10fcfcd37786ada9ec4dbb656341b56599e3035e37fa3cd1d95e278dc094d5dc",
        "4fb0c3ba652d195e5bb1f73ea6d7a290a72af80b2b223e1624e54154a22164cb",
        "c5847862cc805aea2d8534d85594a030e5c1e3de9e360908b8dea52309cd0111",
        "512266f7098731c908655124762fbc8908d10a36eeaa6b867bcc8c99405c0c84",
        "180d9f886c55cb79d07b32ec94f4525667d6a0462b424e23854e39a29a1670fe",
        "aa7e5ce147539079d45d9d5e79338d15114d3bfa25d60032d0c82392262ce03a",
        "e01d041511bbe6ee71037e26936e122689cbfd101e4c11b3bb4279a234c98004",
        "620d45194a9cb555e124acc4cc3572be8e60f9ac4c6f1a9eb75b5ff429026562",
        "2b1db77a47f2d402a1394f2119d044e5375bc7e17f44c1e1b607927f9d98de1c"
    ];

    /// <summary>Revalidates the actual ARM bytes, including when a Source record was constructed by a caller.</summary>
    public static IReadOnlyList<Profile> ReadProfiles(ReadOnlySpan<byte> arm, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (Convert.ToHexStringLower(SHA256.HashData(arm)) != ZodiacNativeData.SupportedArmSha256)
        {
            throw new NotSupportedException("Zodiac projection requires the verified ARMZ revision");
        }

        var profiles = new Profile[Names.Length];
        for (var i = 0; i < profiles.Length; i++)
        {
            var parent = 0xA39D0 + i * 60;
            var definition = DefinitionTableOffset + i * DefinitionStride;
            profiles[i] = new Profile(i, Names[i], parent, definition,
                BinaryPrimitives.ReadInt32LittleEndian(arm[(definition + 0x161C)..]),
                BinaryPrimitives.ReadInt32LittleEndian(arm[(definition + 0x1620)..]),
                BinaryPrimitives.ReadUInt16LittleEndian(arm[parent..]) * 8,
                BinaryPrimitives.ReadUInt16LittleEndian(arm[(parent + 2)..]) * 8);
        }

        return profiles;
    }

    /// <summary>ARM 0x15330: signed 32-bit wrapping, half sum truncated toward zero, then arithmetic pixel shifts.</summary>
    public static ProjectedPoint ProjectRaw(ZodiacNativeData.Point point, int originU, int originV)
    {
        unchecked
        {
            var sum = point.X + point.Y;
            var half = (sum + (sum >>> 31)) >> 1;
            return new ProjectedPoint(originU + (point.Y - point.X), originV + (half - point.Z), -point.X - point.Y);
        }
    }

    /// <summary>
    ///     Pairs all nine native names with exact decoded source revisions. The shop is an atlas, not a matched level
    ///     image.
    /// </summary>
    public static IReadOnlyList<SceneBinding> ReadSceneArchive(ReadOnlySpan<byte> arm, byte[] archive,
        CancellationToken token = default)
    {
        var profiles = ReadProfiles(arm, token);
        if (archive.Length > 128 * 1024 * 1024)
        {
            throw new InvalidDataException("Zodiac scene archive exceeds the input bound");
        }

        var entries = ZodiacArchive.GetFileList(archive);
        var result = new List<SceneBinding>();
        foreach (var profile in profiles)
        {
            token.ThrowIfCancellationRequested();
            var matches = entries.Where(entry => entry.FullName == profile.Name + ".lvc").ToArray();
            if (matches.Length != 1 || matches[0].Size > 4 * 1024 * 1024)
            {
                throw new InvalidDataException("Missing, ambiguous or oversized Zodiac scene: " + profile.Name);
            }

            var entry = matches[0];
            var decoded = ZodiacLvc.Decompress(archive.AsSpan(checked((int)entry.Offset), checked((int)entry.Size)),
                token);
            if (!MatchesSceneRevision(profile, decoded))
            {
                throw new NotSupportedException("Zodiac projection has no verified binding for scene revision: " +
                                                profile.Name);
            }

            var scene = ZodiacScene.Parse(decoded, token);
            var binding = new SceneBinding(profile, entry, scene);
            if (profile.Index != 7 && !binding.DimensionsMatch)
            {
                throw new InvalidDataException("Zodiac scene does not match its native image dimensions");
            }

            result.Add(binding);
        }

        return result;
    }

    internal static bool MatchesSceneRevision(Profile profile, ReadOnlySpan<byte> decoded)
    {
        return (uint)profile.Index < SceneHashes.Length &&
            Convert.ToHexStringLower(SHA256.HashData(decoded)) == SceneHashes[profile.Index];
    }

    /// <summary>
    ///     Preserves all recorded rail states. Only native straight rails receive paths; other records show endpoint
    ///     markers.
    /// </summary>
    public static byte[] WriteRailSvg(Profile profile, ZodiacNativeData.Level level, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (profile.Index != level.Index || profile.Name != level.Name || profile.Index == 7)
        {
            throw new InvalidDataException("Rail overlay requires a matching gameplay image profile");
        }

        if (level.Rails.Count > 65536 || profile.ImageWidth is < 1 or > 8192 || profile.ImageHeight is < 1 or > 8192)
        {
            throw new InvalidDataException("Zodiac rail overlay exceeds the geometry or canvas bound");
        }

        using var stream = new MemoryStream();
        using (var w = XmlWriter.Create(stream,
                   new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true }))
        {
            w.WriteStartElement("svg", "http://www.w3.org/2000/svg");
            w.WriteAttributeString("viewBox", $"0 0 {profile.ImageWidth} {profile.ImageHeight}");
            Number("width", profile.ImageWidth);
            Number("height", profile.ImageHeight);
            w.WriteElementString("title", profile.Name + ": authored rails in unscrolled source image coordinates");
            w.WriteElementString("desc",
                "All recorded gate states are retained. Cyan: gate index zero; orange: nonzero. Straight paths only; circles identify arc/ground-following endpoints. Occlusion and gate state are not applied.");
            w.WriteStartElement("image");
            w.WriteAttributeString("href", "scene.png");
            Number("width", profile.ImageWidth);
            Number("height", profile.ImageHeight);
            w.WriteAttributeString("style", "image-rendering:pixelated");
            w.WriteEndElement();
            foreach (var rail in level.Rails)
            {
                token.ThrowIfCancellationRequested();
                var p0 = profile.ProjectRaw(rail.P0);
                var p1 = profile.ProjectRaw(rail.P1);
                w.WriteStartElement("g");
                w.WriteAttributeString("id", "rail-" + rail.Offset.ToString("x", CultureInfo.InvariantCulture));
                w.WriteAttributeString("data-kind", rail.Kind);
                Number("data-offset", rail.Offset);
                Number("data-flags", rail.Flags);
                Number("data-gate-index", rail.Flags >> 8);
                w.WriteAttributeString("stroke", rail.Flags >> 8 == 0 ? "#00e8ff" : "#ff9c22");
                w.WriteAttributeString("fill", "none");
                w.WriteAttributeString("stroke-width", "2");
                if (rail.Kind == "line")
                {
                    w.WriteStartElement("line");
                    Number("x1", p0.ImageX);
                    Number("y1", p0.ImageY);
                    Number("x2", p1.ImageX);
                    Number("y2", p1.ImageY);
                    w.WriteEndElement();
                }
                else
                {
                    foreach (var point in new[] { p0, p1 })
                    {
                        w.WriteStartElement("circle");
                        Number("cx", point.ImageX);
                        Number("cy", point.ImageY);
                        Number("r", 3);
                        w.WriteEndElement();
                    }
                }

                w.WriteEndElement();
            }

            w.WriteEndElement();

            void Number(string name, long value)
            {
                w.WriteAttributeString(name, value.ToString(CultureInfo.InvariantCulture));
            }
        }

        return stream.ToArray();
    }

    public sealed record Profile(
        int Index,
        string Name,
        int ParentOffset,
        int DefinitionOffset,
        int OriginU,
        int OriginV,
        int ImageWidth,
        int ImageHeight)
    {
        public int OriginOffset => DefinitionOffset + 0x161C;

        public ProjectedPoint ProjectRaw(ZodiacNativeData.Point point)
        {
            return ZodiacProjection.ProjectRaw(point, OriginU, OriginV);
        }
    }

    public readonly record struct ProjectedPoint(int FixedU, int FixedV, int FixedDepth)
    {
        public int ImageX => FixedU >> 8;
        public int ImageY => FixedV >> 8;

        public int OcclusionDepth => unchecked(FixedDepth + 255) >> 8;

        // ARM 0x5FCF0..0x5FD78. These are actor state bytes, not rail enable indices.
        public int RiderOcclusionDepth(byte actorState)
        {
            var adjustment = actorState switch { 3 => 3, 5 => 9, _ => 0 };
            return unchecked(OcclusionDepth - adjustment);
        }
    }

    public sealed record SceneBinding(Profile Projection, ArchiveEntry Entry, ZodiacScene.Scene Scene)
    {
        public bool DimensionsMatch => Scene.Width == Projection.ImageWidth && Scene.Height == Projection.ImageHeight;
    }
}
