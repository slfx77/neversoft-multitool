"""Explicit THPS2 OAM safety boundaries, distinct from native-valid calls."""
from __future__ import annotations

import json

from thps2_oam import (ROOT, ROM, ROM_SHA256, GOLDEN, Assembler, contract,
                       execute, obj, seed_memory, sha)


def main():
    rom = ROM.read_bytes()
    assert sha(rom) == ROM_SHA256
    tables = json.loads(GOLDEN.read_bytes())['pieceCensus']['tables']
    rows = []
    for name, enable, cursor, capacity, entry in (
        ('disabled-preserves-caller-cursor', 0, 0x1234, 40, 0x4000),
        ('disabled-groups-caller-cursor-overflows-shadow', 1, 0xDE04, 40, 0x4000),
        ('disabled-groups-caller-cursor-writes-fixed-wram', 1, 0xC500, 40, 0x4000),
        ('zero-capacity-helper-underflows-counter', 1, 0xDE00, 0, 0x40A6)):
        memory = seed_memory(rom)
        memory[0xC025:0xC028] = bytes((enable, 0, 0))
        memory[0xC800:0xC827] = obj()
        memory[0xFFFA] = capacity
        before = bytes(memory)
        native = execute(rom, before, entry=entry, cursor=cursor)
        error = None
        try:
            model = Assembler(rom, before, tables).run(entry=entry, cursor=cursor)
        except ValueError as failure:
            error = str(failure)
        if enable == 0:
            assert error is None and native.trace == [] and native.pair(1) == cursor
            assert contract(native.mem) == contract(model.memory) == contract(before)
        else:
            assert error is not None
        assert bytes(memory) == before
        rows.append(dict(name=name, entry=entry, initialCursor=cursor, initialCapacity=capacity,
                         instructions=native.executed, originalOrderedWrites=native.trace,
                         originalFinalDe=native.pair(1), originalFinalRemaining=native.mem[0xFFFA],
                         sourceBoundRejection=error, inputUnchanged=True))

    memory = seed_memory(rom)
    memory[0xC800:0xC827] = obj()
    memory[0xFFFA] = 40
    before = bytes(memory)
    native = execute(rom, before, entry=0x40A6)
    for max_pieces, max_writes in ((len(native.pieces), len(native.trace)),
                                  (len(native.pieces) - 1, len(native.trace)),
                                  (len(native.pieces), len(native.trace) - 1)):
        error = None
        try:
            model = Assembler(rom, before, tables, max_pieces=max_pieces,
                              max_writes=max_writes).run(entry=0x40A6)
        except ValueError as failure:
            error = str(failure)
        exact = max_pieces == len(native.pieces) and max_writes == len(native.trace)
        assert (error is None) == exact
        if exact:
            assert native.trace == model.trace and contract(native.mem) == contract(model.memory)
        assert bytes(memory) == before
        rows.append(dict(name=f'explicit-budgets-{max_pieces}-{max_writes}',
                         maximumPieces=max_pieces, maximumWrites=max_writes,
                         sourceBoundRejection=error, inputUnchanged=True))
    output = ROOT / 'TestOutput/gbc-thps2-oam/boundaries.json'
    result = dict(schemaVersion=1, romSha256=ROM_SHA256, cases=rows,
                  policy='Safe API rejects writes outside its explicit OAM shadow and zero-capacity direct helpers; these restrictions are not claimed to be native guards',
                  originalInstructions=sum(row.get('instructions', 0) for row in rows) + native.executed)
    output.write_text(json.dumps(result, indent=2) + '\n', encoding='utf-8')
    print(json.dumps(dict(passed=True, cases=len(rows), originalInstructions=result['originalInstructions'],
                         report=str(output))), flush=True)


if __name__ == '__main__':
    main()
