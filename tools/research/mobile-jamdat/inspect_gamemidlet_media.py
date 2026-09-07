"""Static GameMIDlet media census and embedded Nokia OTA reconstruction.

Reads class-file constants and Code attributes; never loads or executes Java.
The three tone initializers are restricted to the audited h.class SHA-256.
No files are written. JSON includes exact bytes, hashes and source offsets.
"""
import argparse
import hashlib
import json
from pathlib import Path
import struct


NOKIA_CLASS_SHA = "c79f5e88c6dd6e0da3b7a6193eda852b04bab8fb65d4ba9742398b33f89de5c7"
ARRAYS = [("db", 335, 427, 696, [2, 6]),
          ("dc", 427, 519, 697, [7]),
          ("dd", 519, 634, 695, [0, 3, 5])]


class Reader:
    def __init__(self, data):
        self.data, self.position = data, 0

    def take(self, count):
        assert 0 <= count <= len(self.data) - self.position
        result = self.data[self.position:self.position + count]
        self.position += count
        return result

    def u1(self):
        return self.take(1)[0]

    def u2(self):
        return int.from_bytes(self.take(2), "big")

    def u4(self):
        return int.from_bytes(self.take(4), "big")


def class_file(data):
    reader = Reader(data)
    assert reader.u4() == 0xCAFEBABE
    reader.take(4)
    constants = [None] * reader.u2()
    index = 1
    while index < len(constants):
        tag = reader.u1()
        if tag == 1:
            # API names are ASCII; modified UTF-8 story text is irrelevant.
            constants[index] = reader.take(reader.u2()).decode("utf-8", errors="replace")
        elif tag in (3, 4, 9, 10, 11, 12, 17, 18):
            reader.take(4)
        elif tag in (5, 6):
            reader.take(8)
            index += 1
        elif tag in (7, 8, 16, 19, 20):
            reader.take(2)
        elif tag == 15:
            reader.take(3)
        else:
            raise ValueError(f"Unknown constant-pool tag {tag}")
        index += 1
    reader.take(6)
    reader.take(2 * reader.u2())
    methods = []

    def attributes():
        result = []
        for _ in range(reader.u2()):
            name = constants[reader.u2()]
            length = reader.u4()
            offset = reader.position
            result.append((name, offset, reader.take(length)))
        return result

    for section in range(2):
        for _ in range(reader.u2()):
            access, name, descriptor = reader.u2(), constants[reader.u2()], constants[reader.u2()]
            for attribute, offset, payload in attributes():
                if section == 1 and attribute == "Code":
                    code = Reader(payload)
                    code.take(4)
                    length = code.u4()
                    code_offset = offset + code.position
                    methods.append(dict(name=name, descriptor=descriptor, access=access,
                                        codeOffset=code_offset, code=code.take(length)))
                    code.take(code.u2() * 8)
                    for _ in range(code.u2()):
                        code.take(2)
                        code.take(code.u4())
                    assert code.position == len(payload)
    attributes()
    assert reader.position == len(data)
    return [value for value in constants if isinstance(value, str)], methods


def reconstruct_array(code, start, end, field_index):
    reader = Reader(code[start:end])

    def integer():
        opcode = reader.u1()
        if 2 <= opcode <= 8:
            return opcode - 3
        if opcode == 16:
            return struct.unpack("b", reader.take(1))[0]
        if opcode == 17:
            return struct.unpack(">h", reader.take(2))[0]
        raise ValueError(f"Nonconstant array value opcode {opcode}")

    count = integer()
    assert 0 < count <= 128 and reader.take(2) == bytes([188, 8])  # newarray T_BYTE
    values = []
    for index in range(count):
        assert reader.u1() == 89 and integer() == index  # dup; constant index
        value = integer()
        assert -128 <= value <= 127 and reader.u1() == 84  # bastore
        values.append(value & 255)
    assert reader.u1() == 179 and reader.u2() == field_index  # putstatic
    assert reader.position == len(reader.data)
    return bytes(values)


def inspect(directory):
    result = dict(classes=[], embeddedTones=[], pngCount=0, pngAnimationChunks=[])
    for path in sorted(directory.rglob("*.class")):
        data = path.read_bytes()
        constants, methods = class_file(data)
        references = [value for value in constants if any(term in value for term in
                      ("javax/microedition/media", "com/nokia/mid/sound", "audio/", "video/", "VideoControl"))]
        sha = hashlib.sha256(data).hexdigest()
        result["classes"].append(dict(path=str(path), sha256=sha, mediaReferences=references))
        if sha == NOKIA_CLASS_SHA:
            method, = [item for item in methods if item["name"] == "<clinit>" and item["descriptor"] == "()V"]
            for field, start, end, field_index, cues in ARRAYS:
                tone = reconstruct_array(method["code"], start, end, field_index)
                result["embeddedTones"].append(dict(field=field, source=str(path), sourceSha256=sha,
                    method="<clinit>()V", methodCodeFileOffset=method["codeOffset"],
                    bytecodeOffset=start, bytecodeEndExclusive=end,
                    classFileOffset=method["codeOffset"] + start, fieldReference=field_index,
                    cueIds=cues, length=len(tone), sha256=hashlib.sha256(tone).hexdigest(), hex=tone.hex()))

    def png_chunks(data, name):
        assert data[:8] == b"\x89PNG\r\n\x1a\n"
        result["pngCount"] += 1
        position = 8
        while position < len(data):
            length = int.from_bytes(data[position:position + 4], "big")
            kind = data[position + 4:position + 8]
            assert position + 12 + length <= len(data)
            if kind in (b"acTL", b"fcTL", b"fdAT"):
                result["pngAnimationChunks"].append(dict(path=name, chunk=kind.decode("ascii"), offset=position))
            position += 12 + length
            if kind == b"IEND":
                break
        assert position == len(data)

    for path in sorted(directory.rglob("*.png")):
        png_chunks(path.read_bytes(), str(path))
    # Known image-only level payloads: metadata length then length-prefixed PNGs.
    for path in sorted(directory.glob("l[0-6].bin")):
        data = path.read_bytes()
        position = 4 + struct.unpack_from("<i", data)[0]
        image = 0
        while position < len(data):
            length = struct.unpack_from("<i", data, position)[0]
            assert length > 0 and position + 4 + length <= len(data)
            png_chunks(data[position + 4:position + 4 + length], f"{path}:image{image}")
            position += 4 + length
            image += 1
        assert position == len(data)
    return result


def verify_export(report, directory, export):
    manifest = json.loads((export / "embedded_tones.json").read_text(encoding="utf-8"))
    source = (directory / "h.class").resolve()
    assert Path(manifest["source"]).resolve() == source
    assert manifest["audio"]["sourceSha256"] == hashlib.sha256(source.read_bytes()).hexdigest()
    expected = report["embeddedTones"]
    actual = manifest["audio"]["tones"]
    assert len(actual) == len(expected)
    for left, right in zip(expected, actual):
        for field in ("field", "method", "methodCodeFileOffset", "bytecodeOffset", "bytecodeEndExclusive",
                      "classFileOffset", "fieldReference", "cueIds", "length", "sha256"):
            assert left[field] == right[field], field
        assert "bytes" not in right
        assert right["fileName"] == f"embedded_{left['field']}.ott"
        assert (export / right["fileName"]).read_bytes() == bytes.fromhex(left["hex"])
    assert len(list(export.glob("*.ott"))) == len(expected)
    return dict(tones=len(expected), exactBytes=sum(tone["length"] for tone in expected),
                sourceSha256=manifest["audio"]["sourceSha256"], provenance="all fields match")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--export", type=Path, help="Read-only verification of the CLI audio output subdirectory")
    arguments = parser.parse_args()
    report = inspect(arguments.directory)
    if arguments.export:
        report["exportVerification"] = verify_export(report, arguments.directory, arguments.export)
    print(json.dumps(report, indent=2))
