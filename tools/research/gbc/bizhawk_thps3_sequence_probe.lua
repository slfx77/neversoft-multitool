-- Exact bank3F primary/secondary/update boundaries and untimed APU write oracle.
local cfg = dofile(assert(os.getenv("NM_GBC_PROBE_CONFIG")))
local bus, out = "System Bus", cfg.output .. "/"
local log = assert(io.open(out .. "probe.txt", "w"))
local states = assert(io.open(out .. "sequence-states.tsv", "w"))
local writes = assert(io.open(out .. "sequence-writes.tsv", "w"))
local requests = assert(io.open(out .. "sequence-requests.tsv", "w"))
local callbacks, active = {}, {}
local failure, done, applied, queued, accepted, restored = nil, false, false, false, false, false
local identifier, ordinal, updates, effect_updates = 0, 0, 0, 0
local capture_started = false
local function read(address) return memory.read_u8(address, bus) end
local function word(address) return read(address) + 256*read(address+1) end
local function hex(address, count)
  local values = {}
  for i=0,count-1 do values[#values+1]=string.format("%02x",read(address+i)) end
  return table.concat(values)
end
local function note(value) log:write(value .. "\n"); log:flush() end
local function bank3f() return read(0xFF8B)==0x3F and hex(0x4000,16)==cfg.fingerprint end
local function register_hex(r)
  return string.format("%02x%02x%02x%02x%02x%02x%02x%02x",r.A,r.F,r.B,r.C,r.D,r.E,r.H,r.L)
end
local function state(kind, operation)
  local r=emu.getregisters()
  states:write(string.format("%s\t%d\t%s\t%d\t%d\t%02X\t%04X\t%04X\t%04X\t%d\t%d\t%s\t%s\t%s\t%02X\n",
    kind,operation.id,operation.phase,emu.framecount(),emu.totalexecutedcycles(),read(0xFF8B),r.SP,r.PC,
    operation.return_pc,#active,ordinal,hex(0xC400,111),register_hex(r),hex(0xC974,43),read(0xFF25)))
  states:flush()
end
local function register(address,action)
  local id=event.onmemoryexecute(function()
    if done or failure then return end
    local ok,reason=pcall(action)
    if not ok then failure=tostring(reason); note("callback-error " .. failure) end
  end,address,"nm-thps3-sequence-" .. string.format("%04X",address),bus)
  assert(id and id~="" and id~="00000000-0000-0000-0000-000000000000","callback unavailable")
  callbacks[#callbacks+1]=id
end
states:write("kind\toperation\tphase\tframe\tcore_cycles\tbank\tSP\tPC\treturn_PC\tdepth\twrite_ordinal\tstate_hex\tAFBCDEHL_hex\tcontext_hex\trouting_hex\n")
writes:write("ordinal\toperation\tphase\tframe\tcore_cycles\tbank\tPC\tinstruction_hex\tregister\tA_before_write\n")
requests:write("kind\tframe\tA_before\tA_after\tB\tC\tcontext_hex\n")
register(0x21EA,function()
  local r=emu.getregisters()
  local after=r.A
  if cfg.effect and not applied and emu.framecount()>=1500 then
    applied=true; after=23
    assert(read(0xC974)~=0,"original effect enable gate is disabled")
    emu.setregister("A",after)
    assert(emu.getregister("A")==after,"selector intervention did not persist")
    note(string.format("selector-override frame=%d A=%d->23 context=%s",emu.framecount(),r.A,hex(0xC974,43)))
  end
  requests:write(string.format("selector\t%d\t%d\t%d\t%d\t%d\t%s\n",emu.framecount(),r.A,after,r.B,r.C,hex(0xC974,43)))
  requests:flush()
end)
register(0x21C6,function()
  local r=emu.getregisters()
  if applied and r.B==1 and r.C==2 then queued=true end
  requests:write(string.format("queue\t%d\t%d\t%d\t%d\t%d\t%s\n",emu.framecount(),r.A,r.A,r.B,r.C,hex(0xC974,43)))
  requests:flush()
end)
for _,entry in ipairs({{0x4000,"Primary",0x4877},{0x4003,"Secondary",0x48D9},{0x4006,"Update",0x4753}}) do
  local address,phase,finish=entry[1],entry[2],entry[3]
  register(address,function()
    if emu.framecount()<cfg.start_frame or not bank3f() then return end
    capture_started=true
    local r=emu.getregisters()
    identifier=identifier+1; assert(identifier<=1200,"operation bound exceeded")
    local operation={id=identifier,phase=phase,sp=r.SP,return_pc=word(r.SP),selector=r.E}
    active[#active+1]=operation
    state("before",operation)
  end)
  register(finish,function()
    if not capture_started or not bank3f() then return end
    local operation=active[#active]
    assert(operation and operation.phase==phase and operation.sp==emu.getregister("SP"),"unpaired native sequence return")
    state("after",operation)
    active[#active]=nil
    if phase=="Secondary" and queued and operation.selector==2 and word(0xC458)==cfg.effect_pattern and read(0xC45F)==0x17 then
      accepted=true; note("effect-accepted frame=" .. emu.framecount())
    end
    if phase=="Update" then
      updates=updates+1
      if accepted then
        effect_updates=effect_updates+1
        if not restored and read(0xC45F)==0xFF then
          restored=true; note("effect-restored frame=" .. emu.framecount() .. " update=" .. effect_updates)
        end
      end
      if #active==0 and ((not cfg.effect and updates>=500) or (accepted and restored and effect_updates>=120)) then done=true end
    end
  end)
end
for _,site in ipairs(cfg.write_sites) do
  local address,opcode,literal,source_hex=site.address,site.opcode,site.literal,site.source_hex
  register(address,function()
    if not capture_started or not bank3f() then return end
    local r=emu.getregisters()
    assert(r.PC==address and hex(address,#source_hex/2)==source_hex,"APU write source changed")
    local target=opcode==0xE0 and 0xFF00+literal or opcode==0xE2 and 0xFF00+r.C
      or opcode==0x12 and r.D*256+r.E or opcode==0x77 and r.H*256+r.L
    if not ((target>=0xFF10 and target<=0xFF26) or (target>=0xFF30 and target<=0xFF3F)) then return end
    local operation=active[#active]
    ordinal=ordinal+1; assert(ordinal<=32768,"APU event bound exceeded")
    writes:write(string.format("%d\t%d\t%s\t%d\t%d\t%02X\t%04X\t%s\t%04X\t%02X\n",
      ordinal,operation and operation.id or 0,operation and operation.phase or "Outside",emu.framecount(),
      emu.totalexecutedcycles(),read(0xFF8B),address,source_hex,target,r.A))
    writes:flush()
  end)
end
client.setscreenshotosd(false)
emu.limitframerate(false); emu.minimizeframeskip(false); client.unpause()
while emu.framecount()<cfg.last_frame and not done and not failure do
  local frame=emu.framecount()
  joypad.set({Start=frame>=1200 and frame<1208,A=cfg.effect and frame>=1500 and frame<1508})
  emu.frameadvance()
end
joypad.set({})
for _,id in ipairs(callbacks) do event.unregisterbyid(id) end
if done and not failure and #active==0 then
  client.screenshot(out .. "sequence-complete.png")
  savestate.save(out .. "sequence-complete.State")
  note(string.format("complete frame=%d operations=%d updates=%d writes=%d effect=%s restored=%s",
    emu.framecount(),identifier,updates,ordinal,tostring(accepted),tostring(restored)))
else note("failed frame=" .. emu.framecount() .. " reason=" .. (failure or "required sequence window not observed")) end
states:close(); writes:close(); requests:close(); log:close()
client.exit()
