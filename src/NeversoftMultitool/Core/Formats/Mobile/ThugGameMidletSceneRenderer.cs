namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>
///     Defined authored-spawn snapshot: reset animation 3, initial goal state,
///     static car positions and zero elapsed time/parallax phase. Native object
///     candidate ordering, source clipping, repetition and layer interleave are
///     retained. This is an asset preview, not a gameplay simulation.
/// </summary>
public static class ThugGameMidletSceneRenderer
{
    private static readonly int[] FillColors = [2105568, 4210752, 7314902, 5590856, 0, 10924730, 15857403];

    public static ThugGameMidletSceneView Render(ThugGameMidletSceneFile scene,
        ThugGameMidletSpriteFile sprites, int levelIndex, int canvasWidth = 128, int canvasHeight = 160)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(sprites);
        if (levelIndex is < 0 or > 6 || canvasWidth is < 16 or > 1024 || canvasHeight is <= 80 or > 1024)
        {
            throw new InvalidDataException("GameMIDlet preview requires level 0–6, width 16–1024 and height 81–1024.");
        }

        return new ViewState(scene, sprites, levelIndex, canvasWidth, canvasHeight).Render();
    }

    private sealed class ViewState
    {
        private readonly List<ThugGameMidletViewDraw> _draws = [];
        private readonly List<int> _hidden = [];
        private readonly byte[] _pixels;
        private readonly ThugGameMidletObjectInstance _player;
        private readonly ThugGameMidletSceneFile _scene;
        private readonly ThugGameMidletSprite _sprite;
        private readonly int _width, _height, _bottom, _cameraX, _verticalShift, _level, _animation, _bucket;
        private long _compositedPixels;
        private int _currentLayer, _operations, _recursion;
        private bool _playerDrawn;

        public ViewState(ThugGameMidletSceneFile scene, ThugGameMidletSpriteFile sprites, int level, int width,
            int height)
        {
            _scene = scene;
            _width = width;
            _height = height;
            _bottom = height - 40;
            _level = level;
            _player = scene.Instances.LastOrDefault(item =>
                          (Definition(item).Flags & 1) != 0 && (item.StateBits & 15) == 0)
                      ?? throw new InvalidDataException("GameMIDlet scene has no authored initial player spawn.");
            _animation = 3 + (level is 3 or 4 ? 29 : 0);
            var frame = sprites.TraceAnimation(_animation).Steps[0].SpriteIndex;
            _sprite = sprites.Sprites[frame];
            if (_sprite.ImageIndex != Definition(_player).ImageIndex + (frame >> 4))
            {
                throw new InvalidDataException(
                    "GameMIDlet player image bank disagrees with the authored sprite binding.");
            }

            _cameraX = Math.Max(0, (int)Short(_player.X - width / 2));
            _verticalShift = Math.Max(0, _player.Elevation + _player.Depth - (height - 80) / 2);
            _bucket = SelectInitialBucket();
            _pixels = new byte[checked(width * (height - 80) * 4)];
            var fill = FillColors[level];
            for (var offset = 0; offset < _pixels.Length; offset += 4)
            {
                _pixels[offset] = (byte)(fill >> 16);
                _pixels[offset + 1] = (byte)(fill >> 8);
                _pixels[offset + 2] = (byte)fill;
                _pixels[offset + 3] = 255;
            }
        }

        public ThugGameMidletSceneView Render()
        {
            DrawBackground(0);
            var order = _scene.Adjacency[_bucket].InstanceIds;
            foreach (var index in order)
            {
                var instance = _scene.Instances[index];
                if ((instance.StateBits & 1024) != 0)
                {
                    continue; // Generated shadow template.
                }

                if (!_playerDrawn && InsertPlayerBefore(instance))
                {
                    DrawObject(_player, "player");
                }

                DrawObject(instance, "object");
            }

            if (!_playerDrawn)
            {
                DrawObject(_player, "player");
            }

            AdvanceLayers(_scene.Layers.Count - 1);
            return new ThugGameMidletSceneView(_level, _width, _height, _cameraX, _verticalShift,
                _player.Index, _bucket, _animation, _sprite.Index, order, _hidden, _draws, _pixels);
        }

        private ThugGameMidletObjectDefinition Definition(ThugGameMidletObjectInstance instance)
        {
            return _scene.Definitions[instance.DefinitionIndex];
        }

        private int SelectInitialBucket()
        {
            if (_scene.Instances.Count == 0 || _scene.Layers.Count == 0)
            {
                throw new InvalidDataException("GameMIDlet preview requires placed objects and background layers.");
            }
            // h.p() 4880–5051, starting from loader b6=0. The native initial
            // forward traversal skips spawn/shadow/special-car definitions.
            var selected = 0;
            var first = _scene.Instances[0];
            if (first.X + first.Depth - _player.Depth >= _cameraX)
            {
                return selected;
            }

            for (var index = 1; index < _scene.Instances.Count; index++)
            {
                var item = _scene.Instances[index];
                if ((Definition(item).Flags & (0x402000 | 1)) != 0)
                {
                    continue;
                }

                var projected = item.X + item.Depth - _player.Depth;
                if (projected < _cameraX + _width)
                {
                    selected = index;
                }

                if (projected >= _cameraX)
                {
                    break;
                }
            }

            return selected;
        }

        private void AdvanceLayers(int layer)
        {
            while (_currentLayer < layer)
            {
                DrawBackground(++_currentLayer);
            }
        }

        private void DrawBackground(int layer)
        {
            Tick();
            var selector = _scene.Layers[layer];
            var segments = _scene.Segments;
            var selected = (int)selector.InitialSegmentIndex;
            var camera = selector.ParallaxShift == 0 ? _cameraX + _player.Depth : 0;
            // h.q(): retain its initial segment and advance/rewind using
            // native cached endpoint+depth, then derive remaining repeats.
            while (segments[selected].NativeEndX + segments[selected].Depth < camera)
            {
                if (++selected >= segments.Count)
                {
                    throw new InvalidDataException("GameMIDlet background does not cover the authored preview camera.");
                }
            }

            while (selected > 0 && segments[selected - 1].Layer == layer &&
                   segments[selected - 1].NativeEndX + segments[selected - 1].Depth >= camera)
            {
                selected--;
            }

            var first = true;
            var x = 0;
            for (var index = selected; index < segments.Count; index++)
            {
                var segment = segments[index];
                if (segment.Layer != layer)
                {
                    break;
                }

                var definition = segment.IsGap ? null : _scene.BackgroundDefinitions[segment.DefinitionIndex];
                var stride = definition?.TileWidth ?? 1;
                if (stride <= 0)
                {
                    throw new InvalidDataException(
                        "GameMIDlet background repeat stride must be positive for rendering.");
                }

                var count = (int)segment.RepeatOrGapLength;
                if (first)
                {
                    var remaining = checked(segment.NativeEndX + segment.Depth - camera);
                    if (definition != null)
                    {
                        count = remaining / stride + 1;
                    }

                    x = checked(remaining - count * stride);
                    first = false;
                }

                if (x >= _width)
                {
                    break;
                }

                if (definition != null)
                {
                    var y = (definition.Flags & 1) != 0
                        ? 40
                        : _bottom - (definition.VerticalOrigin + segment.Depth) - segment.Elevation + _verticalShift;
                    var top = Math.Max(y + definition.SourceY, 40);
                    var end = Math.Min(_bottom, y + definition.TileHeight);
                    var clipHeight = Math.Min(end - top, definition.TileHeight);
                    if (clipHeight > 0 && (definition.Flags & 64) == 0)
                    {
                        var visibleCount = Math.Max(0, Math.Min(count, checked((_width - x + stride - 1) / stride)));
                        for (var copy = 0; copy < visibleCount; copy++)
                        {
                            Tick();
                            var left = checked(x + copy * stride);
                            Blit(definition.ImageIndex, left - definition.SourceX, y, left, top,
                                stride + ((definition.Flags & 8) != 0 ? definition.DepthExtent - 1 : 0), clipHeight,
                                "background", segment.Index);
                        }
                    }
                }

                x = checked(x + count * stride);
            }

            // h.g() draws the two flagged subway cars separately from b8.
            foreach (var item in _scene.Instances)
            {
                if ((Definition(item).Flags & 0x400000) == 0 || item.Layer != layer)
                {
                    continue;
                }

                if (!_playerDrawn && _player.Depth >= item.Depth + item.ExtentDepth &&
                    _player.Elevation <= item.Elevation + item.ExtentY)
                {
                    DrawIsolated(_player, _player.Layer, "player");
                }

                DrawIsolated(item, layer, "car");
            }
        }

        private void DrawIsolated(ThugGameMidletObjectInstance item, int layer, string kind)
        {
            // The Java caller discards a(l,int)'s returned cursor for nested
            // shadow/car draws. Drawing side effects still take place.
            var saved = _currentLayer;
            _currentLayer = layer;
            DrawObject(item, kind);
            _currentLayer = saved;
        }

        private void DrawObject(ThugGameMidletObjectInstance item, string kind)
        {
            Tick();
            if (++_recursion > 32)
            {
                throw new InvalidDataException("GameMIDlet generated-object recursion exceeds the preview bound.");
            }

            try
            {
                var definition = Definition(item);
                var flags = definition.Flags;
                if ((flags & 1) != 0)
                {
                    if (item.Index != _player.Index || _playerDrawn)
                    {
                        return;
                    }
                }
                else if ((flags & 0x7c000) != 0)
                {
                    if (item.StateBits > 0)
                    {
                        var shadow =
                            _scene.Instances.LastOrDefault(candidate => (Definition(candidate).Flags & 8192) != 0)
                            ?? throw new InvalidDataException(
                                "GameMIDlet collectible requires an authored shadow template.");
                        DrawIsolated(
                            shadow with
                            {
                                X = item.X,
                                Elevation = Short(item.Elevation - item.StateBits),
                                Depth = item.Depth
                            },
                            _currentLayer, "shadow");
                    }
                }
                else if ((item.StateBits & 256) != 0)
                {
                    // Initial goal-state bytes are zero, so the state&256
                    // alternate is hidden; state&128 remains visible.
                    if (!_hidden.Contains(item.Index))
                    {
                        _hidden.Add(item.Index);
                    }

                    return;
                }

                AdvanceLayers(item.Layer);
                var x = item.X - _cameraX;
                var y = _bottom - (item.Depth + item.Elevation) + _verticalShift;
                var dx = 0;
                var dy = 0;
                var count = 1;
                int width, height, sourceX, sourceY, image;
                if ((flags & 1) != 0)
                {
                    x = Short(x - _sprite.OriginX);
                    y = Short(y - _sprite.OriginY);
                    width = _sprite.Width;
                    height = _sprite.Height;
                    sourceX = _sprite.SourceX;
                    sourceY = _sprite.SourceY;
                    image = _sprite.ImageIndex;
                    _playerDrawn = true;
                }
                else
                {
                    x = Short(x - (_player.Depth - item.Depth));
                    y = Short(y - definition.ClipHeight);
                    width = definition.ClipWidth;
                    height = definition.ClipHeight;
                    sourceX = definition.SourceX;
                    sourceY = definition.SourceY;
                    image = definition.ImageIndex;
                    if ((flags & 0x200000) != 0)
                    {
                        sourceX = item.X + item.Depth < _player.X + _player.Depth ? definition.ClipWidth : 0;
                    }

                    if (item.ExtentX > definition.ExtentX)
                    {
                        dx = Positive(definition.ExtentX);
                        count = item.ExtentX / dx;
                    }
                    else if (item.ExtentY > definition.ExtentY)
                    {
                        dy = Positive(definition.ExtentY);
                        count = item.ExtentY / dy;
                    }
                    else if (item.ExtentDepth > definition.ExtentDepth)
                    {
                        dx = dy = -Positive(definition.ExtentDepth);
                        count = item.ExtentDepth / -dy;
                        x = Short(x - (count - 1) * dx);
                        y = Short(y + (count - 1) * dy);
                    }
                }

                for (var copy = 0; copy < count; copy++)
                {
                    Tick();
                    var top = Math.Max(y, 40);
                    var clipHeight = Math.Min(_bottom, y + height) - top;
                    if (clipHeight > 0)
                    {
                        Blit(image, Short(x - sourceX), Short(y - sourceY), x, top, width, clipHeight, kind,
                            item.Index);
                    }

                    x = Short(x + dx);
                    y = Short(y - dy);
                }
            }
            finally
            {
                _recursion--;
            }
        }

        private bool InsertPlayerBefore(ThugGameMidletObjectInstance item)
        {
            var definition = Definition(item);
            if ((definition.Flags & 2048) != 0)
            {
                return false;
            }

            var half = _sprite.Width / 2;
            var left = _player.X - half;
            var right = _player.X + half;
            var top = (int)_player.Elevation;
            var end = top + _sprite.Height;
            var depth = (int)_player.Depth;
            var objectRight = item.X + item.ExtentX - 1;
            var objectEnd = item.Elevation + item.ExtentY - 1;
            var objectDepthEnd = item.Depth + item.ExtentDepth - 1;
            if (left + depth + half * 2 < item.X + item.Depth ||
                left + depth > item.X + item.Depth + Math.Max(item.ExtentX, definition.ClipWidth) + item.ExtentDepth ||
                top + depth + _sprite.Height < item.Elevation + item.Depth ||
                top + depth > item.Elevation + item.Depth + Math.Max(item.ExtentY, definition.ClipHeight) +
                item.ExtentDepth)
            {
                return false;
            }

            var mask = (left <= objectRight && right >= item.X ? 1 : 0) |
                       (top <= objectEnd && end >= item.Elevation ? 2 : 0) |
                       (depth <= objectDepthEnd && depth >= item.Depth ? 4 : 0);
            return mask switch
            {
                0 or 3 => depth > objectDepthEnd,
                1 => depth > objectDepthEnd && top < objectEnd,
                2 => right < item.X && depth > objectDepthEnd,
                4 => right < item.X && top < objectEnd,
                5 => end < item.Elevation,
                6 => right < item.X,
                7 => _player.X < item.X,
                _ => false
            };
        }

        private void Blit(int imageIndex, int imageX, int imageY, int clipX, int clipY, int clipWidth, int clipHeight,
            string kind, int sourceIndex)
        {
            var image = _scene.ResourceFile.Resources[imageIndex];
            if (image.Pixels == null)
            {
                throw new InvalidDataException("GameMIDlet preview references a descriptor without an image payload.");
            }

            if (clipWidth == 0)
            {
                clipWidth = _width; // Native b.b(IIII) sentinel.
            }

            if (clipHeight == 0)
            {
                clipHeight = _height;
            }

            var left = Math.Max(Math.Max(clipX, 0), imageX);
            var top = Math.Max(Math.Max(clipY, 40), imageY);
            var right = Math.Min(Math.Min(clipX + clipWidth, _width), imageX + image.Width);
            var end = Math.Min(Math.Min(clipY + clipHeight, _bottom), imageY + image.Height);
            if (right <= left || end <= top)
            {
                return;
            }

            _compositedPixels += (long)(right - left) * (end - top);
            if (_compositedPixels > 16 * 1024 * 1024)
            {
                throw new InvalidDataException("GameMIDlet preview exceeds sixteen megapixels of compositing work.");
            }

            _draws.Add(new ThugGameMidletViewDraw(_draws.Count, kind, sourceIndex, imageIndex,
                imageX, imageY, clipX, clipY, clipWidth, clipHeight));
            for (var y = top; y < end; y++)
            {
                for (var x = left; x < right; x++)
                {
                    var source = ((y - imageY) * image.Width + x - imageX) * 4;
                    var target = ((y - 40) * _width + x) * 4;
                    var alpha = image.Pixels[source + 3];
                    for (var channel = 0; channel < 3; channel++)
                    {
                        _pixels[target + channel] = (byte)((image.Pixels[source + channel] * alpha +
                                                        _pixels[target + channel] * (255 - alpha) + 127) / 255);
                    }
                }
            }
        }

        private void Tick()
        {
            if (++_operations > 100_000)
            {
                throw new InvalidDataException("GameMIDlet preview exceeds 100,000 drawing operations.");
            }
        }

        private static short Short(int value)
        {
            return unchecked((short)value);
        }

        private static int Positive(short value)
        {
            return value > 0
                ? value
                : throw new InvalidDataException("GameMIDlet object repeat stride must be positive for rendering.");
        }
    }
}
