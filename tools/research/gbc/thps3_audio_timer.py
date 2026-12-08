"""Bounded complete THPS3 timer bus: original instructions and separate semantics.

Research only. All restored state, actual mapping, FF8B shadow, NR51 and every
STAT read are explicit. Neither implementation owns a clock, interrupt nesting,
IME scheduling, an APU or cartridge RAM. The source runner stops before RETI.
"""
from __future__ import annotations

import struct

from thps12_audio_instruction_probe import Cpu
from thps3_audio import require, stream_records
from thps3_sequences import ReadMemory

STATE_BYTES = 154
MAX_STAT_READS = 256
MAX_INSTRUCTIONS = 16384
MAX_ORDINAL = (1 << 64) - 1


def validate_inputs(state, mapped_bank, bank_shadow, nr51, stat_reads, ordinal, max_writes):
    require(len(state) == STATE_BYTES, 'Timer requires all 154 restored bytes')
    require(type(mapped_bank) is int and 0 <= mapped_bank < 64, 'Actual mapping leaves verified cartridge')
    require(type(bank_shadow) is int and 0 <= bank_shadow <= 255, 'Bank shadow must be an explicit byte')
    require(type(nr51) is int and 0 <= nr51 <= 255, 'NR51 must be an explicit byte')
    require(2 <= len(stat_reads) <= MAX_STAT_READS, 'Explicit STAT read count leaves 2..256 bound')
    require(all(type(value) is int and 0 <= value <= 255 for value in stat_reads), 'STAT reads must be bytes')
    require(type(ordinal) is int and 0 <= ordinal <= MAX_ORDINAL, 'Invalid global bus ordinal')
    require(type(max_writes) is int and 0 <= max_writes <= 65536, 'Invalid bus write bound')


def find_block(streams, state):
    remaining = struct.unpack_from('<H', state, 0x67)[0]
    pointer = struct.unpack_from('<H', state, 0x6B)[0]
    bank = state[0x6A]
    for stream in streams:
        displacement = pointer - stream['source']['address']
        if (bank == stream['source']['bank'] and 0 <= displacement < stream['source']['bytes']
                and displacement % 16 == 0 and remaining == stream['blocks'] - displacement // 16):
            return dict(streamIndex=stream['index'], blockIndex=displacement // 16,
                        bank=bank, address=pointer, romOffset=stream['source']['romOffset'] + displacement,
                        bytes=16)
    raise ValueError('Active stream does not identify an exact supported block')


def bus_write(ordinal, pc, address, value, mapped_bank, shadow_before, shadow_after):
    kind = 'BankShadow' if address == 0xFF8B else 'RomBankMapper' if address == 0x2150 else 'Apu'
    return dict(ordinal=ordinal, kind=kind, codeBank=0, instructionAddress=pc,
                address=address, value=value, mappedBank=mapped_bank,
                bankShadowBefore=shadow_before, bankShadowAfter=shadow_after)


def terminal(ordinal):
    return dict(codeBank=0, instructionAddress=0x0A0C, opcode=0xD9, kind='RETI',
                afterWriteOrdinal=ordinal, scope='Source return instruction boundary; not executed or timed')


def semantic_timer(rom, streams, state, mapped_bank, bank_shadow, nr51, stat_reads,
                   ordinal=0, max_writes=28):
    """Direct state transform, not an opcode interpreter or native-output patch."""
    validate_inputs(state, mapped_bank, bank_shadow, nr51, stat_reads, ordinal, max_writes)
    state = bytearray(state)
    events, actions, reads = [], [], []
    block = None
    mode = state[114]
    remaining = struct.unpack_from('<H', state, 0x67)[0]
    disposition = 'Disabled' if mode == 0 else 'Exhausted' if remaining == 0 else 'Transfer'

    def emit(pc, address, value):
        nonlocal ordinal, mapped_bank, bank_shadow, nr51
        require(len(events) < max_writes and ordinal < MAX_ORDINAL, 'Timer bus bound exceeded')
        previous_shadow = bank_shadow
        if address == 0xFF8B:
            bank_shadow = value
        elif address == 0x2150:
            mapped_bank = value
        elif address == 0xFF25:
            nr51 = value
        ordinal += 1
        events.append(bus_write(ordinal, pc, address, value, mapped_bank, previous_shadow, bank_shadow))

    if disposition == 'Transfer':
        block = find_block(streams, state)
        require(bank_shadow < 64, 'Active timer restoration shadow leaves verified mapping')
        saved_shadow = bank_shadow
        remaining -= 1
        struct.pack_into('<H', state, 0x67, remaining)
        if remaining == 0:
            state[0x69] = state[0x6E] = 0
            disposition = 'FinalTransfer'
        struct.pack_into('<H', state, 0x6B, (block['address'] + 16) & 65535)
        actions.append(dict(codeBank=0, instructionAddress=0x0998, kind='EI', afterWriteOrdinal=ordinal))
        emit(0x099A, 0xFF8B, block['bank'])
        emit(0x099C, 0x2150, block['bank'])
        emit(0x09A9, 0xFF25, 0xBB)
        emit(0x09AC, 0xFF1A, 0)
        emit(0x09AE, 0xFF1A, 0)
        for index, value in enumerate(rom[block['romOffset']:block['romOffset'] + 16]):
            emit(0x09B0 + index * 3, 0xFF30 + index, value)
        emit(0x09DF, 0xFF1A, 0xFF)
        emit(0x09E2, 0xFF1A, 0x80)
        emit(0x09E6, 0xFF1E, 0x87)
        emit(0x09EA, 0xFF25, 0xFF)
        emit(0x09EE, 0xFF8B, saved_shadow)
        emit(0x09F0, 0x2150, saved_shadow)
        if remaining == 0:
            emit(0x09FC, 0xFF25, nr51 & 0xBB)

    index = 0
    for pc, mask, repeat_zero in ((0x09FF, 3, True), (0x0A05, 2, False)):
        while True:
            require(index < len(stat_reads), 'Explicit STAT observations do not terminate both loops')
            value = stat_reads[index]
            reads.append(dict(index=index, instructionAddress=pc, address=0xFF41, value=value,
                              afterWriteOrdinal=ordinal))
            index += 1
            if ((value & mask) == 0) != repeat_zero:
                break
    require(index == len(stat_reads), 'Unused explicit STAT observation')
    return dict(stateHex=state.hex(), mappedBank=mapped_bank, bankShadow=bank_shadow, nr51=nr51,
                writeOrdinal=ordinal, writes=events, interruptActions=actions, statReads=reads,
                sourceReturn=terminal(ordinal), sourceBlock=block, disposition=disposition)


class TimerCpu(Cpu):
    """Execute the immutable 095E body, with guarded data/bus/read observations."""
    def __init__(self, rom, state, mapped_bank, bank_shadow, nr51, stat_reads,
                 ordinal=0, max_writes=28, registers=None):
        validate_inputs(state, mapped_bank, bank_shadow, nr51, stat_reads, ordinal, max_writes)
        super().__init__(rom)
        self.rom = rom
        self.bank = mapped_bank
        self.mem[0x4000:0x8000] = rom[mapped_bank * 0x4000:(mapped_bank + 1) * 0x4000]
        self.mem[0xC400:0xC46F] = state[:111]
        self.mem[0xC974:0xC99F] = state[111:]
        self.mem[0xFF8B] = bank_shadow
        self.mem[0xFF25] = nr51
        self.mem = ReadMemory(self.mem)
        self.mem.owner = self
        self.observing = self.fetching = False
        self.instruction = 0
        self.ordinal = ordinal
        self.max_writes = max_writes
        self.inputs = list(stat_reads)
        self.input_index = 0
        self.events, self.actions, self.stat_reads, self.data_reads = [], [], [], []
        if registers is not None:
            raw = bytes.fromhex(registers)
            require(len(raw) == 8 and raw[1] & 15 == 0, 'Invalid restored AF/BC/DE/HL')
            self.r = [raw[2], raw[3], raw[4], raw[5], raw[6], raw[7], 0, raw[0]]
            self.f = raw[1]

    def byte(self):
        self.fetching = True
        try:
            return super().byte()
        finally:
            self.fetching = False

    def observe_read(self, address, value):
        if not self.observing or self.fetching or 0xC700 <= address <= 0xC7FF:
            return
        require(0x4000 <= address < 0x8000 or 0xC400 <= address < 0xC46F
                or address in (0xC977, 0xFF8B, 0xFF25, 0xFF41), 'Unowned timer data read')
        self.data_reads.append(dict(instructionAddress=self.instruction, address=address, value=value))
        if address == 0xFF41:
            self.stat_reads.append(dict(index=len(self.stat_reads), instructionAddress=self.instruction,
                                        address=address, value=value, afterWriteOrdinal=self.ordinal))

    def step(self):
        require(self.executed < MAX_INSTRUCTIONS and 0x095E <= self.pc < 0x0A0C,
                'Timer left its instruction boundary or budget')
        self.instruction = self.pc
        if self.pc in (0x09FF, 0x0A05):
            require(self.input_index < len(self.inputs), 'Source requested an unsupplied STAT read')
            self.mem[0xFF41] = self.inputs[self.input_index]
            self.input_index += 1
        if self.pc == 0x0998:
            self.actions.append(dict(codeBank=0, instructionAddress=self.pc, kind='EI',
                                     afterWriteOrdinal=self.ordinal))
        self.observing = True
        try:
            super().step()
        finally:
            self.observing = False

    def write_mem(self, address, value):
        value &= 255
        if 0xC700 <= address <= 0xC7FF or 0xC467 <= address < 0xC46F:
            super().write_mem(address, value)
            return
        require(address in (0xFF8B, 0x2150, 0xFF25, 0xFF1A, 0xFF1E) or 0xFF30 <= address <= 0xFF3F,
                'Unowned original timer bus write')
        require(len(self.events) < self.max_writes and self.ordinal < MAX_ORDINAL, 'Original timer bus bound exceeded')
        shadow_before = bytearray.__getitem__(self.mem, 0xFF8B)
        if address == 0x2150:
            require(value < 64, 'Source mapper write leaves verified cartridge')
            self.bank = value
            self.mem[0x4000:0x8000] = self.rom[value * 0x4000:(value + 1) * 0x4000]
        else:
            super().write_mem(address, value)
        self.ordinal += 1
        self.events.append(bus_write(self.ordinal, self.instruction, address, value, self.bank,
                                     shadow_before, bytearray.__getitem__(self.mem, 0xFF8B)))

    def run(self):
        self.pc = 0x095E
        initial_sp = self.sp
        while self.pc != 0x0A0C or self.sp != initial_sp:
            self.step()
        require(self.input_index == len(self.inputs), 'Original timer left unused STAT observations')
        return dict(stateHex=bytes(self.mem[0xC400:0xC46F] + self.mem[0xC974:0xC99F]).hex(),
                    mappedBank=self.bank, bankShadow=self.mem[0xFF8B], nr51=self.mem[0xFF25],
                    writeOrdinal=self.ordinal, writes=self.events, interruptActions=self.actions,
                    statReads=self.stat_reads, sourceReturn=terminal(self.ordinal))
