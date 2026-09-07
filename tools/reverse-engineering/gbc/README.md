# Game Boy / Game Boy Color disassembly

`gbc_disasm.py` provides a Python 3 standard-library-only Sharp SM83 / LR35902
disassembler. It decodes all base and CB-prefixed instructions, including the
eleven invalid base opcodes, two-byte STOP, signed relative branches, and Game
Boy-specific LDH / SWAP instructions. It does not execute original game code.

Every row retains physical ROM offset, bank number, CPU address, and raw bytes.
The default address view maps physical bank zero at `0000..3FFF` and every other
bank at `4000..7FFF`. `--bank 0 --address 0x4000` explicitly selects the MBC5
switchable bank-zero view. The tool does not emulate banking or infer which
switchable bank a fixed-bank call selects. An instruction crossing a physical
16 KiB bank boundary is rejected because its trailing bytes require an explicit
CPU memory mapping. Linear output can contain data decoded as instructions; only
a source/traced boundary establishes that a row is code.

Inputs may be a loose `.gb`/`.gbc` cartridge or a ZIP containing exactly one such
member. Original inputs are only read. Reports and captures belong under
`TestOutput/`, following the repository tools policy.

```powershell
python tools/reverse-engineering/gbc/gbc_disasm.py path/to/game.gbc --header
python tools/reverse-engineering/gbc/gbc_disasm.py path/to/game.gbc --offset 0x100 --count 2
python tools/reverse-engineering/gbc/gbc_disasm.py path/to/game.gbc --bank 0x3d --address 0x4000 --count 80
python tools/reverse-engineering/gbc/gbc_disasm.py path/to/game.gbc --find-u16 0x485a
```

`--json` emits instruction records. `--find-u16` is explicitly an unaligned byte
pattern census, not proof of pointers or instruction consumers.

The importable API is `load(path)`, `header(rom)`, `decode(rom, physical_offset,
address=None)`, `cpu_address(offset)`, and `rom_offset(bank, cpu_address)`.
`Instruction` also exposes direct branch targets, flow class, conditional state,
and direct memory access targets for analysis scripts. Indirect addresses remain
unresolved.

## Verification

The decoder implements the encoding groups independently of the reference table.
`validate_gbc_disasm.py` compares all 511 concrete base/CB instructions against
gbdev's table, covering 7,665 mnemonic, operand, instruction length and raw-byte
cases over five immediate values and three ROM locations. It also checks
truncation, bank crossings, signed branch wrapping, switchable bank zero, and
direct I/O writes.

Acquire the reference in the ignored output directory, then run:

```powershell
New-Item -ItemType Directory -Force TestOutput/gbc-thps3/references
Invoke-WebRequest https://raw.githubusercontent.com/gbdev/gb-opcodes/master/Opcodes.json -OutFile TestOutput/gbc-thps3/references/Opcodes.json
python tools/reverse-engineering/gbc/validate_gbc_disasm.py TestOutput/gbc-thps3/references/Opcodes.json --output TestOutput/gbc-thps3/disassembler-validation.json
```

The verified 2026-09-06 reference SHA-256 is
`e7e3cd657d8e87b44570474eb3a6ed735501c9a00520f3d6937881203c823bc5`.
The validator records the supplied reference's digest so later upstream changes
remain visible.

Primary references:

- [Pan Docs instruction encoding groups](https://github.com/gbdev/pandocs/blob/master/src/CPU_Instruction_Set.md)
- [gbdev SM83 opcode table](https://github.com/gbdev/gb-opcodes/blob/master/Opcodes.json)
- [Pan Docs MBC5 mapping](https://github.com/gbdev/pandocs/blob/master/src/MBC5.md)
- [BizHawk's GB disassembler wrapper](https://github.com/TASEmulators/BizHawk/blob/master/src/BizHawk.Emulation.Cores/Consoles/Nintendo/Gameboy/GBDisassembler.cs), which delegates to its LR35902 component; it is not a Z80 decoder.

`tools/research/gbc/thps3_static_census.py` is the separate, still-open THPS3
investigation. It retains source excerpts, initial direct-flow traversal,
unresolved branches, direct memory writes, source-linked loader/audio tables,
and explicitly unproven string-address occurrences under `TestOutput/gbc-thps3`.
