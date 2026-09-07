"""Independent THPS3 bank3F state/arithmetic model for review, not production.

Models original primary/secondary/update calls as explicit state operations. No
SM83 execution, CPU register output, interrupt clock, APU or PCM implementation.
Input is every native byte C400..C46E; immutable fixed ROM remains readable when
retained parameter pointers address it. External mutable memory is not invented.
"""
from __future__ import annotations

from thps3_audio import SHA, require, sha

BASE, SIZE, BANK = 0xC400, 111, 0x3F
CHANNELS = (0x00, 0x17, 0x2E, 0x46)


class Model:
    def __init__(self, rom: bytes, state: bytes):
        require(len(rom)==1048576 and sha(rom)==SHA, 'Unverified cartridge')
        require(len(state)==SIZE, 'State must retain all 111 bytes')
        self.rom=rom[:0x4000]+rom[BANK*0x4000:(BANK+1)*0x4000]
        self.s=bytearray(state)
        self.writes=[]
        self.source_reads=set()

    def read(self,address: int) -> int:
        address &= 65535
        if address<0x8000:
            self.source_reads.add(address)
            return self.rom[address]
        raise ValueError(f'Immutable ROM sequence data required at {address:04X}; mutable payload aliasing needs a separate source-order model')

    def word(self,address: int) -> int:
        return self.read(address)|(self.read(address+1)<<8)

    def get16(self,field: int) -> int:
        return self.s[field]|(self.s[field+1]<<8)

    def put16(self,field: int,value: int) -> None:
        self.s[field:field+2]=(value&65535).to_bytes(2,'little')

    def decrement(self,field: int) -> bool:
        self.s[field]=(self.s[field]-1)&255
        return self.s[field]==0

    def emit(self,pc: int,register: int,value: int) -> None:
        address=0xFF00|register
        require(0xFF10<=address<=0xFF26 or 0xFF30<=address<=0xFF3F,
                f'Explicit external output required at {address:04X}')
        self.writes.append((pc,address,value&255))

    def primary(self,slot: int) -> None:
        # 4754..4877: active channel pointers are packed in mask-bit order.
        require(0<=slot<7, 'Primary slot must be 0..6')
        self.s[0x6C]=0
        p=0x4A07+slot*14
        rate,mask=self.read(p),self.read(p+1);p+=2
        for channel,base in enumerate(CHANNELS):
            if not mask&(1<<channel):
                continue
            self.put16(base+5,self.word(p));p+=2
            self.put16(base+2,0x48F6)
            self.s[base]=self.s[base+1]=1
            self.s[0x62+channel]=rate
            if channel in (0,1,3):
                self.s[base+7]=0
                self.s[base+9]=1
            if channel==0:
                self.put16(base+0x0E,0)
                self.s[base+0x0B]=1
        if mask&4:
            self.put16(0x68,self.word(p));p+=2
            self.emit(0x482D,0x1A,0)
            wave=self.word(p)
            for i in range(16):
                self.emit(0x4836,0x30+i,self.read(wave+i))
            for pc,reg,value in ((0x483F,0x26,255),(0x4843,0x1A,128),
                                 (0x4847,0x1B,16),(0x484A,0x1C,0),(0x4852,0x1E,128)):
                self.emit(pc,reg,value)
            self.s[0x5F]=255
            self.s[0x67]=1
            self.s[0x35]=2
            self.put16(0x36,0x48F0)
        for pc,reg,value in ((0x4869,0x24,0x77),(0x486D,0x25,255),(0x486F,0x26,255),
                             (0x4873,0x23,1),(0x4875,0x21,1)):
            self.emit(pc,reg,value)

    def secondary(self,slot: int) -> bool:
        # 4878..48D9: signed-bit result of wrapping SUB, including equal priority.
        require(0<=slot<32, 'Secondary slot must be 0..31')
        p=0x4987+4*slot
        if self.s[0x5F]!=255 and not ((self.s[0x66]-1-self.read(p))&128):
            return False
        self.s[0x66]=self.read(p)
        if self.s[0x5F] in (0x17,0x46):
            old=self.s[0x5F]
            self.s[old+9]=self.s[old+7]=1
        self.put16(0x58,self.word(p+1))
        self.put16(0x5F,BASE+(0x17 if self.read(p+3)==2 else 0x46))
        self.s[0x56]=self.s[0x57]=1
        self.s[0x61]=0
        return True

    def parameter(self,counter: int,width: int) -> int:
        # Counters run on every reached parameter tail, independently of the
        # event divider. Zero means wrap to255; only an actual 1->0 follows data.
        p=self.get16(counter+1)
        if self.decrement(counter):
            p=(p+width)&65535
            duration=self.read(p);p=(p+1)&65535
            if duration==0:
                p=self.word(p)
                duration=self.read(p);p=(p+1)&65535
            self.s[counter]=duration
        self.put16(counter+1,p)
        return self.read(p) if width==1 else self.word(p)

    def order(self,base: int,pointer: int) -> int:
        self.s[base+4]=self.read(pointer)
        index=self.read(pointer+1)
        self.put16(base+5,pointer+2)
        return self.word(0x4A69+2*index)

    def event(self,channel: int,shadow: bool=False):
        base=CHANNELS[channel]
        effect=not shadow and channel in (1,3) and self.s[0x5F]==base
        active=0x56 if effect else base
        if not self.decrement(active):
            return None
        self.s[active]=1 if effect else self.s[0x62+channel]
        if not self.decrement(active+1):
            return None
        p=self.get16(active+2)
        duration=self.read(p)
        destination=active
        if duration==255:
            if channel==0 and not shadow:
                self.s[0x6C]=255
            p=self.order(active,self.word(p+1))
            # Source primary-tail redirection uses the fixed underlying channel
            # fields even for a forced secondary FF order event.
            destination=base
            duration=self.read(p)
        elif duration==0:
            if effect:
                high=self.read(p+2)
                if high==0:
                    self.s[0x61]=255
                    self.s[base+7]=self.s[base+8]=1
                    return None
                p=self.read(p+1)|(high<<8)
                self.put16(active+2,p)
                duration=self.read(p)
            else:
                p=self.order(base,self.get16(base+5))
                duration=self.read(p)
        self.s[destination+1]=duration
        event=self.read(p+1)
        # Wave has FF and FE, but no FD dispatch: FD is an ordinary note there.
        special=event in ((254,255) if channel==2 and not shadow else (253,254,255))
        instrument=None if special else self.read(p+2)
        self.put16(destination+2,p+(2 if special else 3))
        return event,instrument,effect

    def instrument(self,channel: int,index: int) -> None:
        base=CHANNELS[channel]
        p=self.word((0x4B8D if channel==3 else 0x4B11)+2*index)
        if channel in (0,1):
            self.s[base+10]=self.read(p)
            self.s[base+7]=self.read(p+1)
            self.s[base+8]=self.read(p+2)
            self.put16(base+0x0E,0)
            self.s[base+9]=1
            fields=((0x10,3),(0x0B,5),(0x13,7))
        elif channel==2:
            self.put16(base+10,self.word(p+2))
            self.put16(base+0x0F,0)
            fields=((7,0),(0x11,4),(0x0C,6),(0x14,8))
        else:
            self.emit(0x45D6,0x20,self.read(p))
            self.s[base+7]=self.read(p+1)
            self.s[base+8]=self.read(p+2)
            self.s[base+9]=1
            fields=((0x0A,3),(0x0D,5))
        for counter,offset in fields:
            self.s[base+counter]=1
            self.put16(base+counter+1,self.word(p+offset))

    def pitch(self,base: int,delta: int,note: int,mode: int,accumulator: int,base_note: int) -> int:
        self.put16(base+accumulator,self.get16(base+accumulator)+self.parameter(base+delta,2))
        offset=self.parameter(base+note,1)
        kind=self.parameter(base+mode,1)
        period=0 if kind==0 else self.word(0x48F7+2*((self.s[base+base_note]+offset)&255))
        if kind in (0,2):
            period=(period+self.get16(base+accumulator))&65535
        return period&2047

    def pulse(self,channel: int) -> None:
        base=CHANNELS[channel];reg=0x10+5*channel
        event=self.event(channel)
        if event is not None:
            code,index,effect=event
            if index is not None:
                self.s[base+0x16]=(code+(0 if effect else self.s[base+4]))&255
                self.instrument(channel,index)
                return
            if code==254:
                self.emit((0x406B,0x4231)[channel],reg+2,self.s[base+8])
                self.emit((0x4073,0x4239)[channel],reg+4,128)
            elif code==253:
                self.s[base+9]=1
                self.emit((0x4084,0x424A)[channel],reg+2,self.s[base+7])
        if self.s[base+9]!=0:
            self.s[base+9]=0
            self.emit((0x40F3,0x42C4)[channel],reg+2,self.s[base+7])
            self.emit((0x40F7,0x42C8)[channel],reg+4,128)
        self.emit((0x40FB,0x42CC)[channel],reg+1,self.s[base+10])
        period=self.pitch(base,0x0B,0x10,0x13,0x0E,0x16)
        self.emit((0x4189,0x435A)[channel],reg+4,period>>8)
        self.emit((0x418C,0x435D)[channel],reg+3,period)

    def wave(self) -> None:
        event=self.event(2)
        if event is not None:
            code,index,_=event
            if index is not None:
                self.s[0x45]=(code+self.s[0x32])&255
                self.instrument(2,index)
                return
            if code==254:
                self.s[0x35]=1
                self.put16(0x36,self.get16(0x38))
        self.emit(0x4456,0x1C,self.parameter(0x35,1))
        period=self.pitch(0x2E,0x0C,0x11,0x14,0x0F,0x17)
        self.emit(0x44E7,0x1E,period>>8)
        self.s[0x6B]=period>>8
        self.emit(0x44ED,0x1D,period)
        self.s[0x6A]=period&255
        self.emit(0x44F4,0x1B,16)

    def noise(self) -> None:
        event=self.event(3)
        if event is not None:
            code,index,_=event
            if index is not None:
                self.instrument(3,index)
                return
            if code==254:
                self.emit(0x4597,0x21,self.s[0x4E])
                self.emit(0x459B,0x23,128)
                return
            if code==253:
                self.s[0x4F]=1
                return
        trigger=self.s[0x4F]!=0
        if trigger:
            self.s[0x4F]=0
            self.emit(0x4610,0x21,self.s[0x4D])
            self.emit(0x4614,0x23,128)
        self.emit(0x4616,0x20,128 if trigger else 0)
        self.emit(0x4638,0x22,self.parameter(0x50,1))
        self.emit(0x4658,0x23,self.parameter(0x53,1))

    def shadow(self) -> None:
        if self.s[0x5F]!=255:
            require(self.get16(0x5F) in (0xC417,0xC446),'Unknown explicit underlying channel address')
            event=self.event(1 if self.s[0x5F]==0x17 else 3,shadow=True)
            if event is not None and event[1] is not None:
                # Source reads this pointer but installs no instrument state.
                self.word(0x4B11+2*event[1])
        if self.s[0x61]==255:
            self.s[0x5F]=255

    def wave_memory(self) -> None:
        # Unlike ordinary parameter tails, no payload read or APU write while
        # this independent counter is nonzero after decrement.
        if not self.decrement(0x67):
            return
        p=(self.get16(0x68)+2)&65535
        duration=self.read(p);p=(p+1)&65535
        if duration==0:
            p=self.word(p)
            duration=self.read(p);p=(p+1)&65535
        self.s[0x67]=duration
        register,value=self.read(p),self.read(p+1)
        self.put16(0x68,p)
        self.emit(0x473F,0x1A,0)
        self.emit(0x4742,register,value)
        self.emit(0x4745,0x1A,128)
        self.emit(0x474C,0x1E,self.s[0x6B]^128)
        self.emit(0x4751,0x1D,self.s[0x6A])

    def update(self) -> None:
        self.pulse(0)
        self.pulse(1)
        self.wave()
        self.noise()
        self.shadow()
        self.wave_memory()

    def operation(self,entry: int,selector: int|None=None) -> dict:
        before=bytes(self.s)
        self.writes.clear();self.source_reads.clear()
        try:
            if entry==0x4000:
                self.primary(selector)
            elif entry==0x4003:
                self.secondary(selector)
            elif entry==0x4006:
                self.update()
            else:
                raise ValueError('Unsupported bank3F operation')
        except Exception:
            self.s[:]=before
            self.writes.clear();self.source_reads.clear()
            raise
        return dict(state=bytes(self.s),writes=self.writes.copy(),sourceReads=sorted(self.source_reads))
