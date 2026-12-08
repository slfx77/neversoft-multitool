-- Native startup DEC [0000] read/write/after boundary, with untouched wrapper evidence.
local cfg=dofile(assert(os.getenv("NM_GBC_PROBE_CONFIG")))
local bus,out="System Bus",cfg.output .. "/"
local log=assert(io.open(out .. "probe.txt","w"))
local states=assert(io.open(out .. "states.tsv","w"))
local writes=assert(io.open(out .. "writes.tsv","w"))
local inputs=assert(io.open(out .. "inputs.tsv","w"))
local cartridge=assert(io.open(out .. "cartridge.tsv","w"))
local actions,callbacks,active={},{},{}
local pending_dec=nil
local dec_identifier,write_hits=0,0
local reverse_completed=false
local failure,done=nil,false
local identifier,ordinal,event_ordinal,updates=0,0,0,0
local function read(a) return memory.read_u8(a,bus) end
local function word(a) return read(a)+256*read((a+1)%65536) end
local function hex(a,n)
  local values={}
  for i=0,n-1 do values[#values+1]=string.format("%02x",read((a+i)%65536)) end
  return table.concat(values)
end
local function note(s) log:write(s .. "\n");log:flush() end
local function registers(r)
  return string.format("%02x%02x%02x%02x%02x%02x%02x%02x",r.A,r.F,r.B,r.C,r.D,r.E,r.H,r.L)
end
local function bank3d() return read(0xFF8B)==0x3D and hex(0x4000,16)==cfg.fingerprints[0x3D] end
local function driver() local bank=read(0xFF8B);return cfg.fingerprints[bank] and hex(0x4000,16)==cfg.fingerprints[bank] end
local function in_window()
  local frame=emu.framecount()
  for _,window in ipairs(cfg.windows) do if frame>=window[1] and frame<window[2] then return true end end
  return false
end
local function enabled() return in_window() or #active>0 end
local function next_event()
  event_ordinal=event_ordinal+1;assert(event_ordinal<=160000,"native event bound exceeded")
  return event_ordinal
end
local function state(kind,op)
  local r=emu.getregisters()
  states:write(string.format("%d\t%s\t%d\t%d\t%s\t%d\t%d\t%02X\t%04X\t%04X\t%04X\t%d\t%d\t%s\t%s\t%s\t%02X\t%02X\t%02X\t%s\t%s\n",
    next_event(),kind,op.id,op.parent,op.phase,emu.framecount(),emu.totalexecutedcycles(),read(0xFF8B),r.SP,r.PC,
    op.return_pc,#active,ordinal,hex(0xC400,111),registers(r),hex(0xC974,43),read(0xFF25),read(0xFFFF),read(0xFF0F),hex(r.SP,32),hex(r.PC,3)))
  states:flush()
end
local function register(a,f)
  if not actions[a] then actions[a]={} end
  actions[a][#actions[a]+1]=f
end
local function begin(phase)
  local r=emu.getregisters()
  identifier=identifier+1;assert(identifier<=8192,"native operation bound exceeded")
  local op={id=identifier,parent=active[#active] and active[#active].id or 0,phase=phase,sp=r.SP,return_pc=word(r.SP),mode=read(0xC977)}
  active[#active+1]=op;state("before",op)
end
local function finish(phase)
  local op=active[#active]
  if not op or op.phase~=phase or op.sp~=emu.getregister("SP") then return false end
  assert(word(op.sp)==op.return_pc,"native saved return PC changed")
  state("after",op);active[#active]=nil
  if phase=="Drain" then updates=updates+1 end
  if phase=="Switch" and op.mode~=0 and read(0xC977)==0 then reverse_completed=true end
  if reverse_completed and #active==0 and not pending_dec then done=true end
  return true
end
states:write("event\tkind\toperation\tparent\tphase\tframe\tcore_cycles\tbank\tSP\tPC\treturn_PC\tdepth\twrite_ordinal\tstate_hex\tAFBCDEHL_hex\tcontext_hex\tnr51_hex\tie_hex\tif_hex\tstack_hex\tinstruction_hex\n")
writes:write("event\tordinal\toperation\tphase\tframe\tcore_cycles\tbank\tPC\tinstruction_hex\tregister\tA_before_write\n")
inputs:write("event\tkind\toperation\tphase\tframe\tcore_cycles\tbank\tPC\tSP\tA_hex\tregister\tstate_hex\tAFBCDEHL_hex\n")
for _,entry in ipairs({{0x21EA,"Select"},{0x21C6,"Append"},{0x2259,"Drain"},{0x22B2,"Switch"}}) do
  local address,phase=entry[1],entry[2]
  register(address,function() if enabled() then begin(phase) end end)
end
for _,entry in ipairs({{0x21F0,"Select",true},{0x2226,"Select"},{0x21CC,"Append",true},{0x21E9,"Append"},{0x2290,"Drain",false},{0x22B8,"Switch",true},{0x22E1,"Switch"}}) do
  local address,phase,zero=entry[1],entry[2],entry[3]
  register(address,function()
    if not enabled() then return end
    if zero~=nil and ((emu.getregister("F")>=0x80)~=zero) then return end
    finish(phase)
  end)
end
for _,entry in ipairs({{0x4000,"Primary"},{0x4003,"Secondary"},{0x4006,"Update"},{0x4009,"TimerInitialize"},{0x476C,"StreamSetup"}}) do
  local address,phase=entry[1],entry[2]
  register(address,function()
    if not enabled() or not driver() then return end
    if (address==0x4009 or address==0x476C) and not bank3d() then return end
    begin(phase)
  end)
end
for _,entry in ipairs({{0x3D,0x46B3,"Primary"},{0x3D,0x4723,"Secondary"},{0x3D,0x45ED,"Update"},{0x3D,0x476B,"TimerInitialize"},
    {0x3F,0x4877,"Primary"},{0x3F,0x48D9,"Secondary"},{0x3F,0x4753,"Update"}}) do
  local bank,address,phase=entry[1],entry[2],entry[3]
  register(address,function()
    if enabled() and read(0xFF8B)==bank and driver() then
      finish(phase)
      if phase=="Update" then finish("Drain") end
    end
  end)
end
register(0x47A2,function()
  if not enabled() or not bank3d() then return end
  finish("StreamSetup");finish("Secondary")
end)
register(0x095E,function()
  if enabled() then
    assert(hex(0x095E,16)==cfg.timer_fingerprint,"fixed timer fingerprint changed")
    begin("Timer")
  end
end)
register(0x0A0C,function() if enabled() then finish("Timer") end end)
local function input(kind,target)
  if kind=="InterruptVector" and pending_dec then pending_dec.interrupted=true end
  local op=active[#active];local r=emu.getregisters()
  if not enabled() or not op then return end
  inputs:write(string.format("%d\t%s\t%d\t%s\t%d\t%d\t%02X\t%04X\t%04X\t%02X\t%04X\t%s\t%s\n",
    next_event(),kind,op.id,op.phase,emu.framecount(),emu.totalexecutedcycles(),read(0xFF8B),r.PC,r.SP,r.A,target,hex(0xC400,111),registers(r)))
  inputs:flush()
end
for _,a in ipairs({0x0040,0x0048,0x0050,0x0058,0x0060}) do
  local address=a
  register(address,function() input("InterruptVector",address) end)
end
for _,entry in ipairs({{0x4776,0xFF25},{0x478B,0xFFFF},{0x22A7,0xFFFF},{0x22AD,0xFF0F}}) do
  local address,target=entry[1],entry[2]
  register(address,function() if address<0x4000 or bank3d() then input("ReadValue",target) end end)
end
for _,a in ipairs({0x0A01,0x0A07}) do
  local address=a
  register(address,function() if active[#active] and active[#active].phase=="Timer" then input("ReadValue",0xFF41) end end)
end
for _,a in ipairs({0x478F,0x47A1}) do
  local address=a
  register(address,function() if bank3d() then input(address==0x478F and "DI" or "EI",0) end end)
end
for _,site in ipairs(cfg.write_sites) do
  local address,opcode,literal,source_hex,bank=site.address,site.opcode,site.literal,site.source_hex,site.bank
  register(address,function()
    local op=active[#active]
    if not enabled() or not op or (address>=0x4000 and (read(0xFF8B)~=bank or not driver())) then return end
    if address<0x1000 and op.phase~="Timer" then return end
    local r=emu.getregisters()
    assert(hex(address,#source_hex/2)==source_hex,"native write instruction changed")
    local target=opcode==0xE0 and 0xFF00+literal or opcode==0xE2 and 0xFF00+r.C
      or opcode==0x12 and r.D*256+r.E or opcode==0x77 and r.H*256+r.L
      or opcode==0xEA and literal
    assert(target,"unsupported exact native write opcode")
    if target<0xFF00 and target~=0x2150 then return end
    ordinal=ordinal+1;assert(ordinal<=65536,"native register write bound exceeded")
    writes:write(string.format("%d\t%d\t%d\t%s\t%d\t%d\t%02X\t%04X\t%s\t%04X\t%02X\n",
      next_event(),ordinal,op.id,op.phase,emu.framecount(),emu.totalexecutedcycles(),read(0xFF8B),r.PC,source_hex,target,r.A))
    writes:flush()
  end)
end
-- Keep the callback payload as observed. Some cores provide no arguments;
-- a missing write value must never be filled from A or from a ROM readback.
cartridge:write("event\tkind\tpair\toperation\tparent\tphase\tframe\tcore_cycles\tbank\tPC\tSP\tHL\tafter_ld_writes\tstate_hex\tcontext_hex\tAFBCDEHL_hex\trom0000_hex\tinstruction_hex\tinterrupted\targ_count\targ1_type\targ1_value\targ2_type\targ2_value\targ3_type\targ3_value\n")
local function argument(value)
  local s=tostring(value)
  s=string.gsub(s,"[\t\r\n]"," ")
  return type(value),s
end
local function cartridge_row(kind,pair,...)
  local r=emu.getregisters();local op=active[#active]
  local count=select("#",...);local a,b,c=...
  local ta,va=argument(a);local tb,vb=argument(b);local tc,vc=argument(c)
  cartridge:write(string.format("%d\t%s\t%d\t%d\t%d\t%s\t%d\t%d\t%02X\t%04X\t%04X\t%04X\t%d\t%s\t%s\t%s\t%02X\t%s\t%s\t%d\t%s\t%s\t%s\t%s\t%s\t%s\n",
    next_event(),kind,pair and pair.id or 0,op and op.id or 0,op and op.parent or 0,op and op.phase or "Outside",
    emu.framecount(),emu.totalexecutedcycles(),read(0xFF8B),r.PC,r.SP,r.H*256+r.L,ordinal,
    hex(0xC400,111),hex(0xC974,43),registers(r),read(0),hex(r.PC,3),
    pair and pair.interrupted and "true" or "false",count,ta,va,tb,vb,tc,vc))
  cartridge:flush()
end
register(0x4541,function()
  if not enabled() or not bank3d() or word(0xC45F)~=0 then return end
  local r=emu.getregisters()
  assert(r.H==0 and r.L==0 and not pending_dec,"zero-pointer DEC entry/pair changed")
  assert(hex(0x4541,6)=="352803c3e345" and read(0)==0xE1,"startup source changed")
  dec_identifier=dec_identifier+1;assert(dec_identifier<=16,"DEC pair bound exceeded")
  pending_dec={id=dec_identifier,sp=r.SP,stage=1,interrupted=false}
  cartridge_row("Before",pending_dec)
end)
for _,entry in ipairs({{0x4542,"After",2},{0x4544,"SkipBranch",3},{0x45E3,"CommonTail",4}}) do
  local address,kind,stage=entry[1],entry[2],entry[3]
  register(address,function()
    if not pending_dec or not bank3d() then return end
    local r=emu.getregisters()
    assert(r.SP==pending_dec.sp and pending_dec.stage==stage-1,"DEC continuation pairing changed")
    pending_dec.stage=stage;cartridge_row(kind,pending_dec)
    if stage==4 then pending_dec=nil end
  end)
end
local function install_write_callback()
  local id=event.onmemorywrite(function(...)
    if done or failure then return end
    local args={...};local count=select("#",...)
    local ok,why=pcall(function()
      write_hits=write_hits+1;assert(write_hits<=64,"address0000 write bound exceeded")
      cartridge_row("WriteObserved",pending_dec,unpack(args,1,count))
    end)
    if not ok then failure=tostring(why);note("write-callback-error " .. failure) end
  end,0,"nm-thps3-startup-write0000",bus)
  assert(id and id~="" and id~="00000000-0000-0000-0000-000000000000","write callback unavailable")
  callbacks[#callbacks+1]=id
end

local function install_callbacks()
for address,list in pairs(actions) do
  local a,fs=address,list
  local id=event.onmemoryexecute(function()
    if done or failure then return end
    local ok,why=pcall(function() for _,f in ipairs(fs) do f() end end)
    if not ok then failure=tostring(why);note("callback-error " .. failure) end
  end,a,"nm-thps3-wrapper-" .. string.format("%04X",a),bus)
  assert(id and id~="" and id~="00000000-0000-0000-0000-000000000000","callback unavailable")
  callbacks[#callbacks+1]=id
end
install_write_callback()
note("capture-armed frame=" .. emu.framecount())
end
states:flush();writes:flush();inputs:flush()
client.setscreenshotosd(false)
emu.limitframerate(false);emu.minimizeframeskip(false);client.unpause()
while emu.framecount()<cfg.last_frame and not done and not failure do
  local frame=emu.framecount();local buttons={}
  if in_window() and #callbacks==0 then install_callbacks()
  elseif not in_window() and #active==0 and #callbacks>0 then
    for _,id in ipairs(callbacks) do event.unregisterbyid(id) end
    callbacks={};note("capture-disarmed frame=" .. frame)
  end
  for _,press in ipairs(cfg.presses) do
    if frame>=press.first and frame<press.first+press.length then
      for _,button in ipairs(press.buttons) do buttons[button]=true end
    end
  end
  joypad.set(buttons);emu.frameadvance()
end
joypad.set({})
for _,id in ipairs(callbacks) do event.unregisterbyid(id) end
for _,op in ipairs(active) do state("incomplete",op) end
if done and not failure and #active==0 and not pending_dec then
  client.screenshot(out .. "sequence-complete.png");savestate.save(out .. "sequence-complete.State")
  note(string.format("complete frame=%d operations=%d drains=%d writes=%d events=%d",emu.framecount(),identifier,updates,ordinal,event_ordinal))
else note("failed frame=" .. emu.framecount() .. " reason=" .. (failure or "bounded drain window not completed")) end
if pending_dec then cartridge_row("Incomplete",pending_dec) end
note(string.format("startup-boundaries pairs=%d write_hits=%d reverse_completed=%s",dec_identifier,write_hits,tostring(reverse_completed)))
states:close();writes:close();inputs:close();cartridge:close();log:close();client.exit()
