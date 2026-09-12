"""Original audio-program observations with one explicit startup cartridge effect.

Native proof confirms the bus address/order, but E0 is derived from the captured
original opcode/read because the installed write callback supplies no value.
"""
from thps3_audio import require
from thps3_audio_program_observer import ObservedProgramCpu


class StartupObservedProgramCpu(ObservedProgramCpu):
    def __init__(self, rom, state, bank, ordinal, request):
        super().__init__(rom, state, bank, ordinal, request)
        self.observed_cartridge_writes = []

    def write_mem(self, address, value):
        if self.observing and address == 0:
            require(self.bank == 0x3D and self.instruction == 0x4541 and self.pair(2) == 0
                    and self.mem[0xC45F] == self.mem[0xC460] == 0
                    and self.rom[0] == self.mem[0] == 0xE1 and value == 0xE0,
                    'Unowned cartridge-control boundary')
            require(len(self.events) < 8192, 'Original bus-write bound exceeded')
            self.events.append((self.instruction, address, value))
            self.observed_cartridge_writes.append(dict(ordinal=self.ordinal_base + len(self.events),
                phase=self.phase, codeBank=self.bank, mappedBank=self.bank,
                instructionAddress=self.instruction, address=address, value=value,
                driverCallIndex=self.active_driver if self.active_driver is not None else -1))
            return
        super().write_mem(address, value)

    def operation(self, index):
        result = super().operation(index)
        result['cartridgeControlWrites'] = self.observed_cartridge_writes
        return result
