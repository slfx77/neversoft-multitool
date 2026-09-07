-- One source-owned THPS1 level selection before the original setup at211B.
-- No PC/SP/register/ROM/map writes. Native loader and scrolling stay original.
local cfg = dofile(assert(os.getenv("NM_GBC_PROBE_CONFIG")))
local out, bus = cfg.output .. "/", "System Bus"
local log = assert(io.open(out .. "probe.txt", "w"))
local trace = assert(io.open(out .. "level-trace.tsv", "w"))
local names = {"PC","SP","A","B","C","D","E","F","H","L"}
local applied, captured, failed, callbacks = false, false, nil, {}
local function note(s) log:write(s .. "\n"); log:flush() end
local function read(a) return memory.read_u8(a,bus) end
local function dump(path, a, n, domain)
  local values = memory.read_bytes_as_array(a,n,domain)
  local file = assert(io.open(path,"wb"))
  for i=1,n,2048 do file:write(string.char(unpack(values,i,math.min(i+2047,n)))) end
  file:close()
end
local function row(phase)
  local fields,r = {},emu.getregisters()
  for _,name in ipairs(names) do fields[#fields+1]=string.format("%04X",r[name]) end
  trace:write(string.format("%s\t%d\t%d\t%s\t%02X\n",phase,emu.framecount(),
    emu.totalexecutedcycles(),table.concat(fields,"\t"),read(0xC446)));trace:flush()
end
local function capture(stem, phase)
  row(phase)
  client.screenshot(out .. stem .. ".png")
  savestate.save(out .. stem .. ".State",true)
  for _,domain in ipairs({"WRAM","VRAM","OAM","HRAM"}) do
    dump(out .. stem .. "_" .. string.lower(domain) .. ".bin",0,memory.getmemorydomainsize(domain),domain)
  end
  dump(out .. stem .. "_io.bin",0xFF00,256,bus)
end
local function register(address, fn)
  local id=event.onmemoryexecute(function()
    if failed then return end
    local ok,reason=pcall(fn)
    if not ok then failed=tostring(reason);note("callback-error " .. failed) end
  end,address,"nm-thps1-level-" .. string.format("%04X",address),bus)
  assert(id and id~="" and id~="00000000-0000-0000-0000-000000000000","callback unavailable")
  callbacks[#callbacks+1]=id
end
trace:write("phase\tframe\tcore_cycles\t" .. table.concat(names,"\t") .. "\tC446\n")
register(0x211B,function()
  if applied then return end
  for i,value in ipairs(cfg.setup_bytes) do assert(read(0x211B+i-1)==value,"setup fingerprint differs") end
  applied=true
  row("before")
  dump(out .. "before_wram.bin",0,32768,"WRAM")
  local before=read(0xC446)
  memory.write_u8(0xC446,cfg.level,bus)
  assert(read(0xC446)==cfg.level,"selector write did not persist")
  row("injected")
  dump(out .. "injected_wram.bin",0,32768,"WRAM")
  note(string.format("level-selector-override frame=%d address=211B C446=%d->%d",emu.framecount(),before,cfg.level))
end)
register(0x0D52,function()
  if not applied or captured then return end
  assert(read(0xC446)==cfg.level,"native level differs")
  captured=true
  capture(string.format("watch_000001_frame_%06d",emu.framecount()),"initial-loader")
  note("native-level-loader-captured frame=" .. emu.framecount())
end)
client.setscreenshotosd(false)
emu.limitframerate(false);emu.minimizeframeskip(false);client.unpause()
while emu.framecount()<cfg.last_frame and not failed do
  local frame=emu.framecount()
  local buttons={Up=false,Down=false,Left=false,Right=false,A=false,B=false,Start=false,Select=false}
  for _,press in ipairs(cfg.presses) do
    if frame>=press.first and frame<press.first+press.length then
      for _,name in ipairs(press.buttons) do buttons[name]=true end
    end
  end
  joypad.set(buttons);emu.frameadvance()
  frame=emu.framecount()
  if frame>=2700 and (frame%300==0 or frame==cfg.last_frame) then
    capture(string.format("frame_%06d",frame),"frame")
  end
end
for _,id in ipairs(callbacks) do event.unregisterbyid(id) end
assert(not failed,failed)
assert(applied and captured,"bounded run missed native level context")
note("complete frame=" .. emu.framecount())
trace:close();log:close();client.exit()
