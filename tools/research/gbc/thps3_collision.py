#!/usr/bin/env python3
"""Bounded THPS3 collision source transcription and natural-call verification.

This is research, not a full collision simulator. It models only the fixed raw
query347E and bank2 class6695, column66C3 and vertical6619 consumer route.
Native traces are read-only exact-address captures from the isolated launcher.
"""
import argparse
import csv
import json
from pathlib import Path

from thps3_levels import SHA, compressed, digest, gb, u16
from thps3_static_census import excerpt


def guard(value, message):
    if not value:
        raise ValueError(message)


class Collision:
    def __init__(self, rom):
        guard(digest(rom) == SHA, 'Unverified cartridge')
        self.rom = rom
        self.initial_maps = {}

    def query(self, wram, x, y):
        """000:347E: preserve caller coordinates; clamp only the dictionary lookup."""
        x, y = x & 65535, y & 65535
        cx = 0 if x & 32768 else min(x, u16(wram, 0x9ce))
        cy = 0 if y & 32768 else min(y, u16(wram, 0x9d0))
        width = u16(wram, 0x9ab)
        cell = (cy >> 4) * width + (cx >> 4)
        guard(cell < 8192, 'Live grid index outside the two source-backed banks')
        bank = 6 + (cell >> 12)
        map_offset = bank * 4096 + (cell & 4095)
        selector = wram[0x9b3]
        guard(selector < 9, 'Unknown level selector')
        field = 0x3610 + selector * 40 + 36
        guard(wram[0x9b0:0x9b3] == self.rom[field:field + 3], 'Live dictionary differs from the authored descriptor')
        if selector not in self.initial_maps:
            self.initial_maps[selector] = b''.join(compressed(self.rom, 0x3610 + selector * 40 + offset)[1]
                                                   for offset in (27, 30))
        index = wram[map_offset]
        quadrant = ((cx >> 3) & 1) | (((cy >> 3) & 1) << 1)
        source_bank, base = wram[0x9b0], u16(wram, 0x9b1)
        address = base + index * 8 + quadrant * 2
        guard(base % 8 == 0 and 0x4000 <= address < 0x7fff, 'Unbounded collision dictionary word')
        offset = gb.rom_offset(source_bank, address)
        shape, plane = self.rom[offset:offset + 2]
        return dict(inputX=x, inputY=y, clampedX=cx, clampedY=cy, cellIndex=cell,
                    wramBank=bank, wramOffset=map_offset, metatileIndex=index, quadrant=quadrant,
                    sourceBank=source_bank, sourceAddress=address, sourceOffset=offset,
                    shape=shape, plane=plane, word=shape | (plane << 8),
                    matchesInitialMap=index == self.initial_maps[selector][cell])

    @staticmethod
    def classify(shape, cell_plane, active, state):
        """002:6698..66C2. Flags are sticky until6619 clears them, not per query."""
        if cell_plane != active & 3:
            return 0
        if shape >= 0x3c:
            state['D7CD'] = (shape - 0x3b) & 255
            return 0
        if shape >= 0x36:
            state['D7D1'] = shape
            return 1
        if shape == 8:
            state['D7CC'] = 1
            return 1
        return shape

    def column(self, shape, x, y):
        """002:66C3 returns first occupied row, or advances eight rows on a miss."""
        guard(0 <= shape < 62, 'Shape outside source diagnostic mask extent')
        bit = 128 >> (x & 7)
        offset = 0x3ab4 + shape * 16
        for row in range(8):
            occupied = (self.rom[offset + row * 2] | self.rom[offset + row * 2 + 1]) & bit
            if occupied:
                return dict(hit=True, row=row, A=occupied, B=8 - row, C=bit, DE=(y + row) & 65535,
                            HL=offset + (row + 1) * 2, F=0x20)
        # Final DEC B makes Z/N set; previous AND already cleared carry.
        return dict(hit=False, row=8, A=0, B=0, C=bit, DE=(y + 8) & 65535, HL=offset + 16, F=0xc0)

    def vertical(self, wram, x, y, plane, limit=512):
        """002:6619..6694. Bound source-assumed searches; do not invent a floor."""
        x, y = (x - 64) & 65535, ((y - 64) & 65535) & 65528
        state = {'D7CC': 0, 'D7CD': 0, 'D7CE': 0, 'D7D1': 0}
        queries, columns = [], []
        def query():
            guard(len(queries) + len(columns) < limit, 'Native vertical search exceeded research bound')
            raw = self.query(wram, x, y)
            value = self.classify(raw['shape'], raw['plane'], plane, state)
            queries.append(dict(**raw, resultClass=value))
            return value
        def result(value, normal):
            output_y = (y + 64) & 65535 if normal else y
            return dict(A=value, BC=x, DE=output_y, HL=output_y if normal else queries[-1]['word'],
                        D7D0=plane, flags=state, restoredWorldYOffset=normal, queries=queries, columns=columns)
        value = query()
        state['D7CE'] = state['D7CD']  # only the initial query's marker is latched
        if value == 1:
            while value == 1:
                y = (y - 8) & 65535
                value = query()
            if value == 0:
                y, value = (y + 8) & 65535, 1
        elif value == 0:
            while value == 0:
                y = (y + 8) & 65535
                value = query()
        if value >= 0x10:
            return result(value, False)  # 6675 returns before restoring the +64
        while True:
            if value in (1, 9):
                return result(value, True)
            guard(len(queries) + len(columns) < limit, 'Native mask loop exceeded research bound')
            column = self.column(value, x, y)
            columns.append(dict(shape=value, inputY=y, **column))
            y = column['DE']
            if column['hit']:
                return result(value, True)
            value = query()
            # 668C jumps to6676, bypassing the earlier >=10 fast return. Retain
            # this asymmetry: the next class may enter the mask branch directly.


def captures(folder, address, allow_other_banks=False):
    run = json.loads((folder / 'run.json').read_text())
    guard(run['status'] == 'exited' and run['exitCode'] == 0 and run['probeCompleted']
          and run['originalsUnchanged'] and run['originalHashes'][run['originalRom']] == SHA,
          'Capture did not finish with the verified original intact')
    guard(run.get('intervention') is None, 'These observations must be natural calls without selector/register intervention')
    with (folder / 'trace.tsv').open() as file:
        rows = list(csv.DictReader(file, delimiter='\t'))
    guard(0 < len(rows) <= 16, 'Expected one to sixteen exact captured calls')
    result = []
    for row in rows:
        guard(int(row['PC'], 16) == int(row['registered_address'], 16) == address, 'Unexpected exact-address capture')
        if allow_other_banks and int(row['bus_FF8B'], 16) != 2:
            continue
        guard(int(row['bus_FF8B'], 16) == 2, 'Captured execution is outside the source-proven bank2 routine')
        stem = folder / f"watch_{int(row['hit']):06d}_frame_{int(row['frame']):06d}"
        wram = Path(str(stem) + '_wram.bin').read_bytes()
        guard(len(wram) == 32768, 'Truncated WRAM capture')
        regs = {name: int(row[name], 16) for name in ['A', 'B', 'C', 'D', 'E', 'F', 'H', 'L', 'SP']}
        regs.update(BC=(regs['B'] << 8) | regs['C'], DE=(regs['D'] << 8) | regs['E'], HL=(regs['H'] << 8) | regs['L'])
        result.append((row, regs, wram, stem))
    return result


def verify(model, query_folder, entry_folder, return_folder, solver_folder):
    queries, columns, solvers = [], [], []
    excluded_solver_hits = []
    if query_folder:
        for row, regs, wram, stem in captures(query_folder, 0x6698):
            expected = model.query(wram, regs['BC'], regs['DE'])
            guard(expected['word'] == regs['HL'], f'Native raw word mismatch at {stem}')
            queries.append(dict(frame=int(row['frame']), capture=str(stem), **expected))
    if entry_folder or return_folder:
        guard(entry_folder and return_folder, 'Both mask entry and return captures are required')
        entries, returns = captures(entry_folder, 0x66c3), captures(return_folder, 0x6684)
        guard(len(entries) == len(returns), 'Mask entry/return count mismatch')
        for entry, returned in zip(entries, returns, strict=True):
            erow, before, ewram, estem = entry
            rrow, after, rwram, rstem = returned
            guard(erow['frame'] == rrow['frame'] and before['SP'] + 2 == after['SP'], 'Mask calls are not paired')
            guard(ewram[0x179c:0x17a8] == rwram[0x179c:0x17a8], 'Mask run inputs diverged')
            expected = model.column(before['A'], before['BC'], before['DE'])
            for field in ['A', 'B', 'C', 'DE', 'HL', 'F']:
                guard(expected[field] == after[field], f'Mask native return mismatch {field} at {rstem}')
            columns.append(dict(frame=int(erow['frame']), shape=before['A'], x=before['BC'], y=before['DE'],
                                entryCapture=str(estem), returnCapture=str(rstem), expected=expected,
                                coreCycleDifference=int(rrow['core_cycles']) - int(erow['core_cycles'])))
    if solver_folder:
        # Caller002:4118..412B supplies these still-unchanged entity position/plane
        # fields. 6619 only reads them; the consumer has not run yet at412E.
        with (solver_folder / 'trace.tsv').open() as file:
            excluded_solver_hits = [dict(hit=int(row['hit']), frame=int(row['frame']), bank=int(row['bus_FF8B'], 16))
                                    for row in csv.DictReader(file, delimiter='\t') if int(row['bus_FF8B'], 16) != 2]
        for row, regs, wram, stem in captures(solver_folder, 0x412e, allow_other_banks=True):
            x, y, plane = u16(wram, 0x179d), u16(wram, 0x17a0), wram[0x17a6]
            expected = model.vertical(wram, x, y, plane)
            for field in ['A', 'BC', 'DE', 'HL']:
                guard(expected[field] == regs[field], f'Vertical native return mismatch {field} at {stem}')
            for field, value in expected['flags'].items():
                guard(value == wram[int(field, 16) - 0xc000], f'Vertical flag mismatch {field} at {stem}')
            guard(expected['D7D0'] == wram[0x17d0], 'Plane latch mismatch')
            solvers.append(dict(frame=int(row['frame']), capture=str(stem), inputX=x, inputY=y, inputPlane=plane,
                                expected=expected))
    return dict(passed=True, rawQueriesVerified=len(queries), maskCallsVerified=len(columns),
                verticalCallsVerified=len(solvers), observedMaskClasses=sorted({row['shape'] for row in columns}),
                observedRawPlanes=sorted({row['plane'] for row in queries}),
                solverOtherBankHitsExcluded=excluded_solver_hits,
                scope='Only the observed natural calls; unobserved plane/class branches remain source-derived',
                queries=queries, columns=columns, vertical=solvers)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('rom', type=Path)
    parser.add_argument('--output', type=Path, default=Path('TestOutput/gbc-thps3/collision'))
    parser.add_argument('--query-capture', type=Path)
    parser.add_argument('--mask-entry-capture', type=Path)
    parser.add_argument('--mask-return-capture', type=Path)
    parser.add_argument('--solver-return-capture', type=Path)
    args = parser.parse_args()
    rom, _ = gb.load(args.rom)
    model = Collision(rom)
    args.output.mkdir(parents=True, exist_ok=True)
    masks = []
    for shape in range(62):
        offset = 0x3ab4 + shape * 16
        raw = rom[offset:offset + 16]
        rows = bytes(raw[row * 2] | raw[row * 2 + 1] for row in range(8))
        masks.append(dict(shape=shape, sourceBank=0, sourceAddress=offset, sourceOffset=offset,
                          bytes=16, rawSha256=digest(raw), occupancyRowsHex=rows.hex(),
                          firstRowsByColumn=[model.column(shape, x, 0)['row'] for x in range(8)]))
    # The early >=10 class return is consumed by584A, which reconstructs a
    # larger shape's anchor from a local8-pixel segment index. These are exact
    # raw span/orientation families; no unverified arc equation is substituted.
    families = [dict(firstClass=first, endExclusive=end, span=span, orientation=orientation)
                for first, end, span, orientation in [(0x10, 0x19, 72, 0), (0x19, 0x22, 72, 1),
                    (0x22, 0x28, 48, 0), (0x28, 0x2e, 48, 1), (0x2e, 0x32, 32, 0), (0x32, 0x36, 32, 1)]]
    report = dict(sourceSha256=SHA, masks=masks, sourceClassSpanFamilies=families,
                  validation=verify(model, args.query_capture, args.mask_entry_capture,
                                    args.mask_return_capture, args.solver_return_capture))
    (args.output / 'collision.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
    (args.output / 'masks-2bpp.bin').write_bytes(rom[0x3ab4:0x3ab4 + 992])
    for name, a, b in [('raw-query', 0x347e, 0x34da), ('classify', 0xa695, 0xa6c3),
                       ('column-test', 0xa6c3, 0xa6e8), ('vertical-search', 0xa619, 0xa695),
                       ('observed-caller', 0x8118, 0x816e), ('class-span-anchor', 0x984a, 0x98d8)]:
        (args.output / f'{name}.txt').write_text(excerpt(rom, a, b), encoding='utf-8')
    print(json.dumps({key: value for key, value in report['validation'].items() if key not in ['queries', 'columns', 'vertical']}))


if __name__ == '__main__':
    main()
