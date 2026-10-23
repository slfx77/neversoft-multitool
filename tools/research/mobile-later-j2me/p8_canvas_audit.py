"""Read-only class-file audit for the accepted P8 five-level packages; no Java execution."""
import collections
import json
import pathlib
import struct
import zipfile
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


class Cursor:
    def __init__(self, data): self.data, self.position = data, 0
    def take(self, size):
        value = self.data[self.position:self.position + size]
        assert len(value) == size
        self.position += size
        return value
    def u1(self): return self.take(1)[0]
    def u2(self): return int.from_bytes(self.take(2), 'big')
    def u4(self): return int.from_bytes(self.take(4), 'big')


def class_file(data, include_pool=False):
    reader = Cursor(data)
    assert reader.u4() == 0xcafebabe
    reader.take(4)
    pool = [None] * reader.u2()
    index = 1
    while index < len(pool):
        tag = reader.u1()
        if tag == 1: item = reader.take(reader.u2()).decode('utf-8', errors='replace')
        elif tag in (3, 4): item = reader.u4()
        elif tag in (5, 6): item = reader.take(8)
        elif tag in (7, 8, 16): item = reader.u2()
        elif tag in (9, 10, 11, 12, 18): item = (reader.u2(), reader.u2())
        elif tag == 15: item = (reader.u1(), reader.u2())
        else: raise ValueError(tag)
        pool[index] = (tag, item)
        index += 2 if tag in (5, 6) else 1
    def text(index): return pool[index][1]
    def reference(index):
        owner, signature = pool[index][1]
        name, descriptor = pool[signature][1]
        return text(pool[owner][1]), text(name), text(descriptor)
    def attributes():
        result = {}
        for _ in range(reader.u2()):
            name = text(reader.u2()); result[name] = reader.take(reader.u4())
        return result
    reader.take(6)
    reader.take(reader.u2() * 2)
    for _ in range(reader.u2()): reader.take(6); attributes()
    methods = []
    for _ in range(reader.u2()):
        reader.take(2)
        name, descriptor = text(reader.u2()), text(reader.u2())
        values = attributes()
        if 'Code' in values:
            code = Cursor(values['Code']); code.take(4)
            methods.append((name, descriptor, instructions(code.take(code.u4()), pool, reference)))
    return (methods, pool) if include_pool else methods


def instructions(code, pool, reference):
    result, position = [], 0
    while position < len(code):
        opcode, start = code[position], position
        if opcode <= 15 or 26 <= opcode <= 53 or 59 <= opcode <= 131 or 133 <= opcode <= 152 or 172 <= opcode <= 177 or opcode in (190, 191, 194, 195): size = 1
        elif opcode in (16, 18, 169, 188) or 21 <= opcode <= 25 or 54 <= opcode <= 58: size = 2
        elif opcode in (17, 19, 20, 132, 187, 189, 192, 193, 198, 199) or 153 <= opcode <= 168 or 178 <= opcode <= 184: size = 3
        elif opcode in (185, 186, 200, 201): size = 5
        elif opcode == 197: size = 4
        elif opcode == 196: size = 6 if code[position + 1] == 132 else 4
        elif opcode in (170, 171):
            aligned = (position + 4) & ~3
            if opcode == 170:
                low, high = struct.unpack_from('>ii', code, aligned + 4)
                size = aligned - position + 12 + (high - low + 1) * 4
            else: size = aligned - position + 8 + struct.unpack_from('>i', code, aligned + 4)[0] * 8
        else: raise ValueError(opcode)
        literal = opcode - 3 if 2 <= opcode <= 8 else None
        if opcode == 16: literal = struct.unpack_from('b', code, position + 1)[0]
        elif opcode == 17: literal = struct.unpack_from('>h', code, position + 1)[0]
        elif opcode in (18, 19):
            index = code[position + 1] if opcode == 18 else int.from_bytes(code[position + 1:position + 3], 'big')
            if pool[index][0] == 3: literal = pool[index][1]
        ref = reference(int.from_bytes(code[position + 1:position + 3], 'big')) if 178 <= opcode <= 185 else None
        target = start + struct.unpack_from('>h', code, position + 1)[0] if 153 <= opcode <= 168 or opcode in (198, 199) else (
            start + struct.unpack_from('>i', code, position + 1)[0] if opcode in (200, 201) else None)
        result.append(dict(op=opcode, literal=literal, ref=ref, offset=start,
                           operandHex=code[position + 1:position + size].hex(), branchTarget=target))
        position += size
    assert position == len(code)
    return result


def main():
    census = json.loads(pathlib.Path('output/mobile-p8-scene-census.json').read_text())
    results = []
    for variant in census['variants']:
        with zipfile.ZipFile(mobile_package(variant['package'])) as jar:
            classes = {name: class_file(jar.read(name)) for name in jar.namelist() if name.endswith('.class')}
        renderers = [method for method in classes['a.class'] if method[1] == '(Ljavax/microedition/lcdui/Graphics;IIII)V']
        assert len(renderers) == 1
        renderer_name, descriptor, code = renderers[0]
        fills = [index for index, instruction in enumerate(code) if instruction['ref'] == ('javax/microedition/lcdui/Graphics', 'fillRect', '(IIII)V')]
        first, second = fills[:2]
        width = code[first - 5]['literal']; height = code[second - 3]['literal']
        inset = code[first - 2]['ref']
        assert width == code[second - 4]['literal'] and inset[2] == 'I'
        writes = []
        for name, methods in classes.items():
            for method, _, instructions in methods:
                for index, item in enumerate(instructions):
                    if item['op'] == 181 and item['ref'] == inset:
                        writes.append((name, method, instructions[index - 1]['literal']))
        assert len(writes) == 1 and writes[0][2] == 0, (variant['package'], writes)
        projections = [code[i - 8]['literal'] for i in range(8, first) if code[i]['op'] == 108
                       and [item['op'] for item in code[i - 7:i]] == [42, 180, 4, 53, 104, 16, 122]]
        assert len(projections) == 1, (variant['package'], width, projections)
        zero_divisions = sum(code[i]['op'] == 108 and code[i - 1]['literal'] == 0 and code[i - 2]['literal'] == 0 for i in range(2, len(code)))
        assert zero_divisions == 1
        def int_load(item): return item['op'] == 21 or 26 <= item['op'] <= 29
        centers = []
        for i in range(len(code) - 9):
            p = code[i:i + 9]
            if p[0]['literal'] is not None and int_load(p[1]) and p[2]['literal'] == 8 and p[3]['op'] == 120 and int_load(p[4]) and p[5]['op'] == 108 and p[6]['op'] == 96 and int_load(p[7]) and p[8]['op'] == 100:
                centers.append(p[0]['literal'])
        assert set(centers) == {width // 2, height // 2}, (variant['package'], width, height, centers)
        results.append(dict(package=variant['package'], width=width, height=height, projection=projections[0], projectionCenters=sorted(set(centers)), insetField=inset, insetWrites=writes, alternateZeroDivisions=zero_divisions))
    print(json.dumps(dict(packages=len(results), viewportCounts=dict(collections.Counter(f"{item['width']}x{item['height']}" for item in results)), variants=results), indent=2))


if __name__ == '__main__': main()
