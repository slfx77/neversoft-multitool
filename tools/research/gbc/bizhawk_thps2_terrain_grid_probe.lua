-- Original group-0 terrain queries after one explicit source-owned stage selection.
local cfg=dofile(assert(os.getenv("NM_GBC_PROBE_CONFIG")))
local bus,out="System Bus",cfg.output .. "/"
local log=assert(io.open(out .. "probe.txt","w"))
local trace=assert(io.open(out .. "terrain-grid.tsv","w"))
local ids,active,failure={},nil,nil
local count,selected=0,false
local function read(a) return memory.read_u8(a,bus) end
local function word(a) return read(a)+256*read(a+1) end
local function hex(a,n)
  local values={}
  for i=0,n-1 do values[#values+1]=string.format("%02x",read(a+i)) end
  return table.concat(values)
end
local function note(s) log:write(s .. "\n");log:flush() end
local function row(kind)
  local r=emu.getregisters()
  trace:write(string.format("%d\t%s\t%d\t%d\t%04X\t%04X\t%04X\t%02X%02X%02X%02X%02X%02X%02X%02X\t%s\t%s\t%s\n",
    count,kind,emu.framecount(),emu.totalexecutedcycles(),active.caller,r.PC,r.SP,
    r.A,r.F,r.B,r.C,r.D,r.E,r.H,r.L,hex(0xC000,4096),hex(0xFF00,256),hex(0x4000,32)))
  trace:flush()
end
local function register(address,fn)
  local id=event.onmemoryexecute(function()
    if failure then return end
    local ok,reason=pcall(fn)
    if not ok then failure=tostring(reason);note("callback-error " .. failure) end
  end,address,"nm-thps2-terrain-grid-" .. address,bus)
  assert(id and id~="" and id~="00000000-0000-0000-0000-000000000000")
  ids[#ids+1]=id
end
local function start_queries()
  register(0x2E0D,function()
    local r=emu.getregisters()
    assert(not active,"nested terrain query")
    assert(read(0xC5F2)==0 and read(0xC5F5)==0 and read(0xC5F6)==1,"unexpected source stage")
    count=count+1;assert(count<=4096,"query bound")
    active={caller=word(r.SP),sp=r.SP}
    row("before")
  end)
  register(0x2E63,function()
    if not active then return end
    assert(emu.getregister("SP")==active.sp,"unexpected return stack")
    row("after");active=nil
  end)
end
trace:write("index\tkind\tframe\tcore_cycles\tcaller\tPC\tSP\tAFBCDEHL\tfixed_hex\tio_hex\tmapped_bank_prefix\n")
assert(emu.getsystemid()=="GBC" or emu.getsystemid()=="GB")
register(0x1C45,function()
  if selected then return end
  note("selector-before " .. hex(0xC5F2,1) .. "," .. hex(0xC5F5,2))
  memory.write_u8(0xC5F2,0,bus)
  memory.write_u8(0xC5F5,0,bus)
  memory.write_u8(0xC5F6,1,bus)
  selected=true
  note("selector-after 0,0,1 at1C45 frame=" .. emu.framecount())
end)
client.setscreenshotosd(false);emu.limitframerate(false);emu.minimizeframeskip(false);client.unpause()
while emu.framecount()<cfg.last_frame do
  local frame=emu.framecount()
  if frame==3180 then start_queries() end
  local buttons={Up=false,Down=false,Left=false,Right=false,A=false,B=false,Start=false,Select=false}
  for _,press in ipairs(cfg.presses) do
    if frame>=press.first and frame<press.first+press.length then
      for _,name in ipairs(press.buttons) do buttons[name]=true end
    end
  end
  joypad.set(buttons);emu.frameadvance()
  assert(not failure,failure)
end
assert(selected and not active,"missing selector or incomplete query")
for _,id in ipairs(ids) do assert(event.unregisterbyid(id)) end
note("complete frame=" .. emu.framecount() .. " calls=" .. count)
trace:close();log:close();client.exit()
