namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Isolated seven-track skater pose, with source attachment order and direction offsets.</summary>
public static class ThawSkaterRenderer
{
    public static ThawSkaterPose Render(ThawAnimationFile animations, int sequenceIndex, int milliseconds,
        bool positiveDirection, CancellationToken token = default)
    {
        return Render(animations, sequenceIndex, milliseconds, positiveDirection, new ThawSkaterRenderBudget(), token);
    }

    internal static ThawSkaterPose Render(ThawAnimationFile animations, int sequenceIndex, int milliseconds,
        bool positiveDirection, ThawSkaterRenderBudget budget, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(animations);
        token.ThrowIfCancellationRequested();
        if ((uint)sequenceIndex >= animations.SkaterSequences.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(sequenceIndex));
        }

        var tableBinding = animations.SkaterSequences[sequenceIndex].Table;
        var table = animations.Table(tableBinding);
        var viewport = animations.SkaterViewport;
        budget.AllocateCanvas(viewport.Width, viewport.Height);
        var pixels = new byte[checked(viewport.Width * viewport.Height * 4)];
        var draws = new List<ThawSkaterPartDraw>();
        int? normalizedTime = null;
        foreach (var partIndex in animations.SkaterCreationOrder)
        {
            token.ThrowIfCancellationRequested();
            var part = animations.SkaterParts[partIndex];
            var bank = animations.Sprites.Banks.First(item => item.Binding == part.Bank);
            var sample = table.Sample(part.TrackIndex, milliseconds, token);
            if (sample.FixedPointValues.Count != 1)
            {
                throw new InvalidDataException("THAW skater part requires a scalar frame channel.");
            }

            normalizedTime = sample.PeriodMillisecondsPosition;
            var selected = unchecked((sample.FixedPointValues[0] >> 16) +
                                     (positiveDirection ? part.PositiveDirectionFrameOffset : 0));
            selected %= bank.Frames.Count;
            if (selected < 0)
            {
                throw new InvalidDataException("THAW skater frame has a negative native remainder.");
            }

            var frame = bank.Frames[selected];
            var destination = new ThawSceneRectangle(unchecked((short)frame.OffsetX), unchecked((short)frame.OffsetY),
                frame.Width, frame.Height);
            var source = new ThawSceneRectangle(frame.SourceX, frame.SourceY, frame.Width, frame.Height);
            var left = Math.Max(0, destination.X);
            var top = Math.Max(0, destination.Y);
            var right = Math.Min(viewport.Width, destination.Right);
            var bottom = Math.Min(viewport.Height, destination.Bottom);
            budget.Draw(right - left, bottom - top);
            draws.Add(new ThawSkaterPartDraw(partIndex, part.Bank, part.FrameTable, part.Image, part.Action,
                part.TrackIndex,
                sample.KeyIndex, sample.NextKeyIndex, sample.Values[0], sample.FixedPointValues[0], selected,
                source, destination, frame.LogicalWidth, frame.LogicalHeight));
            var image = animations.Graph.Image(part.Image);
            for (var y = top; y < bottom; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = left; x < right; x++)
                {
                    var from = ((frame.SourceY + y - destination.Y) * image.Width + frame.SourceX + x - destination.X) *
                               4;
                    var to = (y * viewport.Width + x) * 4;
                    var alpha = image.Pixels![from + 3];
                    if (alpha == 0)
                    {
                        continue;
                    }

                    if (alpha != 255)
                    {
                        throw new NotSupportedException(
                            "THAW numbered-part pose preview requires binary PNG transparency.");
                    }

                    image.Pixels.AsSpan(from, 4).CopyTo(pixels.AsSpan(to, 4));
                }
            }
        }

        return new ThawSkaterPose(sequenceIndex, tableBinding, milliseconds, normalizedTime ?? milliseconds,
            positiveDirection,
            table.PeriodMilliseconds, viewport.Width, viewport.Height, draws, pixels);
    }
}
