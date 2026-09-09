namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Draws the authored root rectangle before actions, using native child order and clipping.</summary>
public static class ThawSceneRenderer
{
    public static ThawSceneView Render(ThawGraphBundleFile bundle, int memberIndex, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        if (memberIndex is not (25 or 27 or 29))
        {
            throw new ArgumentOutOfRangeException(nameof(memberIndex));
        }

        var graph = bundle.Graphs[memberIndex];
        if (graph.Roots.Count == 0 || graph.Roots[0] is not { } root)
        {
            throw Invalid("Authored level root is absent");
        }

        return Render(bundle.Graphs, new ThawGraphNodeBinding(graph.RootMemberIndices[0] ?? memberIndex, root), null,
            ThawRenderLimits.Default, token: token);
    }

    internal static ThawSceneView Render(IReadOnlyList<ThawGraphFile> graphs, ThawGraphNodeBinding root,
        ThawSceneRectangle? viewport = null, ThawRenderLimits? limits = null,
        IReadOnlyDictionary<ThawGraphNodeBinding, int>? frameOverrides = null, CancellationToken token = default)
    {
        return new State(graphs, root, viewport, limits ?? ThawRenderLimits.Default, frameOverrides, token).Render();
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("THAW authored scene: " + message + ".");
    }

    private sealed class State
    {

        private static int Short(int value)
        {
            return unchecked((short)value);
        }
        private readonly HashSet<ThawGraphNodeBinding> _active = [];
        private readonly HashSet<ThawGraphNodeBinding> _attached = [];
        private readonly List<ThawSceneDraw> _draws = [];
        private readonly IReadOnlyDictionary<ThawGraphNodeBinding, int>? _frameOverrides;
        private readonly ThawAssetGraph _graph;
        private readonly ThawRenderLimits _limits;
        private readonly byte[] _pixels;
        private readonly List<ThawScenePlacement> _placements = [];
        private readonly ThawGraphNodeBinding _root;
        private readonly CancellationToken _token;
        private readonly ThawSceneRectangle _viewport;
        private ThawSceneRectangle _clip;
        private long _rasterPixels;
        private int _tx, _ty, _operations;

        public State(IReadOnlyList<ThawGraphFile> graphs, ThawGraphNodeBinding root, ThawSceneRectangle? viewport,
            ThawRenderLimits limits,
            IReadOnlyDictionary<ThawGraphNodeBinding, int>? frameOverrides, CancellationToken token = default)
        {
            limits.Validate();
            token.ThrowIfCancellationRequested();
            _graph = new ThawAssetGraph(graphs);
            _root = root;
            _limits = limits;
            _token = token;
            _frameOverrides = frameOverrides;
            if (_graph.Node(root).Type != 4)
            {
                throw Invalid("Root must be the authored type-4 container");
            }

            _viewport = viewport ?? Rectangle(root);
            if (_viewport.X is < short.MinValue or > short.MaxValue ||
                _viewport.Y is < short.MinValue or > short.MaxValue ||
                _viewport.Width is <= 0 or > short.MaxValue || _viewport.Height is <= 0 or > short.MaxValue ||
                (long)_viewport.Width * _viewport.Height > limits.CanvasPixels)
            {
                throw Invalid("Viewport exceeds the bounded native short coordinate space");
            }

            _pixels = new byte[checked(_viewport.Width * _viewport.Height * 4)];
            _tx = Short(-_viewport.X);
            _ty = Short(-_viewport.Y);
            _clip = new ThawSceneRectangle(0, 0, _viewport.Width, _viewport.Height);
        }

        public ThawSceneView Render()
        {
            Draw(_root, null, null);
            return new ThawSceneView(_root, _viewport, _placements, _draws, _pixels);
        }

        private int Value(ThawGraphNodeBinding node, string name)
        {
            return _graph.Value(node, name);
        }

        private ThawSceneRectangle Rectangle(ThawGraphNodeBinding node)
        {
            return new ThawSceneRectangle(
                Value(node, "m.ab"), Value(node, "m.bI"), Value(node, "m.bB"), Value(node, "m.aQ"));
        }

        private void Tick()
        {
            _token.ThrowIfCancellationRequested();
            if (++_operations > _limits.Operations)
            {
                throw Invalid("Draw/placement operations exceed the budget");
            }
        }

        private void Draw(ThawGraphNodeBinding binding, ThawGraphNodeBinding? parent, int? childIndex)
        {
            Tick();
            if (!_active.Add(binding) || _active.Count > 128)
            {
                throw Invalid("Container traversal is cyclic or too deep");
            }

            var node = _graph.Node(binding);
            var rectangle = Rectangle(binding);
            var visible = (Value(binding, "m.bHFlags") & 1) != 0;
            _placements.Add(new ThawScenePlacement(binding, parent, childIndex, node.Type, visible, rectangle, _tx, _ty,
                _clip));
            if (parent == null || visible)
            {
                switch (node.Type)
                {
                    case 4: Container(binding, rectangle); break;
                    case 5: Fill(binding, rectangle); break;
                    case 1:
                        if (_graph.Reference(binding, "h.g") is { } source)
                        {
                            _graph.Image(source);
                            if (Value(binding, "h.q") != 0 || Value(binding, "h.bJ") != 0)
                            {
                                Repeat(binding, source, rectangle);
                            }
                            else
                            {
                                Blit(binding, source, rectangle.X, rectangle.Y, 0, 0, rectangle.Width,
                                    rectangle.Height);
                            }
                        }

                        break;
                    case 14:
                        if (_graph.Reference(binding, "h.aU") is { } bank)
                        {
                            Sprite(binding, bank, rectangle);
                        }

                        break;
                    default:
                        throw new NotSupportedException(
                            $"THAW authored drawing has no verified path for type {node.Type} at {binding}.");
                }
            }

            _active.Remove(binding);
        }

        private void Container(ThawGraphNodeBinding binding, ThawSceneRectangle rectangle)
        {
            var previousX = _tx;
            var previousY = _ty;
            var previousClip = _clip;
            var originX = Value(binding, "h.ao");
            var originY = Value(binding, "h.aH");
            _tx = Short(_tx + Short(rectangle.X - originX));
            _ty = Short(_ty + Short(rectangle.Y - originY));
            if (Value(binding, "h.h") != 0)
            {
                var clipX = Short(_clip.X - _tx);
                var clipY = Short(_clip.Y - _ty);
                var left = Math.Max(originX, clipX);
                var top = Math.Max(originY, clipY);
                var width = Short(Math.Min(originX + rectangle.Width, clipX + _clip.Width) - left);
                var height = Short(Math.Min(originY + rectangle.Height, clipY + _clip.Height) - top);
                _clip = new ThawSceneRectangle(Short(left + _tx), Short(top + _ty), width, height);
            }

            if (_clip is { Width: > 0, Height: > 0 })
            {
                var count = Value(binding, "h.childCount");
                if (count < 0 || count > _limits.Operations)
                {
                    throw Invalid("Container child count exceeds the budget");
                }

                for (var index = 0; index < count; index++)
                {
                    var child = _graph.Reference(binding, $"h.children[{index}]") ??
                                throw Invalid("Container has a null child");
                    // Native attach detaches/re-appends duplicates. All audited
                    // authored level trees are unique. Reject reuse explicitly
                    // until mutation/attachment simulation is implemented.
                    if (!_attached.Add(child))
                    {
                        throw new NotSupportedException(
                            "THAW authored preview does not simulate repeated-child reparenting.");
                    }

                    Draw(child, binding, index);
                }
            }

            _tx = previousX;
            _ty = previousY;
            _clip = previousClip;
        }

        private void Sprite(ThawGraphNodeBinding binding, ThawGraphNodeBinding bank, ThawSceneRectangle rectangle)
        {
            if (_graph.Node(bank).Type != 10)
            {
                throw new NotSupportedException("THAW authored frame binding requires a verified type-10 sprite bank.");
            }

            var table = _graph.Reference(bank, "s.m") ?? throw Invalid("Sprite frame table is absent");
            var tableNode = _graph.Node(table);
            var values = tableNode.IntegerValues;
            var frame = _frameOverrides != null && _frameOverrides.TryGetValue(binding, out var sampledFrame)
                ? sampledFrame
                : Value(binding, "h.d");
            if (tableNode.Type != 11 || values == null || values.Length < 8 || values.Length % 8 != 0)
            {
                throw Invalid("Authored sprite frame is outside its eight-short table");
            }
            // The type-14 loader calls i.a(int,h), which applies Java's signed
            // remainder by bank count before the frame getter/draw executes.
            frame %= values.Length / 8;
            if (frame < 0)
            {
                throw Invalid("Authored sprite frame has a negative native remainder");
            }

            var offset = frame * 8;
            var source = _graph.Reference(bank, "s.b") ?? throw Invalid("Sprite bank image is absent");
            Blit(binding, source, Short(rectangle.X + values[offset + 4]), Short(rectangle.Y + values[offset + 5]),
                values[offset], values[offset + 1], values[offset + 2], values[offset + 3]);
        }

        private void Repeat(ThawGraphNodeBinding binding, ThawGraphNodeBinding source, ThawSceneRectangle rectangle)
        {
            var image = _graph.Image(source);
            var x = Short(rectangle.X + _tx);
            var y = Short(rectangle.Y + _ty);
            var left = Math.Max(x, _clip.X);
            var top = Math.Max(y, _clip.Y);
            var width = Short(Math.Min(x + rectangle.Width, _clip.Right) - left);
            var height = Short(Math.Min(y + rectangle.Height, _clip.Bottom) - top);
            if (width <= 0 || height <= 0)
            {
                return;
            }

            var fullVertical = y == top && Short(y + rectangle.Height - 1) == Short(top + height - 1);
            var inclusiveRight = Short(left + width - 1);
            var skip = left > x ? (left - x) / image.Width : 0;
            var startGlobalX = x + skip * image.Width;
            // The native loop counts no columns when short wrapping puts the
            // inclusive right edge before its first tile.
            var columns = startGlobalX <= inclusiveRight ? (inclusiveRight - startGlobalX) / image.Width + 1 : 0;
            var startX = startGlobalX - _tx;
            var rowY = rectangle.Y;
            var localLeft = Short(left - _tx);
            var localRight = Short(inclusiveRight - _tx);
            for (var rowProgress = 0; rowProgress < rectangle.Height; rowProgress += image.Height)
            {
                Tick();
                var tileHeight = Math.Min(image.Height, Short(rectangle.Height - rowProgress));
                var tileX = startX;
                var columnProgress = 0;
                for (var column = 0; column < columns; column++)
                {
                    Tick();
                    // Literal native behavior: progress restarts at zero even
                    // when complete leftmost columns were culled.
                    var tileWidth = Math.Min(image.Width, Short(rectangle.Width - columnProgress));
                    var fast = fullVertical && tileX >= localLeft && tileX + image.Width < localRight;
                    Blit(binding, source, Short(tileX), Short(rowY), 0, 0, tileWidth, tileHeight, fast);
                    tileX += image.Width;
                    columnProgress += tileWidth;
                }

                rowY += image.Height;
            }
        }

        private void Blit(ThawGraphNodeBinding binding, ThawGraphNodeBinding source,
            int x, int y, int sourceX, int sourceY, int width, int height, bool fast = false)
        {
            Tick();
            var image = _graph.Image(source);
            x = Short(x + _tx);
            y = Short(y + _ty);
            var left = x;
            var top = y;
            if (!fast)
            {
                left = Math.Max(left, _clip.X);
                top = Math.Max(top, _clip.Y);
                width = Short(Math.Min(x + width, _clip.Right) - left);
                height = Short(Math.Min(y + height, _clip.Bottom) - top);
            }

            if (width <= 0 || height <= 0)
            {
                return;
            }

            sourceX += left - x;
            sourceY += top - y;
            _draws.Add(new ThawSceneDraw(binding, "image", new ThawSceneRectangle(left, top, width, height), source,
                new ThawSceneRectangle(sourceX, sourceY, width, height), null));
            var dx0 = Math.Max(Math.Max(left, 0), left - sourceX);
            var dy0 = Math.Max(Math.Max(top, 0), top - sourceY);
            var dx1 = Math.Min(Math.Min(left + width, _viewport.Width), left + image.Width - sourceX);
            var dy1 = Math.Min(Math.Min(top + height, _viewport.Height), top + image.Height - sourceY);
            RasterBudget(dx1 - dx0, dy1 - dy0);
            for (var dy = dy0; dy < dy1; dy++)
            {
                _token.ThrowIfCancellationRequested();
                for (var dx = dx0; dx < dx1; dx++)
                {
                    var offset = ((sourceY + dy - top) * image.Width + sourceX + dx - left) * 4;
                    var destination = (dy * _viewport.Width + dx) * 4;
                    var alpha = image.Pixels![offset + 3];
                    if (alpha == 0)
                    {
                        continue;
                    }
                    // The audited indexed images use binary transparency.
                    // Intermediate handset alpha behavior is not guessed.
                    if (alpha != 255)
                    {
                        throw new NotSupportedException(
                            "THAW authored preview currently requires binary PNG transparency.");
                    }

                    image.Pixels.AsSpan(offset, 4).CopyTo(_pixels.AsSpan(destination, 4));
                }
            }
        }

        private void Fill(ThawGraphNodeBinding binding, ThawSceneRectangle rectangle)
        {
            var x = Short(rectangle.X + _tx);
            var y = Short(rectangle.Y + _ty);
            var left = Math.Max(x, _clip.X);
            var top = Math.Max(y, _clip.Y);
            var width = Short(Math.Min(x + rectangle.Width, _clip.Right) - left);
            var height = Short(Math.Min(y + rectangle.Height, _clip.Bottom) - top);
            if (width <= 0 || height <= 0)
            {
                return;
            }

            var color = new[] { Value(binding, "u.b"), Value(binding, "u.a"), Value(binding, "u.c") };
            if (color.Any(value => value is < 0 or > 255))
            {
                throw Invalid("RGB rectangle color is outside the native byte range");
            }

            _draws.Add(new ThawSceneDraw(binding, "fill", new ThawSceneRectangle(left, top, width, height), null, null,
                color));
            var right = Math.Min(_viewport.Width, left + width);
            var bottom = Math.Min(_viewport.Height, top + height);
            left = Math.Max(0, left);
            top = Math.Max(0, top);
            RasterBudget(right - left, bottom - top);
            for (var dy = top; dy < bottom; dy++)
            {
                _token.ThrowIfCancellationRequested();
                for (var dx = left; dx < right; dx++)
                {
                    var offset = (dy * _viewport.Width + dx) * 4;
                    _pixels[offset] = (byte)color[0];
                    _pixels[offset + 1] = (byte)color[1];
                    _pixels[offset + 2] = (byte)color[2];
                    _pixels[offset + 3] = 255;
                }
            }
        }

        private void RasterBudget(int width, int height)
        {
            if (width <= 0 || height <= 0)
            {
                return;
            }

            _rasterPixels += (long)width * height;
            if (_rasterPixels > _limits.RasterPixels)
            {
                throw Invalid("Composited pixels exceed the aggregate rendering budget");
            }
        }
    }
}
