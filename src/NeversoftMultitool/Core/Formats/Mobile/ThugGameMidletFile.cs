using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>
///     GameMIDlet THUG l0.bin–l6.bin: preserved level metadata followed by
///     named, length-prefixed PNG payloads. This does not interpret the scene.
/// </summary>
public sealed class ThugGameMidletFile
{
    private ThugGameMidletFile(byte[] metadata, int descriptorTableEnd, IReadOnlyList<ThugGameMidletResource> resources)
    {
        Metadata = metadata;
        DescriptorTableEnd = descriptorTableEnd;
        Resources = resources;
    }

    [JsonIgnore] public byte[] Metadata { get; }
    public int MetadataLength => Metadata.Length;
    public int DescriptorTableEnd { get; }
    public IReadOnlyList<ThugGameMidletResource> Resources { get; }

    public static ThugGameMidletFile Read(AssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Parse(source.ReadBytes());
    }

    public static ThugGameMidletFile Parse(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length is < 7 or > 64 * 1024 * 1024)
        {
            throw new InvalidDataException("THUG GameMIDlet resource size is outside the supported bounds.");
        }

        var metadataLength = BinaryPrimitives.ReadInt32LittleEndian(data);
        if (metadataLength is < 3 or > 16 * 1024 * 1024 || metadataLength > data.Length - 4)
        {
            throw new InvalidDataException("THUG GameMIDlet metadata length exceeds the file bounds.");
        }

        var metadata = data.AsSpan(4, metadataLength).ToArray();
        var count = BinaryPrimitives.ReadInt16LittleEndian(metadata.AsSpan(1));
        if (metadata[0] != 3 || count is <= 0 or > 4096)
        {
            throw new InvalidDataException("Unsupported THUG GameMIDlet metadata marker or descriptor count.");
        }

        var resources = new List<ThugGameMidletResource>(count);
        var position = 3;
        var payloadPosition = metadataLength + 4;
        long totalPixels = 0;
        for (var index = 0; index < count; index++)
        {
            var descriptorOffset = position;
            var end = Array.IndexOf(metadata, (byte)0, position);
            if (end < 0 || end == position || end - position > 255 || metadata.Length - end < 3)
            {
                throw new InvalidDataException("THUG GameMIDlet descriptor name/fields are truncated or excessive.");
            }

            for (var offset = position; offset < end; offset++)
            {
                if (metadata[offset] is < 32 or > 126)
                {
                    throw new NotSupportedException("THUG GameMIDlet descriptor name is not supported ASCII text.");
                }
            }

            var name = Encoding.ASCII.GetString(metadata, position, end - position);
            var kind = (sbyte)metadata[end + 1];
            var extra = (sbyte)metadata[end + 2];
            position = end + 3;
            // Other kinds exist in Java branches that load external images;
            // the two verified packages use only embedded1 and no-payload2.
            if (kind is not (1 or 2))
            {
                throw new NotSupportedException($"THUG GameMIDlet resource {index} uses unsupported kind {kind}.");
            }

            if (kind == 2)
            {
                resources.Add(new ThugGameMidletResource(index, descriptorOffset, name, kind, extra,
                    null, 0, 0, 0, null, null, null));
                continue;
            }

            if (data.Length - payloadPosition < 4)
            {
                throw new InvalidDataException("THUG GameMIDlet PNG length is truncated.");
            }

            var length = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(payloadPosition));
            payloadPosition += 4;
            if (length < 8 || length > data.Length - payloadPosition)
            {
                throw new InvalidDataException("THUG GameMIDlet PNG payload exceeds the file bounds.");
            }

            var png = data.AsSpan(payloadPosition, length).ToArray();
            if (!png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            {
                throw new NotSupportedException("THUG GameMIDlet embedded image is not the verified PNG encoding.");
            }

            var decoded = StandardImageFile.Parse(png);
            if (!decoded.Success || decoded.Textures.Count != 1 || decoded.Textures[0].Pixels == null)
            {
                throw new InvalidDataException($"THUG GameMIDlet PNG {index} failed decoding: {decoded.ErrorMessage}");
            }

            var image = decoded.Textures[0];
            totalPixels += (long)image.Width * image.Height;
            if (totalPixels > 16 * 1024 * 1024)
            {
                throw new InvalidDataException("THUG GameMIDlet images exceed sixteen megapixels in total.");
            }

            resources.Add(new ThugGameMidletResource(index, descriptorOffset, name, kind, extra,
                payloadPosition, length, image.Width, image.Height,
                Convert.ToHexStringLower(SHA256.HashData(png)), png, image.Pixels));
            payloadPosition += length;
        }

        if (payloadPosition != data.Length)
        {
            throw new InvalidDataException("THUG GameMIDlet file contains bytes outside its declared image payloads.");
        }

        return new ThugGameMidletFile(metadata, position, resources);
    }

    public ThugGameMidletResource RequireImage(string name)
    {
        var matches = Resources.Where(resource => resource.Name == name).ToArray();
        if (matches.Length != 1 || matches[0].Pixels == null)
        {
            throw new InvalidDataException($"THUG GameMIDlet image {name} is missing, ambiguous or has no payload.");
        }

        return matches[0];
    }
}
