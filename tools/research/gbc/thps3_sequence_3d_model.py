"""Separate bank3D arithmetic/state model, without instruction execution or a clock.

Retains all111 native bytes and explicit NR51/IE inputs. Shared byte counters and
pointer helpers are from the independently expressed bank3F semantic model;
bank3D event, stream, instrument and operation rules are stated here explicitly.
"""
from __future__ import annotations

from thps3_audio import require
from thps3_sequence_model import Model as SharedModel, BASE, SIZE, CHANNELS

BANK=0x3D


class Model(SharedModel):
    def __init__(self,rom,state,nr51,ie):
        super().__init__(rom,state)
        require(0<=nr51<=255 and 0<=ie<=255,'Explicit byte hardware inputs required')
        self.rom=rom[:0x4000]+rom[BANK*0x4000:(BANK+1)*0x4000]
        self.nr51=nr51;self.ie=ie;self.actions=[];self.stream_requests=[]

    def emit(self,pc,register,value):
        address=0xFF00|register;value&=255
        require(0xFF10<=address<=0xFF26 or address in (0xFF05,0xFF06,0xFF07,0xFFFF),
            'Unowned bank3D register write')
        self.writes.append((pc,address,value))
        if address==0xFF25:self.nr51=value
        if address==0xFFFF:self.ie=value

    def primary(self,slot):
        require(0<=slot<32,'Primary selector must be0..31')
        p=0x485A+14*slot;rate,mask=self.read(p),self.read(p+1);p+=2
        for channel,base in enumerate(CHANNELS):
            if not mask&(1<<channel):continue
            self.put16(base+5,self.word(p));p+=2
            self.put16(base+2,0x47BF)
            self.s[base]=self.s[base+1]=1;self.s[0x62+channel]=rate
            if channel in (0,1,3):self.s[base+7]=0;self.s[base+9]=1
            if channel==0:self.put16(0x0E,0);self.s[0x0B]=1

    def secondary(self,slot):
        require(slot in (*range(8),31),'Only bank3D secondary slots0..7 and31 are source-owned')
        if slot<8:return self.request_stream(slot)
        p=0x4850
        if self.s[0x5F]!=255 and not ((self.s[0x66]-1-self.read(p))&128):return False
        self.s[0x66]=self.read(p)
        if self.s[0x5F] in (0x17,0x46):
            old=self.s[0x5F];self.s[old+9]=self.s[old+7]=1
        self.put16(0x58,self.word(p+1))
        self.put16(0x5F,BASE+(0x17 if self.read(p+3)==2 else 0x46))
        self.s[0x56]=self.s[0x57]=1;self.s[0x61]=0
        return True

    def request_stream(self,slot):
        require(0<=slot<8,'Wave event requests an unowned stream selector')
        p=0x54BE+6*slot;priority=self.read(p)
        accepted=priority==1 or self.s[0x6E]==0
        self.stream_requests.append(dict(selector=slot,priorityBefore=self.s[0x6E],sourcePriority=priority,accepted=accepted))
        if not accepted:return False
        self.s[0x6E]=priority
        pointer=self.word(p+1);blocks=self.word(p+3);bank=self.read(p+5)
        self.stream_setup(bank,pointer,blocks)
        return True

    def stream_setup(self,bank,pointer,blocks):
        self.s[0x6A]=bank
        self.emit(0x4772,0x1A,0);self.emit(0x4778,0x25,self.nr51|0x44)
        self.emit(0x477C,0x1B,0x80);self.emit(0x4780,0x1C,0x20);self.emit(0x4783,0x1D,0)
        self.s[0x69]=1;self.emit(0x478D,0xFF,self.ie|4)
        self.actions.append(dict(pc=0x478F,kind='DI',afterWrites=len(self.writes)))
        self.put16(0x6B,pointer);self.put16(0x67,blocks)
        self.actions.append(dict(pc=0x47A1,kind='EI',afterWrites=len(self.writes)))

    def timer_initialize(self):
        self.put16(0x67,0)
        self.emit(0x475C,5,0xE0);self.emit(0x475E,6,0xE0);self.emit(0x4762,7,4)
        self.s[0x6E]=self.s[0x69]=0

    def order(self,base,pointer):
        self.s[base+4]=self.read(pointer);index=self.read(pointer+1)
        self.put16(base+5,pointer+2)
        return self.word(0x4A1A+2*index)

    def event(self,channel,shadow=False):
        base=CHANNELS[channel]
        effect=not shadow and channel in (1,3) and self.s[0x5F]==base
        active=0x56 if effect else base
        if not self.decrement(active):return None
        self.s[active]=1 if effect else self.s[0x62+channel]
        if not self.decrement(active+1):return None
        p=self.get16(active+2);duration=self.read(p);destination=active
        if duration==255:
            p=self.order(active,self.word(p+1));destination=base;duration=self.read(p)
        elif duration==0:
            if effect:
                high=self.read(p+2)
                if high==0:
                    self.s[0x61]=255;self.s[base+7]=self.s[base+8]=1
                    return None
                p=self.read(p+1)|(high<<8);self.put16(active+2,p);duration=self.read(p)
            else:p=self.order(base,self.get16(base+5));duration=self.read(p)
        self.s[destination+1]=duration;code=self.read(p+1)
        special=code==255 if channel==2 and not shadow else code in (253,254,255)
        index=None if special else self.read(p+2)
        self.put16(destination+2,p+(2 if special else 3))
        return code,index,effect

    def instrument(self,channel,index):
        require(channel in (0,1,3),'Bank3D wave events request streams, not pitch instruments')
        base=CHANNELS[channel];p=self.word((0x4AE0 if channel==3 else 0x4A6A)+2*index)
        if channel in (0,1):
            self.s[base+10]=self.read(p);self.s[base+7]=self.read(p+1);self.s[base+8]=self.read(p+2)
            self.put16(base+0x0E,0);self.s[base+9]=1;fields=((0x10,3),(0x0B,5),(0x13,7))
        else:
            self.emit(0x44B0,0x20,self.read(p));self.s[base+7]=self.read(p+1)
            self.s[base+8]=self.read(p+2);self.s[base+9]=1;fields=((0x0A,3),(0x0D,5))
        for counter,offset in fields:
            self.s[base+counter]=1;self.put16(base+counter+1,self.word(p+offset))

    def pitch(self,base,delta,note,mode,accumulator,base_note):
        self.put16(base+accumulator,self.get16(base+accumulator)+self.parameter(base+delta,2))
        offset=self.parameter(base+note,1);kind=self.parameter(base+mode,1)
        period=0 if kind==0 else self.word(0x47C0+2*((self.s[base+base_note]+offset)&255))
        if kind in (0,2):period=(period+self.get16(base+accumulator))&65535
        return period&2047

    def pulse(self,channel):
        base=CHANNELS[channel];reg=0x10+5*channel;event=self.event(channel)
        if event is not None:
            code,index,effect=event
            if index is not None:
                self.s[base+0x16]=(code+(0 if effect else self.s[base+4]))&255
                self.instrument(channel,index);return
            if code==254:
                self.emit((0x406E,0x4234)[channel],reg+2,self.s[base+8]);self.emit((0x4076,0x423C)[channel],reg+4,128)
            elif code==253:
                self.s[base+9]=1;self.emit((0x4087,0x424D)[channel],reg+2,self.s[base+7])
        if self.s[base+9]!=0:
            self.s[base+9]=0;self.emit((0x40F6,0x42C7)[channel],reg+2,self.s[base+7])
            self.emit((0x40FA,0x42CB)[channel],reg+4,128)
        self.emit((0x40FE,0x42CF)[channel],reg+1,self.s[base+10])
        period=self.pitch(base,0x0B,0x10,0x13,0x0E,0x16)
        self.emit((0x418C,0x435D)[channel],reg+4,period>>8);self.emit((0x418F,0x4360)[channel],reg+3,period)

    def wave(self):
        event=self.event(2)
        if event is not None and event[1] is not None:
            code,index,_=event;self.s[0x45]=(code+self.s[0x32])&255;self.request_stream(index)

    def noise(self):
        event=self.event(3)
        if event is not None:
            code,index,_=event
            if index is not None:self.instrument(3,index);return
            if code==254:
                self.emit(0x4471,0x21,self.s[0x4E]);self.emit(0x4475,0x23,128);return
            if code==253:self.s[0x4F]=1;return
        trigger=self.s[0x4F]!=0
        if trigger:
            self.s[0x4F]=0;self.emit(0x44EA,0x21,self.s[0x4D]);self.emit(0x44EE,0x23,128)
        self.emit(0x44F0,0x20,128 if trigger else 0)
        self.emit(0x4512,0x22,self.parameter(0x50,1));self.emit(0x4532,0x23,self.parameter(0x53,1))

    def shadow(self):
        if self.s[0x5F]!=255:
            require(self.get16(0x5F) in (0xC417,0xC446),'Unknown explicit underlying channel address')
            event=self.event(1 if self.s[0x5F]==0x17 else 3,shadow=True)
            if event is not None and event[1] is not None:self.word(0x4A6A+2*event[1])
        if self.s[0x61]==255:self.s[0x5F]=255

    def update(self):
        self.pulse(0);self.pulse(1);self.wave();self.noise();self.shadow()

    def operation(self,entry,selector=None):
        before=bytes(self.s);hardware=(self.nr51,self.ie)
        self.writes.clear();self.source_reads.clear();self.actions.clear();self.stream_requests.clear()
        try:
            if entry==0x4000:self.primary(selector)
            elif entry==0x4003:self.secondary(selector)
            elif entry==0x4006:self.update()
            elif entry==0x4009:self.timer_initialize()
            else:raise ValueError('Unsupported bank3D operation')
        except Exception:
            self.s[:]=before;self.nr51,self.ie=hardware
            self.writes.clear();self.source_reads.clear();self.actions.clear();self.stream_requests.clear();raise
        return dict(state=bytes(self.s),writes=self.writes.copy(),sourceReads=sorted(self.source_reads),
            nr51=self.nr51,ie=self.ie,interruptActions=self.actions.copy(),streamRequests=self.stream_requests.copy())
