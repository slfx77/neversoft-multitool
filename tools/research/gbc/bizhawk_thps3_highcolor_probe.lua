-- Fixed-ROM loader and scanline palette observation, with one optional C selector.
local cfg = dofile(assert(os.getenv('NM_GBC_PROBE_CONFIG')))
local out = cfg.output .. '/'
local log = assert(io.open(out .. 'probe.txt', 'w'))
local trace = assert(io.open(out .. 'palette.tsv', 'w'))
local callbacks, failure, guard = {}, nil, false
local selected, loaded, chunk_count, write_count = false, false, 0, 0
local function say(s) log:write(s .. '\n'); log:flush() end
local function dump(stem, address, count, domain)
  local bytes = memory.read_bytes_as_array(address, count, domain)
  local file = assert(io.open(out .. stem .. '.bin', 'wb'))
  for first=1,count,2048 do file:write(string.char(unpack(bytes,first,math.min(first+2047,count)))) end
  file:close()
end
local function capture(stem)
  client.screenshot(out .. stem .. '.png')
  savestate.save(out .. stem .. '.State', true)
  for _, domain in ipairs({'VRAM','OAM','WRAM','HRAM'}) do
    dump(stem .. '_' .. string.lower(domain),0,memory.getmemorydomainsize(domain),domain)
  end
  dump(stem .. '_io',0xFF00,256,'System Bus')
  dump(stem .. '_palette-stream',0xC9E5,4608,'System Bus')
end
local function watch(address, fn)
  local id=event.onmemoryexecute(function()
    if guard or failure then return end
    guard=true
    local ok,err=pcall(fn)
    if not ok then failure=tostring(err); say('callback-error '..failure) end
    guard=false
  end,address,'nm-thps3-highcolor-'..address,'System Bus')
  assert(id and id~='' and id~='00000000-0000-0000-0000-000000000000')
  callbacks[#callbacks+1]=id
end
local function main()
  client.setscreenshotosd(false)
  emu.limitframerate(false)
  emu.minimizeframeskip(false)
  client.unpause()
  trace:write('frame\tcore_cycles\tchunk\tSP\tC\tBGPI_bus\tLY_bus\tSTAT_bus\n')
  watch(0x1E90,function()
    assert(not selected,'Unexpected second picture call')
    selected=true
    assert(emu.getregister('C')==0,'Unexpected natural title selector')
    assert(emu.getregister('D')==255 and emu.getregister('E')==255)
    say('native-loader frame='..emu.framecount()..' C=0')
    if cfg.selector~=0 then
      emu.setregister('C',cfg.selector)
      assert(emu.getregister('C')==cfg.selector)
      say('selector-override frame='..emu.framecount()..' C=0->'..cfg.selector)
    end
  end)
  watch(0x1F08,function()
    if not loaded then
      assert(selected and memory.read_u8(0xC979,'System Bus')==cfg.selector)
      loaded=true; capture('loaded'); say('loaded frame='..emu.framecount())
    end
  end)
  watch(0x1F24,function()
    if emu.framecount()~=cfg.trace_frame then return end
    chunk_count=chunk_count+1; assert(chunk_count<=160)
    trace:write(string.format('%d\t%d\t%d\t%04X\t%02X\t%02X\t%02X\t%02X\n',
      emu.framecount(),emu.totalexecutedcycles(),chunk_count-1,emu.getregister('SP'),emu.getregister('C'),
      memory.read_u8(0xFF68,'System Bus'),memory.read_u8(0xFF44,'System Bus'),memory.read_u8(0xFF41,'System Bus')))
    trace:flush()
  end)
  watch(0x1F2D,function()
    if emu.framecount()~=cfg.trace_frame or write_count>=8 then return end
    write_count=write_count+1
    savestate.save(out..string.format('write_%02d.State',write_count-1),true)
  end)
  while emu.framecount()<cfg.last_frame do
    if failure then error(failure) end
    joypad.set({Up=false,Down=false,Left=false,Right=false,A=false,B=false,Start=false,Select=false})
    emu.frameadvance()
    local frame=emu.framecount()
    if frame>=720 and frame%120==0 then capture(string.format('frame_%06d',frame)) end
  end
  if failure then error(failure) end
  assert(selected and loaded and chunk_count>100 and write_count==8)
  for _,id in ipairs(callbacks) do event.unregisterbyid(id) end
  say('complete frame='..emu.framecount()..' chunks='..chunk_count..' write-states='..write_count)
end
main()
trace:close();log:close();client.exit()
