"""Bounded original fixed-bank audio selector, queue and driver-switch execution.

The state is111 driver bytes plus43 wrapper/queue bytes. CPU-visible hardware
inputs are explicit. No interrupt, game frame clock, APU or cold state is inferred.
"""
from __future__ import annotations

from collections import Counter, defaultdict

from thps12_audio_instruction_probe import Cpu
from thps3_audio import SHA, require, sha
from thps3_sequences import ReadMemory


class WrapperCpu(Cpu):
    def __init__(self,rom,bank=0x3D,hardware_reads=()):
        require(len(rom)==1048576 and sha(rom)==SHA,'Unverified THPS3 cartridge')
        require(0<=bank<64,'Unowned initial ROM bank')
        super().__init__(rom)
        self.rom=rom;self.bank=bank
        self.mem[0x4000:0x8000]=rom[bank*16384:(bank+1)*16384]
        self.mem=ReadMemory(self.mem);self.mem.owner=self
        self.mem[0xFF8B]=bank
        self.observing=False;self.fetching=False;self.instruction=0
        self.events=[];self.reads=defaultdict(Counter);self.executed_pcs=Counter();self.driver_calls=[];self.actions=[]
        self.hardware_reads=list(hardware_reads);self.hardware_read_index=0

    def state(self):return bytes(self.mem[0xC400:0xC46F]+self.mem[0xC974:0xC99F])

    def restore_state(self,state):
        require(len(state)==154,'Expected all154 native wrapper/driver bytes')
        self.mem[0xC400:0xC46F]=state[:111];self.mem[0xC974:0xC99F]=state[111:]

    def byte(self):
        self.fetching=True
        try:return super().byte()
        finally:self.fetching=False

    def observe_read(self,address,value):
        if not self.observing or self.fetching or 0xC700<=address<=0xC7FF:return
        self.reads[(self.bank if self.instruction>=0x4000 else 0,self.instruction)][address]+=1
        require(address<0x8000 or 0xC400<=address<=0xC46E or 0xC974<=address<=0xC99E
            or address in (0xFF25,0xFF8B,0xFF0F,0xFFFF),f'Unowned wrapper input at {self.instruction:04X}: {address:04X}')

    def write_mem(self,address,value):
        value&=255
        if self.observing and not 0xC700<=address<=0xC7FF:
            require(0xC400<=address<=0xC46E or 0xC974<=address<=0xC99E or address==0x2150
                or 0xFF10<=address<=0xFF26 or 0xFF30<=address<=0xFF3F
                or address in (0xFF05,0xFF06,0xFF07,0xFF0F,0xFF8B,0xFFFF),
                f'Unowned wrapper output at {self.instruction:04X}: {address:04X}')
        if address==0x2150:
            require(value in (0x3D,0x3F),'Wrapper mapped a non-driver bank')
            self.bank=value;self.mem[0x4000:0x8000]=self.rom[value*16384:(value+1)*16384]
        else:super().write_mem(address,value)
        if self.observing and (address>=0xFF00 or address==0x2150):
            self.events.append((self.instruction,address,value))
            require(len(self.events)<=8192,'Wrapper hardware write bound exceeded')

    def step(self):
        require(self.executed<65536,'Wrapper original-instruction bound exceeded')
        pc=self.pc;self.instruction=pc
        require(0<=pc<=6 or 0x18<=pc<=0x1C or 0x2196<=pc<=0x233A
            or (self.bank==0x3D and 0x4000<=pc<=0x47B9)
            or (self.bank==0x3F and 0x4000<=pc<=0x48F0),f'Wrapper execution left owned code at {self.bank:02X}:{pc:04X}')
        self.executed_pcs[(self.bank if pc>=0x4000 else 0,pc)]+=1
        if pc in (0x4000,0x4003,0x4006) or (pc==0x4009 and self.bank==0x3D):
            self.driver_calls.append(dict(bank=self.bank,entry=pc,selector=self.r[3],beforeHex=self.state()[:111].hex()))
        target={0x22A5:0xFFFF,0x22AB:0xFF0F,0x4774:0xFF25,0x4789:0xFFFF}.get(pc)
        if target is not None and (pc<0x4000 or self.bank==0x3D) and self.hardware_reads:
            require(self.hardware_read_index<len(self.hardware_reads),'Unobserved wrapper hardware read')
            row=self.hardware_reads[self.hardware_read_index];self.hardware_read_index+=1
            require(int(row['PC'],16)==pc+2 and int(row['register'],16)==target,'Native hardware read ordering changed')
            self.mem[target]=int(row['A_hex'],16)
        self.observing=True
        try:
            opcode=bytearray.__getitem__(self.mem,pc)
            if opcode in (0xF3,0xFB):
                self.actions.append(dict(pc=pc,kind='DI' if opcode==0xF3 else 'EI',afterWrites=len(self.events)))
            if opcode&0xC7==0xC7:
                self.byte();self.executed+=1;self.push(self.pc);self.pc=opcode&0x38
            else:Cpu.step(self)
        finally:self.observing=False


def source_case(rom,label,state,entry,bank,registers=None,hardware=(0xBB,1,0xE0)):
    cpu=WrapperCpu(rom,bank);cpu.restore_state(state)
    cpu.mem[0xFF25],cpu.mem[0xFFFF],cpu.mem[0xFF0F]=hardware
    if registers is not None:cpu.r=list(registers)
    cpu.call(entry,65536)
    return dict(label=label,entry=entry,bank=bank,beforeHex=state.hex(),hardware=list(hardware),
        inputRegisters=registers,afterHex=cpu.state().hex(),afterBank=cpu.bank,
        hardwareAfter=[cpu.mem[a] for a in (0xFF25,0xFFFF,0xFF0F)],
        returnRegisters=cpu.r,returnFlags=cpu.f,writes=cpu.events,driverCalls=cpu.driver_calls,
        originalInstructions=cpu.executed,interruptActions=cpu.actions),cpu
