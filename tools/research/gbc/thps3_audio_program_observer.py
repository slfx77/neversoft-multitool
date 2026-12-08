"""Original-SM83 observation of public restored audio program operation boundaries.

No translated model is used. Driver returns are paired by actual SP, and native
acceptance paths determine queue/effect dispositions. Inputs have no clock.
"""
from __future__ import annotations

from thps3_audio import require, sha, source
from thps3_audio_wrapper import WrapperCpu

ENTRIES = {'initialize': 0x2196, 'resetQueue': 0x21B8, 'append': 0x21C6, 'select': 0x21EA,
           'stop': 0x2227, 'pause': 0x223B, 'resume': 0x224A, 'switch': 0x22B2, 'drain': 0x2259}
PHASES = {'initialize': 'Initialize', 'resetQueue': 'ResetQueue', 'append': 'Append', 'select': 'Select',
          'stop': 'Stop', 'pause': 'Pause', 'resume': 'Resume', 'switch': 'Switch', 'drain': 'Drain'}


def hardware(values):
    return dict(zip(('nr51', 'interruptEnable', 'interruptFlags'), values))


def metadata(state, bank, ordinal):
    return dict(bytes=154, sha256=sha(state), hex=state.hex(), mappedBank=bank, writeOrdinal=ordinal)


def normalize(row):
    return dict(operation=row['operation'], hardware=row['hardware'], command=row.get('command'),
                value=row.get('value'), selector=row.get('selector'),
                mode={'3d': 'Bank3D', '3f': 'Bank3F'}[row['mode']] if 'mode' in row else None)


class ObservedProgramCpu(WrapperCpu):
    def __init__(self, rom, state, bank, ordinal, request):
        super().__init__(rom, bank)
        self.restore_state(state)
        self.mem[0xFF25], self.mem[0xFFFF], self.mem[0xFF0F] = (request['hardware'][name]
            for name in ('nr51', 'interruptEnable', 'interruptFlags'))
        self.ordinal_base = ordinal
        self.request = request
        self.phase = PHASES[request['operation']]
        self.observed_writes = []
        self.observed_actions = []
        self.observed_calls = []
        self.observed_appends = []
        self.observed_selection = None
        self.active_driver = None
        self.driver_sp = None
        self.r = [0] * 8
        if request['operation'] == 'select':
            self.r[7] = request['selector']
        elif request['operation'] == 'append':
            self.r[0], self.r[1] = request['command'], request['value']
        elif request['operation'] == 'switch':
            self.r[0] = 128 if request['mode'] == '3d' else 0

    def snapshot(self):
        return metadata(self.state(), self.bank, self.ordinal_base + len(self.events))

    def current_hardware(self):
        return hardware([self.mem[address] for address in (0xFF25, 0xFFFF, 0xFF0F)])

    def write_mem(self, address, value):
        previous = len(self.events) if hasattr(self, 'events') else 0
        super().write_mem(address, value)
        if hasattr(self, 'observed_writes') and len(self.events) != previous:
            require(len(self.events) == previous + 1, 'Original event publication changed')
            self.observed_writes.append(dict(ordinal=self.ordinal_base + len(self.events), phase=self.phase,
                codeBank=self.bank if self.instruction >= 0x4000 else 0, mappedBank=self.bank,
                instructionAddress=self.instruction, register=address, value=value & 255,
                driverCallIndex=self.active_driver if self.active_driver is not None else -1))

    def step(self):
        pc = self.pc
        if pc in (0x4000, 0x4003, 0x4006) or (pc == 0x4009 and self.bank == 0x3D):
            require(self.active_driver is None and len(self.observed_calls) < 128, 'Unexpected nested/public driver entry')
            self.active_driver = len(self.observed_calls)
            self.driver_sp = self.sp
            self.observed_calls.append(dict(index=self.active_driver, bank=self.bank, entry=pc,
                selector=self.r[3] if pc in (0x4000, 0x4003) else None, before=self.snapshot(), after=None,
                hardwareBefore=self.current_hardware(), hardwareAfter=None,
                accepted=False if pc == 0x4003 else None, streamRequests=[]))
        if self.active_driver is not None:
            call = self.observed_calls[self.active_driver]
            if self.bank == 0x3D and pc == 0x4724:
                slot = self.r[3]
                require(0 <= slot < 8, 'Original requests an unowned stream slot')
                at = 0x54BE + slot * 6
                call['streamRequests'].append(dict(slot=slot, previousPriority=self.mem[0xC46E],
                    sourcePriority=self.rom[0x3D * 16384 + at - 0x4000], accepted=False,
                    descriptorSource=source(self.rom, 0x3D, at, 6)))
            if self.bank == 0x3D and pc == 0x473C:
                require(call['streamRequests'], 'Original accepted an unobserved stream request')
                call['streamRequests'][-1]['accepted'] = True
                if call['entry'] == 0x4003:
                    call['accepted'] = True
            if call['entry'] == 0x4003 and ((self.bank == 0x3D and pc == 0x46DB) or (self.bank == 0x3F and pc == 0x4891)):
                call['accepted'] = True
            opcode = bytearray.__getitem__(self.mem, pc)
            if opcode in (0xF3, 0xFB):
                self.observed_actions.append(dict(driverCallIndex=self.active_driver, codeBank=self.bank,
                    instructionAddress=pc, kind='Disable' if opcode == 0xF3 else 'Enable',
                    afterWriteOrdinal=self.ordinal_base + len(self.events)))
            if opcode == 0xC9 and self.sp == self.driver_sp:
                call['after'] = self.snapshot()
                call['hardwareAfter'] = self.current_hardware()
                self.active_driver = None
                self.driver_sp = None
        if pc == 0x21C6:
            self.observed_appends.append(dict(command=self.r[0], value=self.r[1], accepted=False))
        if pc == 0x21CD:
            require(self.observed_appends, 'Original accepted an unobserved append')
            self.observed_appends[-1]['accepted'] = True
        if self.request['operation'] == 'select':
            if pc == 0x21F0 and self.f & 128:
                self.observed_selection = 'SameSelection'
            elif pc == 0x2208 and self.f & 128:
                self.observed_selection = 'Disabled'
        super().step()

    def operation(self, index):
        before = self.snapshot()
        self.call(ENTRIES[self.request['operation']], 65536)
        require(self.active_driver is None, 'Original driver return was not paired')
        if self.request['operation'] == 'select' and self.observed_selection is None:
            require(len(self.observed_appends) == 1, 'Original selector did not reach an owned return')
            self.observed_selection = 'Queued' if self.observed_appends[0]['accepted'] else 'QueueFull'
        require(self.ordinal_base + len(self.events) <= 0xFFFFFFFFFFFFFFFF, 'Emitted ordinal overflow')
        return dict(index=index, input=normalize(self.request), before=before, after=self.snapshot(),
            hardwareAfter=self.current_hardware(), selection=self.observed_selection, appends=self.observed_appends,
            writes=self.observed_writes, interruptActions=self.observed_actions, driverCalls=self.observed_calls)
