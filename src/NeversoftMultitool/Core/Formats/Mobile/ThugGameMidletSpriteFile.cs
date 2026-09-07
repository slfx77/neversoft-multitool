using System.Buffers.Binary;
using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>GameMIDlet skater BOX rectangles and SEQ directional programs.</summary>
public sealed class ThugGameMidletSpriteFile
{
    private ThugGameMidletSpriteFile(IReadOnlyList<ThugGameMidletSprite> sprites, short[] words)
    {
        Sprites = sprites;
        Words = words;
    }

    public IReadOnlyList<ThugGameMidletSprite> Sprites { get; }
    public IReadOnlyList<short> Words { get; }
    public const int AnimationCount = 58;

    public static ThugGameMidletSpriteFile Parse(byte[] box, byte[] seq, ThugGameMidletFile images)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(seq);
        ArgumentNullException.ThrowIfNull(images);
        if (box.Length != 321 || box[0] != 32)
            throw new InvalidDataException("THUG GameMIDlet BOX requires the verified 32 ten-byte frame records.");
        if (seq.Length < 2 || seq.Length > 65_536)
            throw new InvalidDataException("THUG GameMIDlet SEQ size is outside the signed-short bounds.");
        var count = Read16(seq, 0);
        if (count <= AnimationCount || seq.Length != 2 + count * 2)
            throw new InvalidDataException("THUG GameMIDlet SEQ count does not match its word body.");
        var sheets = new[] { images.RequireImage("s1moto"), images.RequireImage("s2moto") };
        var sprites = new List<ThugGameMidletSprite>(32);
        var groupBaseX = 0;
        for (var index = 0; index < 32; index++)
        {
            var offset = 1 + index * 10;
            var height = (sbyte)box[offset];
            var width = (sbyte)box[offset + 1];
            var rawX = Read16(box, offset + 6);
            var sourceY = Read16(box, offset + 8);
            if (index % 16 == 0) groupBaseX = rawX;
            var sourceX = unchecked((short)(rawX - groupBaseX));
            var originX = unchecked((sbyte)(14 - (sbyte)box[offset + 4]));
            var originY = unchecked((sbyte)(21 - (sbyte)box[offset + 5]));
            var sheet = sheets[index / 16];
            if (width <= 0 || height <= 0 || sourceX < 0 || sourceY < 0 ||
                sourceX + width > sheet.Width || sourceY + height > sheet.Height)
                throw new InvalidDataException($"THUG GameMIDlet sprite {index} rectangle exceeds {sheet.Name}.");
            var pixels = new byte[width * height * 4];
            for (var row = 0; row < height; row++)
                sheet.Pixels!.AsSpan(((sourceY + row) * sheet.Width + sourceX) * 4, width * 4)
                    .CopyTo(pixels.AsSpan(row * width * 4, width * 4));
            sprites.Add(new ThugGameMidletSprite(index, offset, sheet.Index, sheet.Name, rawX, sourceX,
                sourceY, width, height, originX, originY, (sbyte)box[offset + 2], (sbyte)box[offset + 3],
                (sbyte)box[offset + 4], (sbyte)box[offset + 5], pixels));
        }
        var words = Enumerable.Range(0, count).Select(index => Read16(seq, 2 + index * 2)).ToArray();
        var result = new ThugGameMidletSpriteFile(sprites, words);
        // Preserve all words, including those not reached by a selected program.
        // Every known entry must close before this parser reports success.
        for (var index = 0; index < AnimationCount; index++) result.TraceAnimation(index);
        return result;
    }

    public ThugGameMidletAnimation TraceAnimation(int index)
    {
        if (index is < 0 or >= AnimationCount) throw new ArgumentOutOfRangeException(nameof(index));
        var start = (int)Words[index];
        var position = start;
        var steps = new List<ThugGameMidletAnimationStep>();
        var seen = new Dictionary<int, int>();
        var jumpPosition = -1;
        var delta = 0;
        while (true)
        {
            ValidatePosition(position);
            if (Words[position] < 0 || Words[position] >= Sprites.Count)
                throw new InvalidDataException($"THUG GameMIDlet animation {index} reaches invalid frame word {position}.");
            if (seen.TryGetValue(position, out var cycle))
                return new ThugGameMidletAnimation(index, index % 29, index < 29 ? 1 : -1,
                    start, steps, cycle, jumpPosition, delta);
            seen.Add(position, steps.Count);
            steps.Add(new ThugGameMidletAnimationStep(steps.Count, position, Words[position]));
            position++;
            ValidatePosition(position);
            if (Words[position] >= 0) continue;
            jumpPosition = position;
            delta = Words[position];
            position += delta;
            ValidatePosition(position);
            // The native update applies exactly one relative jump, then reads
            // a sprite. A second negative word is not another VM instruction.
            if (Words[position] < 0 || Words[position] >= Sprites.Count)
                throw new InvalidDataException("THUG GameMIDlet animation loop does not target a sprite word.");
            // A back edge into another program is legal only if it eventually
            // closes; the visited positions bound work to the file's word count.
        }
    }

    private void ValidatePosition(int position)
    {
        if (position < AnimationCount || position >= Words.Count)
            throw new InvalidDataException("THUG GameMIDlet SEQ pointer/jump is outside the program word region.");
    }

    private static short Read16(byte[] bytes, int offset) => BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(offset, 2));
}

public sealed record ThugGameMidletSprite(int Index, int FileOffset, int ImageIndex, string ImageName,
    short RawSourceX, int SourceX, short SourceY, int Width, int Height, int OriginX, int OriginY,
    sbyte UnusedA, sbyte UnusedB, sbyte RawOriginX, sbyte RawOriginY, [property: JsonIgnore] byte[] Pixels);
public sealed record ThugGameMidletAnimationStep(int Step, int WordOffset, int SpriteIndex);
public sealed record ThugGameMidletAnimation(int Index, int AnimationIndex, int Facing, int StartWord,
    IReadOnlyList<ThugGameMidletAnimationStep> Steps, int CycleStartStep, int LoopWordOffset, int LoopDelta);
