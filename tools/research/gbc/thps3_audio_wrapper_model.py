"""Separately expressed fixed-bank audio wrapper, without SM83 or an event clock.

Every operation carries all 111 driver and 43 wrapper bytes. Driver operations
use the separately checked bank 3D/3F arithmetic models. Hardware and mapper
outputs retain their literal source order; timer execution is never inserted.
"""
from __future__ import annotations

from thps3_audio import SHA, require, sha
from thps3_sequence_model import Model as Driver3F
from thps3_sequence_3d_model import Model as Driver3D


class Model:
    def __init__(self, rom, state, bank, hardware):
        require(len(rom) == 1048576 and sha(rom) == SHA, 'Unverified cartridge')
        require(len(state) == 154, 'All 154 native bytes are required')
        require(0 <= bank < 64, 'Unowned initial mapping')
        require(len(hardware) == 3 and all(0 <= value <= 255 for value in hardware),
                'Current NR51, IE and IF bytes are required')
        self.rom = rom
        self.s = bytearray(state)
        self.bank = bank
        self.hardware = list(hardware)
        self.writes = []
        self.driver_calls = []
        self.actions = []
        self.requests = []

    def get(self, address):
        return self.s[111 + address - 0xC974]

    def put(self, address, value):
        require(0xC974 <= address <= 0xC99E, 'Wrapper write left owned state')
        self.s[111 + address - 0xC974] = value & 255

    def emit(self, pc, address, value):
        value &= 255
        self.writes.append((pc, address, value))
        if address in (0xFF25, 0xFFFF, 0xFF0F):
            self.hardware[(0xFF25, 0xFFFF, 0xFF0F).index(address)] = value
        if address == 0x2150:
            self.bank = value

    def driver(self, entry, selector=0):
        require(self.bank in (0x3D, 0x3F), 'Driver call requires a mapped driver')
        before = bytes(self.s[:111])
        self.driver_calls.append(dict(bank=self.bank, entry=entry,
                                      selector=selector, beforeHex=before.hex()))
        driver = (Driver3D(self.rom, before, *self.hardware[:2]) if self.bank == 0x3D
                  else Driver3F(self.rom, before))
        require(entry in (0x4000, 0x4003, 0x4006) or
                (entry == 0x4009 and self.bank == 0x3D), 'Unowned driver operation')
        if entry == 0x4000:
            driver.primary(selector)
        elif entry == 0x4003:
            driver.secondary(selector)
        elif entry == 0x4006:
            driver.update()
        else:
            driver.timer_initialize()
        if self.bank == 0x3D:
            for action in driver.actions:
                self.actions.append(dict(action, afterWrites=len(self.writes) + action['afterWrites']))
        self.s[:111] = driver.s
        for event in driver.writes:
            self.emit(*event)

    def reset_queue(self):
        self.put(0xC97D, 0x7F)
        self.put(0xC97E, 0xC9)
        self.put(0xC97C, 0)

    def append(self, command, value):
        require(0 <= command <= 255 and 0 <= value <= 255, 'Byte queue inputs required')
        count = self.get(0xC97C)
        # The source returns on equality before reading the append pointer.
        require(count <= 16, 'Malformed queue count is outside owned operations')
        if count == 16:
            self.requests.append(dict(command=command, value=value, accepted=False))
            return False
        pointer = self.get(0xC97D) | self.get(0xC97E) << 8
        require(pointer == 0xC97F + 2 * count, 'Malformed queue append pointer')
        self.put(0xC97B, 0)
        self.put(0xC97C, count + 1)
        self.put(pointer, value)
        self.put(pointer + 1, command)
        pointer += 2
        self.put(0xC97D, pointer)
        self.put(0xC97E, pointer >> 8)
        self.put(0xC97B, 1)
        self.requests.append(dict(command=command, value=value, accepted=True))
        return True

    def select(self, selector):
        require(0 <= selector < 43, 'Only the 43 source selector records are owned')
        if selector == self.get(0xC976):
            return 'same'
        flags, value = self.rom[0x2140 + selector * 2:0x2142 + selector * 2]
        if self.get(0xC974 if flags & 1 else 0xC975) == 0:
            return 'disabled'
        if not flags & 1:
            self.put(0xC976, selector)
        return 'queued' if self.append((flags & 128) | ((flags >> 1) & 1), value) else 'full'

    def enqueue_control(self, command):
        require(command in (2, 3, 4), 'Unknown queue control')
        accepted = self.append(command, 0)
        if command == 2:
            self.put(0xC976, 255)
        return accepted

    def map_driver(self, initialize=False):
        bank = 0x3D if self.get(0xC977) else 0x3F
        self.emit(0x21AB if initialize else 0x229F, 0xFF8B, bank)
        self.emit(0x21AD if initialize else 0x22A1, 0x2150, bank)

    def disable_timer(self):
        self.emit(0x22A9, 0xFFFF, self.hardware[1] & 0xFB)
        self.emit(0x22AF, 0xFF0F, self.hardware[2] & 0xFB)

    def switch(self, command):
        if (self.get(0xC977) ^ command) & 128 == 0:
            return False
        self.driver(0x4000, 0)
        self.driver(0x4006)
        if self.get(0xC977):
            self.disable_timer()
        self.put(0xC977, command & 128)
        self.map_driver()
        if self.get(0xC977):
            self.driver(0x4009)
        self.driver(0x4000, 0)
        return True

    def dispatch(self, command, value):
        kind = command & 127
        require(0 <= kind <= 4, 'Unowned queue dispatch')
        if kind in (0, 1):
            self.switch(command)
            self.driver(0x4000 if kind == 0 else 0x4003, value)
            self.put(0xC978, 0)
        elif kind == 2:
            if self.get(0xC978) == 0:
                self.driver(0x4000, 0)
                self.put(0xC978, 0)
        elif kind == 3:
            if self.get(0xC977):
                self.driver(0x4000, 0)
            else:
                self.put(0xC978, 1)
                for event in ((0x231A, 0xFF24, 0), (0x231C, 0xFF1C, 0),
                              (0x2320, 0xFF12, 16), (0x2322, 0xFF17, 16),
                              (0x2326, 0xFF14, 128), (0x2328, 0xFF19, 128)):
                    self.emit(*event)
        elif self.get(0xC977) == 0:
            self.put(0xC978, 0)
            self.emit(0x2338, 0xFF24, 255)

    def drain(self):
        self.map_driver()
        count = self.get(0xC97C)
        if self.get(0xC97B) and count:
            require(count <= 16, 'Malformed queue count is outside owned operations')
            for index in range(count):
                pointer = 0xC97F + 2 * index
                self.dispatch(self.get(pointer + 1), self.get(pointer))
            self.reset_queue()
        if self.get(0xC978) == 0:
            self.driver(0x4006)

    def initialize(self):
        self.put(0xC97B, 0)
        self.put(0xC978, 0)
        self.put(0xC976, 255)
        self.reset_queue()
        self.put(0xC977, 128)
        self.map_driver(initialize=True)
        self.driver(0x4009)
        self.driver(0x4000, 0)

    def run(self, entry, registers=None):
        registers = registers or [0] * 8
        if entry == 0x2196:
            return self.initialize()
        if entry == 0x21B8:
            return self.reset_queue()
        if entry == 0x21C6:
            return self.append(registers[0], registers[1])
        if entry == 0x21EA:
            return self.select(registers[7])
        if entry in (0x2227, 0x223B, 0x224A):
            return self.enqueue_control({0x2227: 2, 0x223B: 3, 0x224A: 4}[entry])
        if entry == 0x2259:
            return self.drain()
        if entry == 0x2294:
            return self.map_driver()
        if entry == 0x22A5:
            return self.disable_timer()
        if entry == 0x22B2:
            return self.switch(registers[0])
        if entry in (0x22E2, 0x22EE, 0x22FA, 0x2309, 0x232B):
            command = ({0x22E2: registers[0] & 128, 0x22EE: (registers[0] & 128) | 1,
                        0x22FA: 2, 0x2309: 3, 0x232B: 4})[entry]
            return self.dispatch(command, registers[1])
        raise ValueError(f'Unowned wrapper entry {entry:04X}')
