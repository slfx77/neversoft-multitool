"""Read supplied Nokia OTA tone instructions; research only, no phone/game execution.

Grammar: Nokia Smart Messaging Specification 3.0.0, section 3.6. This inspector
records pattern repeats and does not invent a synthesizer or handset waveform.
"""
import hashlib
import json
import pathlib


class Bits:
    def __init__(self, data):
        self.data, self.position = data, 0

    def read(self, count):
        if self.position + count > len(self.data) * 8:
            raise ValueError("Truncated OTA tone")
        result = 0
        for _ in range(count):
            result = result * 2 + ((self.data[self.position // 8] >> (7 - self.position % 8)) & 1)
            self.position += 1
        return result

    def align(self):
        while self.position % 8:
            assert self.read(1) == 0


def inspect(data):
    bits = Bits(data)
    assert bits.read(8) == 2
    assert bits.read(7) == 0x25
    bits.align()
    assert bits.read(7) == 0x1d
    assert bits.read(3) == 1
    title = bytes(bits.read(8) for _ in range(bits.read(4))).decode("latin-1")
    patterns = []
    for _ in range(bits.read(8)):
        assert bits.read(3) == 0
        pattern = {"id": bits.read(2), "repeats": bits.read(4), "instructions": []}
        for _ in range(bits.read(8)):
            opcode = bits.read(3)
            if opcode == 1:
                note, duration, modifier = bits.read(4), bits.read(3), bits.read(2)
                assert note <= 12 and duration <= 5
                instruction = {"op": "note", "note": note, "duration": duration, "modifier": modifier}
            elif opcode in (2, 3, 4, 5):
                size = {2: 2, 3: 2, 4: 5, 5: 4}[opcode]
                value = bits.read(size)
                assert opcode != 3 or value != 3
                instruction = {"op": {2: "scale", 3: "style", 4: "tempo", 5: "volume"}[opcode], "value": value}
            else:
                raise ValueError(f"Reserved instruction {opcode}")
            pattern["instructions"].append(instruction)
        patterns.append(pattern)
    bits.align()
    assert bits.read(8) == 0
    assert bits.position == len(data) * 8
    return {"title": title, "patterns": patterns}


def main():
    root = pathlib.Path("Sample/Builds")
    catalog = json.loads((root / "mobile-catalog.json").read_text(encoding="utf-8-sig"))
    distinct = {}
    for variant in catalog["variants"]:
        if variant["status"] != "imported" or variant["title"]["platform"] != "J2ME":
            continue
        for path in (root / variant["outputPath"] / "Contents").rglob("*.ott"):
            data = path.read_bytes()
            digest = hashlib.sha256(data).hexdigest()
            if digest not in distinct:
                distinct[digest] = {"sha256": digest, "bytes": len(data), "sources": [], **inspect(data)}
            distinct[digest]["sources"].append(str(path.relative_to(root)))
    print(json.dumps(list(distinct.values()), indent=2))


if __name__ == "__main__":
    main()
