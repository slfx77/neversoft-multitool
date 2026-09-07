"""Independent authored THAW container/sprite drawing from static Java bytecode.

No game code runs. The viewport is the root's authored rectangle before actions:
origin=(root.x,root.y), size=(root.width,root.height), with transparent uncovered
pixels. Native child order, visibility, translations, clipping, image repeats,
and type-10 frame crops/offsets are retained. This is not a gameplay camera.
"""
import argparse
import io
import json
from pathlib import Path

from PIL import Image

from resolve_thaw_graph import resolved, digest


def short(value):
    return (value + 32768) % 65536 - 32768


def binding(node):
    return dict(memberIndex=node["memberIndex"], nodeIndex=node["index"])


class Renderer:
    def __init__(self, readers, width, height, origin=(0, 0), frame_overrides=None):
        assert 0 < width <= 32767 and 0 < height <= 32767 and width * height <= 16_777_216
        self.readers = readers
        self.image = Image.new("RGBA", (width, height))
        self.translation = tuple(short(-value) for value in origin)
        self.clip = (0, 0, width, height)
        self.draws, self.placements, self.images = [], [], {}
        self.active = set()
        self.frame_overrides = frame_overrides or {}

    @staticmethod
    def fields(node):
        return {field["name"]: field for field in node.get("nativeFields", [])}

    def target(self, field):
        return (self.readers[field["memberIndex"]].nodes[field["nodeIndex"]]
                if field["nodeIndex"] is not None else None)

    def bitmap(self, node):
        key = (node["memberIndex"], node["index"])
        if key not in self.images:
            self.images[key] = Image.open(io.BytesIO(node["png"])).convert("RGBA")
        return self.images[key]

    def blit(self, placement, source, x, y, sx, sy, width, height, fast=False):
        # i.a(t,SSSSSS,t), offsets 0-185; j.a sets an exact Graphics clip and
        # draws the whole image at (destination-source), without scaling.
        x, y = short(x + self.translation[0]), short(y + self.translation[1])
        left, top, right, bottom = x, y, x + width, y + height
        if not fast:
            left, top = max(left, self.clip[0]), max(top, self.clip[1])
            right, bottom = min(right, self.clip[2]), min(bottom, self.clip[3])
            width, height = short(right - left), short(bottom - top)
        if width <= 0 or height <= 0:
            return
        sx, sy = sx + left - x, sy + top - y
        self.draws.append(dict(placement=binding(placement), kind="image", source=binding(source),
                               destination=[left, top, width, height], sourceRectangle=[sx, sy, width, height]))
        assert len(self.draws) <= 100_000
        image = self.bitmap(source)
        # Canvas bounds and image bounds are physical raster limits, separate
        # from the logical native clip already represented in the trace.
        dx0, dy0 = max(left, 0, left - sx), max(top, 0, top - sy)
        dx1 = min(left + width, self.image.width, left + image.width - sx)
        dy1 = min(top + height, self.image.height, top + image.height - sy)
        if dx0 < dx1 and dy0 < dy1:
            crop = image.crop((sx + dx0 - left, sy + dy0 - top, sx + dx1 - left, sy + dy1 - top))
            self.image.alpha_composite(crop, (dx0, dy0))

    def fill(self, node, x, y, width, height, color):
        x, y = short(x + self.translation[0]), short(y + self.translation[1])
        left, top = max(x, self.clip[0]), max(y, self.clip[1])
        width = short(min(x + width, self.clip[2]) - left)
        height = short(min(y + height, self.clip[3]) - top)
        if width <= 0 or height <= 0:
            return
        assert all(0 <= value <= 255 for value in color)
        self.draws.append(dict(placement=binding(node), kind="fill", destination=[left, top, width, height], color=color))
        left, top, right, bottom = max(0, left), max(0, top), min(self.image.width, left + width), min(self.image.height, top + height)
        if left < right and top < bottom:
            self.image.paste(tuple(color) + (255,), (left, top, right, bottom))

    def repeated(self, node, source, x, y, width, height):
        # Literal h.b(t) 846-1348: either repeat flag enters the same two-axis
        # loop. Preserve the native post-cull column-progress reset to zero.
        image = self.bitmap(source)
        tx, ty = self.translation
        global_x, global_y = short(x + tx), short(y + ty)
        left, top = max(global_x, self.clip[0]), max(global_y, self.clip[1])
        right, bottom = min(global_x + width, self.clip[2]), min(global_y + height, self.clip[3])
        clipped_w, clipped_h = short(right - left), short(bottom - top)
        if clipped_w <= 0 or clipped_h <= 0:
            return
        full_vertical = global_y == top and short(global_y + height - 1) == short(top + clipped_h - 1)
        inclusive_right = short(left + clipped_w - 1)
        skipped = (left - global_x) // image.width if left > global_x else 0
        start_global_x = global_x + skipped * image.width
        columns = (inclusive_right - start_global_x) // image.width + 1
        start_x = start_global_x - tx
        local_left, local_right = short(left - tx), short(inclusive_right - tx)
        row_y = y
        for row_progress in range(0, height, image.height):
            tile_h = min(image.height, short(height - row_progress))
            tile_x, column_progress = start_x, 0
            for _ in range(columns):
                tile_w = min(image.width, short(width - column_progress))
                fast = full_vertical and tile_x >= local_left and tile_x + image.width < local_right
                self.blit(node, source, short(tile_x), short(row_y), 0, 0, tile_w, tile_h, fast)
                tile_x += image.width
                column_progress += tile_w
            row_y += image.height

    def draw(self, node, parent=None, child_index=None):
        key = (node["memberIndex"], node["index"])
        assert key not in self.active and len(self.active) < 128
        self.active.add(key)
        fields = self.fields(node)
        value = lambda name: fields[name]["value"]
        x, y, width, height = [value(name) for name in ("m.ab", "m.bI", "m.bB", "m.aQ")]
        visible = bool(value("m.bHFlags") & 1)
        self.placements.append(dict(binding=binding(node), parent=binding(parent) if parent else None,
                                    childIndex=child_index, type=node["type"], visible=visible,
                                    rectangle=[x, y, width, height], translation=list(self.translation), clip=list(self.clip)))
        if parent is not None and not visible:
            self.active.remove(key)
            return
        kind = node["type"]
        if kind == 4:
            old_translation, old_clip = self.translation, self.clip
            dx, dy = short(x - value("h.ao")), short(y - value("h.aH"))
            self.translation = short(old_translation[0] + dx), short(old_translation[1] + dy)
            if value("h.h"):
                # Native container clip is intersected in local coordinates,
                # then translated back by i.a(SSSS,t).
                tx, ty = self.translation
                clip_x, clip_y = short(old_clip[0] - tx), short(old_clip[1] - ty)
                left, top = max(value("h.ao"), clip_x), max(value("h.aH"), clip_y)
                cw = short(min(value("h.ao") + width, clip_x + old_clip[2] - old_clip[0]) - left)
                ch = short(min(value("h.aH") + height, clip_y + old_clip[3] - old_clip[1]) - top)
                self.clip = short(left + tx), short(top + ty), short(left + tx) + cw, short(top + ty) + ch
            if self.clip[0] < self.clip[2] and self.clip[1] < self.clip[3]:
                children = [self.target(fields[f"h.children[{index}]"]) for index in range(value("h.childCount"))]
                # Source attachment moves repeated children to the tail. The
                # audited level containers have only unique, non-null children.
                assert all(child is not None for child in children)
                assert len({(child["memberIndex"], child["index"]) for child in children}) == len(children)
                for index, child in enumerate(children):
                    self.draw(child, node, index)
            self.translation, self.clip = old_translation, old_clip
        elif kind == 5:
            self.fill(node, x, y, width, height, [value(name) for name in ("u.b", "u.a", "u.c")])
        elif kind == 1:
            source = self.target(fields["h.g"])
            if source is not None:
                if value("h.q") or value("h.bJ"):
                    self.repeated(node, source, x, y, width, height)
                else:
                    self.blit(node, source, x, y, 0, 0, width, height)
        elif kind == 14:
            source = self.target(fields["h.aU"])
            if source is not None:
                assert source["type"] == 10
                bank = self.fields(source)
                table = self.target(bank["s.m"])["values"]
                assert len(table) >= 8 and len(table) % 8 == 0
                raw_frame, count = self.frame_overrides.get(key, value("h.d")), len(table) // 8
                frame = abs(raw_frame) % count * (-1 if raw_frame < 0 else 1)
                index = frame * 8  # Native loader i.a(int,h) normalizes first.
                assert 0 <= index <= len(table) - 8
                sx, sy, sw, sh, ox, oy, _, _ = table[index:index + 8]
                self.blit(node, self.target(bank["s.b"]), short(x + ox), short(y + oy), sx, sy, sw, sh)
        else:
            raise ValueError(f"Untraced container draw type {kind} at {key}")
        self.active.remove(key)


def render(first, output):
    report, readers = resolved(first, return_readers=True)
    output.mkdir(parents=True, exist_ok=True)
    scenes = []
    for member in (25, 27, 29):
        root = readers[member].roots[0]
        fields = Renderer.fields(root)
        x, y, width, height = [fields[name]["value"] for name in ("m.ab", "m.bI", "m.bB", "m.aQ")]
        renderer = Renderer(readers, width, height, (x, y))
        renderer.draw(root)
        name = f"member_{member:03}.png"
        renderer.image.save(output / name)
        result = dict(memberIndex=member, root=binding(root), viewport=[x, y, width, height],
                      png=name, rgbaSha256=digest(renderer.image.tobytes()), placements=renderer.placements, draws=renderer.draws)
        scenes.append(result)
    result = dict(profile=report["profile"], loaderSha256=report["classSha256"], joinedSha256=report["joinedSha256"],
                  definition="authored root rectangle before actions; transparent uncovered pixels", scenes=scenes)
    (output / "containers.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8", newline="\n")
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game_zero", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    result = render(args.game_zero, args.output)
    print(json.dumps({"profile": result["profile"], "scenes": [dict(member=s["memberIndex"], placements=len(s["placements"]), draws=len(s["draws"]), rgbaSha256=s["rgbaSha256"]) for s in result["scenes"]]}))
