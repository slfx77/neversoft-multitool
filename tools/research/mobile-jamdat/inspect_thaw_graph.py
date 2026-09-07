"""Read-only THAW graph feasibility probe from static JAMDAT Java loaders.

Parses proven primitive/media/PNG nodes; explicitly reports unsupported nodes.
No game code executes and no source/output files are written. Reconstructed
PNGs must close all chunks, retain valid original CRCs and decode through PIL.
"""
import argparse
import hashlib
import io
import json
from pathlib import Path
import struct
import zlib
from PIL import Image


def digest(data):
    return hashlib.sha256(data).hexdigest()


class Reader:
    def __init__(self, data, dependencies=(), extended=False):
        self.data, self.position = data, 0
        self.nodes, self.external = [], list(dependencies)
        self.extended = extended
        self.header, self.roots, self.references, self.allocations = None, [], [], []

    def raw(self, length):
        if not 0 <= length <= len(self.data) - self.position:
            raise ValueError(f"Invalid/truncated length {length} at {self.position}")
        result = self.data[self.position:self.position + length]
        self.position += length
        return result

    def byte(self):
        return self.raw(1)[0]

    def integer(self):
        return int.from_bytes(self.raw(4), "big", signed=True)

    def signed(self):
        return struct.unpack("b", self.raw(1))[0]

    def compact(self):
        value, shift = 0, 0
        for _ in range(3):
            byte = self.byte()
            value |= (byte >> 1) << shift
            shift += 7
            if not byte & 1:
                value = value - (1 << shift) if byte & 128 else value
                if not -32768 <= value <= 32767:
                    raise ValueError("Compact short out of range")
                return value
        raise ValueError("Unterminated compact short")

    def object(self, kind=0, typed=True):
        offset = self.position
        tag = self.compact()
        if tag == 1:
            self.references.append(dict(offset=offset, tag=tag, nodeIndex=None, scope="null"))
            return None
        if tag != 0:
            if tag < 2:
                raise ValueError("Negative object reference tag")
            if self.header and self.header["dependencyMetadata"] and not self.external:
                self.references.append(dict(offset=offset, tag=tag, nodeIndex=None, scope="unresolved external/local reference"))
                raise NotImplementedError(f"External object tables required for tag {tag} at {offset}")
            index = tag - 2
            values = self.external + self.nodes
            if not 0 <= index < len(values) or (index >= len(self.external) and values[index] is None):
                raise ValueError(f"Unresolved object reference {index} at {offset}")
            self.references.append(dict(offset=offset, tag=tag, nodeIndex=values[index]["index"] if values[index] else None,
                                        scope="external" if index < len(self.external) else "local"))
            return values[index]
        if typed:
            kind = self.compact()
        index = len(self.nodes)
        if index >= 100000:
            raise ValueError("Graph node budget exceeded")
        self.nodes.append(None)
        result = dict(type=kind, index=index, offset=offset)
        self.allocations.append(result)
        self.references.append(dict(offset=offset, tag=tag, nodeIndex=index, scope="new"))
        if kind in (12, 17, 3):
            length = self.integer() if kind == 12 else self.compact()
            if kind == 3:
                length = length * 3 + 4
            result["data"] = self.raw(length)
        elif kind == 13:
            result["value"] = self.integer()
        elif kind == -4:
            result["value"] = self.compact()
        elif kind == -3:
            result["value"] = struct.unpack("b", self.raw(1))[0]
        elif kind == -2:
            result["value"] = self.byte()
        elif kind in (2, 7):
            result.update(self.image(kind, result))
        elif kind == 22:
            result["values"] = [self.integer() for _ in range(self.compact())]
        elif self.extended:
            self.extended_object(result)
        else:
            raise NotImplementedError(f"Unresolved object type {kind} at member offset {offset}")
        result["endOffset"] = self.position
        self.nodes[index] = result
        return result

    def extended_object(self, node):
        """Experimental typed fields from i/h loaders; no runtime mutation."""
        kind = node["type"]
        fields = node["nativeFields"] = []

        def scalar(name, reader):
            offset = self.position
            value = reader()
            storage = {"compact": "compact signed short", "integer": "BE32 signed integer",
                       "signed": "signed byte", "byte": "raw flags byte" if name.endswith("Flags") else "raw boolean byte"}[reader.__name__]
            fields.append(dict(name=name, offset=offset, storage=storage, value=value, nodeIndex=None))
            return value

        def reference(name, typ=0, typed=True):
            offset = self.position
            value = self.object(typ, typed)
            fields.append(dict(name=name, offset=offset, storage="object reference", value=None,
                               nodeIndex=value["index"] if value else None))
            return value

        def base():
            for name in ("m.ab", "m.bI", "m.bB", "m.aQ"):
                scalar(name, self.compact)
            scalar("m.bHFlags", self.byte)

        def container():
            base()
            scalar("h.ao", self.compact); scalar("h.aH", self.compact)
            scalar("h.h", self.byte); scalar("h.by", self.signed)
            count = scalar("h.childCount", self.compact)
            assert count >= 0
            for index in range(count):
                reference(f"h.children[{index}]", -58)

        def image_object():
            base(); reference("h.g", -21)
            for name in ("h.q", "h.bJ", "h.discardedBoolean0", "h.discardedBoolean1"):
                scalar(name, self.byte)
            scalar("h.discardedShort", self.compact)

        def overlay():
            container()
            for name, typ in (("h.bF", 6), ("h.aX", 6), ("h.bw", 4)):
                reference(name, typ)
            scalar("h.q", self.byte); scalar("h.bJ", self.byte)
            count = scalar("h.ag", self.integer)
            assert 0 <= count <= 100000
            for index in range(count):
                reference(f"h.ba[{index}]", -58)

        if kind in (11, 21):
            count = self.compact() * (8 if kind == 11 else 1)
            assert count >= 0
            node["values"] = [self.compact() for _ in range(count)]
        elif kind == 9:
            count = self.compact()
            assert count > 0
            node["values"] = [self.compact()] + [0] * (count - 1)
        elif kind == 10:
            reference("s.m", 11, False); reference("s.b", -21)
        elif kind == 8:
            reference("c.y", 9, False); reference("c.j", 10)
        elif kind == 1:
            image_object()
        elif kind == 4:
            container()
        elif kind == 5:
            base(); scalar("u.discardedBoolean", self.byte)
            for name in ("u.b", "u.a", "u.c"):
                scalar(name, self.compact)
        elif kind == 6:
            container(); reference("h.bm", -58)
            for name in ("h.bJ", "h.q", "h.k"):
                scalar(name, self.byte)
            scalar("h.j", self.signed); scalar("h.N", self.signed)
        elif kind == 14:
            image_object(); reference("h.aU", -57); scalar("h.d", self.integer)
        elif kind in (15, 18):
            overlay()
            if kind == 15:
                scalar("h.selection", self.integer); scalar("h.F", self.byte); scalar("h.k", self.byte)
        elif kind == 16:
            base(); reference("h.be", 17, False); reference("h.w", 8, False)
            scalar("h.N", self.signed); scalar("h.discardedShort", self.compact); scalar("h.q", self.byte)
        elif kind == 19:
            scalar("k.e", self.integer); scalar("k.d", self.byte); scalar("k.f", self.integer)
            count = scalar("k.count", self.compact)
            assert count >= 0
            for index in range(count):
                reference(f"k.c[{index}]", -1)
        elif kind == 20:
            reference("e.b", -1); scalar("e.f", self.integer); scalar("e.enabled", self.byte)
            scalar("a.e", self.signed); reference("a.h", 21, False)
        else:
            raise NotImplementedError(f"Unresolved extended type {kind} at {node['offset']}")

    def image(self, kind, node):
        if kind == 2:
            length, colors, alpha, retain = self.integer(), self.compact(), self.compact(), self.byte()
            node["rawRetainTemplate"] = retain
            if not 1 <= colors <= 256 or not 0 <= alpha <= 256 or length < 21:
                raise ValueError("Invalid indexed PNG metadata")
            ihdr = self.raw(17)
            transparency = self.raw(alpha + 4) if alpha else b""
            idat_length = self.raw(4)
            # The packed raw tail includes the first two zero IEND length
            # bytes; the class constant supplies its final ten bytes.
            idat = self.raw(length - (alpha + 4 if alpha else 0) - 21)
            template = bytearray(bytes.fromhex("89504e470d0a1a0a0000000d49484452") + ihdr
                                 + bytes(colors * 3 + 12)
                                 + (struct.pack(">I", alpha) + b"tRNS" + transparency if alpha else b"")
                                 + idat_length + b"IDAT" + idat + bytes.fromhex("000049454e44ae426082"))
            template_source = None
        else:
            source = self.object(-21, True)
            node["templateSource"] = source["index"]
            template = source["template"]
            if template is None:
                raise ValueError("Palette variant references a PNG whose template was not retained")
            template_source, retain = source["index"], False
        palette = self.object(3, False)
        node["paletteNode"] = palette["index"]
        if "memberIndex" in palette:
            node["paletteMemberIndex"] = palette["memberIndex"]
        if kind == 7 and "memberIndex" in source:
            node["templateMemberIndex"] = source["memberIndex"]
        data = palette["data"]
        template[33:37] = struct.pack(">I", len(data) - 4)
        template[37:41] = b"PLTE"
        if 41 + len(data) > len(template):
            raise ValueError("Palette extends beyond retained PNG template")
        template[41:41 + len(data)] = data
        position, chunks = 8, []
        while position < len(template):
            length = int.from_bytes(template[position:position + 4], "big")
            if position + 12 + length > len(template):
                raise ValueError("Reconstructed PNG chunk exceeds image")
            name = template[position + 4:position + 8]
            payload = template[position + 8:position + 8 + length]
            crc = int.from_bytes(template[position + 8 + length:position + 12 + length], "big")
            if zlib.crc32(name + payload) & 0xffffffff != crc:
                raise ValueError(f"Reconstructed PNG CRC mismatch in {name!r}")
            chunks.append(name.decode("ascii"))
            position += length + 12
        if position != len(template) or chunks[-1] != "IEND":
            raise ValueError("Reconstructed PNG does not close at IEND")
        image = Image.open(io.BytesIO(template)).convert("RGBA")
        return dict(png=bytes(template), width=image.width, height=image.height,
                    rgbaSha256=digest(image.tobytes()), paletteNode=palette["index"],
                    templateSource=template_source, rawRetainTemplate=int(retain) if kind == 2 else None,
                    template=template if retain else None, chunks=chunks)

    def graph(self):
        flag = self.byte()
        dependency_count = self.integer()
        if not 0 <= dependency_count <= 100000:
            raise ValueError("Invalid dependency metadata count")
        dependency_metadata = [self.compact() for _ in range(dependency_count)]
        count, node_count = self.integer(), self.integer()
        if not 0 <= count <= 100000 or not 0 <= node_count <= 100000:
            raise ValueError("Invalid graph counts")
        header = dict(flag=flag, dependencyMetadata=dependency_metadata, roots=count,
                      nodes=node_count, dataOffset=self.position)
        self.header = header
        roots = self.roots
        for _ in range(count):
            roots.append(self.object())
        if self.position != len(self.data) or len(self.nodes) != node_count:
            raise ValueError(f"Graph does not close: position {self.position}/{len(self.data)}, nodes {len(self.nodes)}/{node_count}")
        return header, roots


def members(first):
    raw = first.read_bytes()
    size, total = struct.unpack_from(">ii", raw)
    assert size in (4096, 16384) and 8 < total <= 64 * 1024 * 1024
    count = (total + size - 1) // size
    chunks = [(first.parent / f"game.{index}").read_bytes() for index in range(count)]
    assert all(len(data) == min(size, total - index * size) for index, data in enumerate(chunks))
    joined = b"".join(chunks)
    reader = Reader(joined)
    reader.raw(8)
    member_count = reader.compact()
    offsets = [reader.integer() for _ in range(member_count)] + [total]
    assert offsets[0] == reader.position and all(a < b for a, b in zip(offsets, offsets[1:]))
    return joined, [(offsets[index], joined[offsets[index]:offsets[index + 1]]) for index in range(member_count)]


def report_node(node):
    result = {key: value for key, value in node.items() if key not in ("png", "data", "template")}
    for key in ("png", "data"):
        if key in node:
            result[key + "Bytes"] = len(node[key])
            result[key + "Sha256"] = digest(node[key])
    if "data" in node:
        result["prefixHex"] = node["data"][:16].hex()
    return result


def graph_digest(header, roots, nodes, references=()):
    """Stable golden over every decoded typed value, payload hash and binding."""
    output = io.BytesIO()

    def integer(value):
        output.write(struct.pack("<i", value))

    def string(value):
        encoded = value.encode("utf-8")
        integer(len(encoded)); output.write(encoded)

    integer(header["flag"])
    integer(len(header["dependencyMetadata"]))
    for value in header["dependencyMetadata"]:
        integer(value)
    for key in ("roots", "nodes", "dataOffset"):
        integer(header[key])
    for root in roots:
        integer(root["index"] if root else -1)
    for node in nodes:
        for key in ("index", "type", "offset", "endOffset"):
            integer(node[key])
        integer(node.get("value", 0))
        values = node.get("values")
        integer(len(values) if values is not None else -1)
        for value in values or []:
            integer(value)
        data = node.get("data")
        integer(len(data) if data is not None else -1)
        if data is not None:
            output.write(hashlib.sha256(data).digest())
        png = node.get("png")
        integer(1 if png is not None else 0)
        if png is not None:
            output.write(hashlib.sha256(png).digest())
            output.write(bytes.fromhex(node["rgbaSha256"]))
            for value in (node["width"], node["height"], node["paletteNode"],
                          node["templateSource"] if node["templateSource"] is not None else -1,
                          node["rawRetainTemplate"] if node["rawRetainTemplate"] is not None else -1):
                integer(value)
        fields = node.get("nativeFields", [])
        integer(len(fields))
        for field in fields:
            string(field["name"]); integer(field["offset"]); string(field["storage"])
            integer(1 if field["value"] is not None else 0)
            if field["value"] is not None:
                integer(field["value"])
            integer(field["nodeIndex"] if field["nodeIndex"] is not None else -1)
    integer(len(references))
    for reference in references:
        integer(reference["offset"]); integer(reference["tag"])
        integer(reference["nodeIndex"] if reference["nodeIndex"] is not None else -1)
        string(reference["scope"])
    return digest(output.getvalue())


def inspect(first, extended=False):
    joined, entries = members(first)
    reports = []
    for index, (offset, data) in enumerate(entries):
        reader = Reader(data, extended=extended)
        report = dict(member=index, offset=offset, bytes=len(data), sha256=digest(data))
        try:
            header, roots = reader.graph()
            report.update(complete=True, header=header, rootNodeIds=[item["index"] if item else None for item in roots],
                          decodedDigest=graph_digest(header, roots, reader.nodes, reader.references))
        except (ValueError, NotImplementedError, KeyError) as error:
            report.update(complete=False, error=str(error), stoppedAt=reader.position)
        report["decodedNodes"] = [report_node(node) for node in reader.nodes if node is not None]
        reports.append(report)
    return dict(source=str(first), joinedSha256=digest(joined), members=reports)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game_zero", type=Path)
    parser.add_argument("--extended", action="store_true", help="Experimental remaining i/h scalar and object fields; no dependency guessing")
    arguments = parser.parse_args()
    print(json.dumps(inspect(arguments.game_zero, arguments.extended), indent=2))
