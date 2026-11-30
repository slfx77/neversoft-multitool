using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Texture;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Verified THPS4 J2ME authored backgrounds and normal rider placement.</summary>
public sealed class Thps4J2MeSceneFile
{
    public const int Width = 176;
    public const int Height = 208;
    private static readonly string[] RiderResourceStems = ["tl", "tr"];
    private const string SpriteLoaderHash = "8b339cb55ce726e07ea59cb50344d4da16ef595882e7d05c1b98b7a0c3ed8b85";
    private const string SpriteDrawHash = "ecc70b6aa85f3ad454c33ca23b15e6c3348408405a165ac1f0c1ac9a3c1cc1c7";
    public const int ResetWorldX = 27;
    public const int ResetWorldY = 75;
    public const int RiderAnchorX = ResetWorldX - 20 + 30;
    public const int RiderAnchorY = ResetWorldY - 30 + 39;

    // These constants describe code, not the PNG/BOX data. Require the original
    // classes before assigning constructor layout or reset-position semantics.
    private static readonly (string Name, string Hash)[] RevisionClasses =
    [
        ("c.class", "554fef7f07fd10800d45e43077d0f4184c4997a91dd8c6e4dfece4ef006f805c"),
        ("i.class", SpriteLoaderHash),
        ("j.class", SpriteDrawHash),
        ("k.class", "9510e2e859edcc7b3781a057ef98f345ebfdf437ab7f219383d983312a2e6c68"),
        ("d.class", "f71f8b27a9ac0dd4b81acbec35d094e08567d3d6bc59e9c4033d5401d725da75"),
        ("THPS4.class", "a2b57d6d59f26fb1a90a5f0e70db2d82d61deaaf3be3b5d4d548ed8d56b96acb"),
        ("b.class", "2a0e46c1f0344f1c79f3d2117372344cd14b5f4541d14274b3202d359e7a724b")
    ];

    internal static bool HasOriginalSpriteReader(AssetSource source) =>
        source.TryReadRelativeCompanion("i.class") is { } loader && Hash(loader) == SpriteLoaderHash &&
        source.TryReadRelativeCompanion("j.class") is { } draw && Hash(draw) == SpriteDrawHash;

    private Thps4J2MeSceneFile(byte[][] backgrounds, Thps4J2MeSpriteFile[] riders,
        IReadOnlyList<Thps4J2MeSceneSource> sources)
    {
        Backgrounds = backgrounds;
        Riders = riders;
        Sources = sources;
    }

    private byte[][] Backgrounds { get; }
    private Thps4J2MeSpriteFile[] Riders { get; }
    public IReadOnlyList<Thps4J2MeSceneSource> Sources { get; }
    public static IReadOnlyList<string> BackgroundNames { get; } = Array.AsReadOnly<string>(["alc", "cal"]);

    public static IReadOnlyList<Thps4J2MeDrawSlot> DrawSlots { get; } = Array.AsReadOnly<Thps4J2MeDrawSlot>(
    [
        new Thps4J2MeDrawSlot(0, "tl", "normal rider", "0", "80", "false", "0", "facing=0",
            "i controller; later anchor includes BOX offsets and (30,39)"),
        new Thps4J2MeDrawSlot(1, "tr", "normal rider", "0", "80", "true", "0", "facing=1",
            "i controller; later anchor includes BOX offsets and (30,39)"),
        new Thps4J2MeDrawSlot(2, "hl", "HUD", "0", "H-33", "true", "0", "constructor",
            "HUD placement remains separate from level artwork"),
        new Thps4J2MeDrawSlot(3, "hr", "HUD", "W-88", "H-33", "true", "0", "constructor",
            "HUD placement remains separate from level artwork"),
        new Thps4J2MeDrawSlot(4, "uib", "UI", "8", "42+17*menuSelection", "false", "0", "runtime menu state",
            "selection is not inferred"),
        new Thps4J2MeDrawSlot(5, "hb", "balance meter", "(W-34)/2", "(H-14)/2", "false", "0", "runtime balance state",
            "i controller; constructor coordinates only"),
        new Thps4J2MeDrawSlot(6, "vb", "balance meter", "(W-9)/2", "(H-33)/2", "false", "0", "runtime balance state",
            "i controller; constructor coordinates only"),
        new Thps4J2MeDrawSlot(7, "sc", "UI", "0", "0", "!THPS4.B", "aY", "runtime mode",
            "constructor frame and visibility depend on runtime state"),
        new Thps4J2MeDrawSlot(8, "ss<selected+1>l", "special rider", "0", "80", "false", "0", "selected special/facing",
            "special rider selected by gameplay"),
        new Thps4J2MeDrawSlot(9, "ss<selected+1>r", "special rider", "0", "80", "false", "0", "selected special/facing",
            "special rider selected by gameplay")
    ]);

    public static Thps4J2MeSceneFile Read(string directory, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException("Expected the THPS4 J2ME Contents directory.");
        }

        var resources = new Dictionary<string, AssetSource>(StringComparer.OrdinalIgnoreCase);
        if (Directory.EnumerateFiles(directory).Any(path =>
                !resources.TryAdd(Path.GetFileName(path), new FileSystemAssetSource(path))))
        {
            throw new InvalidDataException("Ambiguous case-insensitive THPS4 resource filename.");
        }

        return Read(resources, token);
    }

    internal static Thps4J2MeSceneFile Read(IReadOnlyDictionary<string, AssetSource> resources, CancellationToken token)
    {
        const int maxResourceBytes = 4 * 1024 * 1024;
        var sources = new List<Thps4J2MeSceneSource>();

        byte[] ReadResource(string name)
        {
            token.ThrowIfCancellationRequested();
            if (!resources.TryGetValue(name, out var source))
            {
                throw new FileNotFoundException($"THPS4 scene source {name} is missing.");
            }

            if (source is ArchiveAssetSource { Entry.Size: > maxResourceBytes })
            {
                throw new InvalidDataException("THPS4 scene source exceeds 4 MiB.");
            }

            using var stream = source.OpenRead(token);
            var data = SourceFileRead.ReadRemainingBytes(stream, name, maxResourceBytes, cancellationToken: token);
            sources.Add(new Thps4J2MeSceneSource(name, data.Length, Hash(data)));
            return data;
        }

        foreach (var (name, hash) in RevisionClasses)
        {
            if (Hash(ReadResource(name)) != hash)
            {
                throw new NotSupportedException(
                    $"THPS4 scene constants have not been verified for this {name} revision.");
            }
        }

        var backgrounds = BackgroundNames.Select(name => DecodeBackground(ReadResource(name + ".png"))).ToArray();
        var riders = RiderResourceStems.Select(stem => Thps4J2MeSpriteFile.Parse(
            ReadResource(stem + ".box"), ReadResource(stem + ".seq"), ReadResource(stem + ".png"), 25, 29)).ToArray();
        return new Thps4J2MeSceneFile(backgrounds, riders, sources);
    }

    public Thps4J2MeScenePreview Render(int sceneIndex, int facing = 1, int sequence = 1, int step = 0,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if ((uint)sceneIndex >= Backgrounds.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(sceneIndex));
        }

        if ((uint)facing >= Riders.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(facing), "Facing is 0 (left) or 1 (right).");
        }

        var preview = Compose(Backgrounds[sceneIndex], Riders[facing], sequence, step, token);
        return preview with
        {
            SceneIndex = sceneIndex,
            BackgroundName = BackgroundNames[sceneIndex] + ".png",
            Facing = facing
        };
    }

    internal static byte[] DecodeBackground(byte[] png)
    {
        var image = StandardImageFile.Parse(png);
        if (!image.Success || image.Textures.Count != 1 || image.Textures[0].Width != Width
            || image.Textures[0].Height != Height || image.Textures[0].Pixels is not { } pixels
            || pixels.Length != Width * Height * 4)
        {
            throw new InvalidDataException("THPS4 scene background must decode to exactly 176x208 RGBA pixels.");
        }

        return pixels;
    }

    internal static Thps4J2MeScenePreview Compose(byte[] background, Thps4J2MeSpriteFile bank,
        int sequence, int step, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (background.Length != Width * Height * 4)
        {
            throw new InvalidDataException("Invalid background pixel length.");
        }

        if ((uint)sequence >= bank.Animations.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(sequence));
        }

        var animation = bank.Animations[sequence];
        if ((uint)step >= animation.Frames.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(step));
        }

        var sprite = bank.Sprites[animation.Frames[step]];
        var x = RiderAnchorX + sprite.X;
        var y = RiderAnchorY + sprite.Y;
        var rider = new byte[background.Length];
        var composite = (byte[])background.Clone();
        for (var row = 0; row < sprite.Height; row++)
        {
            token.ThrowIfCancellationRequested();
            if ((uint)(y + row) >= Height)
            {
                continue;
            }

            for (var column = 0; column < sprite.Width; column++)
            {
                if ((uint)(x + column) >= Width)
                {
                    continue;
                }

                var source = sprite.Pixels.AsSpan((row * sprite.Width + column) * 4, 4);
                var offset = ((y + row) * Width + x + column) * 4;
                source.CopyTo(rider.AsSpan(offset, 4));
                SourceOver(source, composite.AsSpan(offset, 4));
            }
        }

        return new Thps4J2MeScenePreview(0, "", 1, sequence, step, animation.Frames.ToArray(), sprite.Index,
            sprite.SourceX, sprite.X, sprite.Y, x, y, sprite.Width, sprite.Height,
            (byte[])background.Clone(), rider, composite);
    }

    private static void SourceOver(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var alpha = source[3];
        if (alpha == 0)
        {
            return;
        }

        if (alpha == 255)
        {
            source.CopyTo(destination);
            return;
        }

        var denominator = alpha * 255 + destination[3] * (255 - alpha);
        for (var channel = 0; channel < 3; channel++)
        {
            destination[channel] = (byte)((source[channel] * alpha * 255
                                           + destination[channel] * destination[3] * (255 - alpha) + denominator / 2) /
                                          denominator);
        }

        destination[3] = (byte)((denominator + 127) / 255);
    }

    private static string Hash(byte[] data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }
}
