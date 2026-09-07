-- Recorded WRAM-only poses and requests, original native assembler/queue/DMA.
local cfg = dofile(assert(os.getenv('NM_GBC_PROBE_CONFIG')))
local out,bus = cfg.output .. '/', 'System Bus'
local log = assert(io.open(out .. 'probe.txt','w'))
local trace = assert(io.open(out .. 'sprite-trace.tsv','w'))
local writes = assert(io.open(out .. 'interventions.tsv','w'))
local names = {'PC','SP','A','B','C','D','E','F','H','L'}
local callbacks,failed = {},nil
local current,started,first_ready,applied,count = 1,nil,nil,false,0
local function note(s) log:write(s .. '\n');log:flush() end
local function read(a) return memory.read_u8(a,bus) end
local function hex(a,n,domain)
  local r={};for i=0,n-1 do r[#r+1]=string.format('%02x',memory.read_u8(a+i,domain or bus)) end
  return table.concat(r)
end
local function regs()
  local r=emu.getregisters();local a={}
  for _,name in ipairs(names) do a[#a+1]=string.format('%04X',r[name]) end
  return table.concat(a,'\t')
end
local function dump(path,a,n,domain)
  local values=memory.read_bytes_as_array(a,n,domain);local f=assert(io.open(path,'wb'))
  for i=1,n,2048 do f:write(string.char(unpack(values,i,math.min(i+2047,n)))) end
  f:close()
end
local function capture(stem,phase)
  trace:write(string.format('%s\t%s\t%d\t%d\t%s\n',cfg.cases[current].id,phase,emu.framecount(),emu.totalexecutedcycles(),regs()));trace:flush()
  client.screenshot(out .. stem .. '.png');savestate.save(out .. stem .. '.State',true)
  for _,domain in ipairs({'WRAM','VRAM','OAM','HRAM'}) do dump(out .. stem .. '_' .. string.lower(domain) .. '.bin',0,memory.getmemorydomainsize(domain),domain) end
  dump(out .. stem .. '_io.bin',0xFF00,256,bus)
end
local function write(a,v)
  local before=read(a)
  if before~=v then
    writes:write(string.format('%d\t%s\t%d\t%04X\t%02X\t%02X\n',count,cfg.cases[current].id,emu.framecount(),a,before,v))
    memory.write_u8(a,v,bus);assert(read(a)==v,'WRAM write failed')
  end
end
local function intervention(phase,fn)
  count=count+1;assert(count<=cfg.maximum_applications,'intervention bound exceeded')
  local stem=string.format('intervention_%04d',count)
  local before=regs();dump(out .. stem .. '_before_wram.bin',0,32768,'WRAM')
  trace:write(string.format('%s\t%s-before\t%d\t%d\t%s\n',cfg.cases[current].id,phase,emu.framecount(),emu.totalexecutedcycles(),before))
  fn()
  dump(out .. stem .. '_after_wram.bin',0,32768,'WRAM');assert(regs()==before,'CPU registers changed')
  trace:write(string.format('%s\t%s-after\t%d\t%d\t%s\n',cfg.cases[current].id,phase,emu.framecount(),emu.totalexecutedcycles(),regs()))
  writes:flush();trace:flush()
end
local function register(address,fn)
  local id=event.onmemoryexecute(function()
    if failed or current>#cfg.cases or emu.framecount()<cfg.start_frame then return end
    local ok,reason=pcall(fn)
    if not ok then failed=tostring(reason);note('callback-error ' .. failed) end
  end,address,'nm-thps1-sprite-' .. string.format('%04X',address),bus)
  assert(id and id~='' and id~='00000000-0000-0000-0000-000000000000','callback unavailable');callbacks[#callbacks+1]=id
end
local function art_matches(case)
  return case.mode<0 or (read(case.object_address+4)==case.frame and hex(0,256,'VRAM')==case.art_hex)
end
trace:write('case\tphase\tframe\tcore_cycles\t' .. table.concat(names,'\t') .. '\n')
writes:write('application\tcase\tframe\taddress\tbefore\tafter\n')
register(0x28B2,function()
  local case=cfg.cases[current]
  started=started or emu.framecount()
  assert(emu.framecount()-started<cfg.maximum_case_frames,'case did not complete within bound')
  if case.mode>=0 then
    intervention('request',function()
      -- Request fields only. Native code chooses source bank, creates its DMA
      -- descriptor, submits it, and assigns the applied frame itself.
      write(0xC433,art_matches(case) and 0 or 1)
      write(0xC434,case.frame);write(0xC435,case.mode)
      for slot=1,3 do write(0xC433+slot*4,0) end
    end)
  end
end)
register(0x02FB,function()
  assert(read(0xC021)==2 and hex(0x02FB,3)=='cd0040','native assembler call changed')
  local case=cfg.cases[current]
  started=started or emu.framecount()
  assert(emu.framecount()-started<cfg.maximum_case_frames,'case did not complete within bound')
  intervention('pose',function()
    for i=0,26 do if 0xC800+i*35~=case.object_address then write(0xC800+i*35,0) end end
    write(0xCBB1,0);write(0xCBD4,0);write(0xC025,1);write(0xC026,1);write(0xC027,0)
    for i=0,34 do
      -- Never force the applied frame for art cases; the original upload
      -- submitter must assign it before the case can pass.
      if not (case.mode>=0 and i==4) then write(case.object_address+i,tonumber(case.object_hex:sub(i*2+1,i*2+2),16)) end
    end
  end)
  applied=true
end)
register(0x02FE,function()
  if not applied then return end
  local case=cfg.cases[current]
  if art_matches(case) then
    assert(hex(0xDE00,#case.expected_oam/2)==case.expected_oam,'native assembled pieces differ')
    if not first_ready then
      first_ready=emu.framecount();capture(case.id .. '_assembled','assembled')
      note('native-ready case=' .. case.id .. ' frame=' .. first_ready)
    end
  else first_ready=nil end
end)
client.setscreenshotosd(false);emu.limitframerate(false);emu.minimizeframeskip(false);client.unpause()
while emu.framecount()<cfg.last_frame and not failed and current<=#cfg.cases do
  local frame=emu.framecount();local buttons={Up=false,Down=false,Left=false,Right=false,A=false,B=false,Start=false,Select=false}
  for _,press in ipairs(cfg.presses) do
    if frame>=press.first and frame<press.first+press.length then for _,name in ipairs(press.buttons) do buttons[name]=true end end
  end
  joypad.set(buttons);emu.frameadvance()
  if first_ready and emu.framecount()>=first_ready+4 then
    local case=cfg.cases[current]
    assert(art_matches(case),'source upload changed before display capture')
    assert(hex(0,#case.expected_oam/2,'OAM')==case.expected_oam,'hardware OAM did not catch up')
    capture(case.id .. '_display','display')
    note('case-complete id=' .. case.id .. ' frame=' .. emu.framecount())
    current=current+1;started=nil;first_ready=nil;applied=false
  end
end
for _,id in ipairs(callbacks) do event.unregisterbyid(id) end
assert(not failed,failed);assert(current==#cfg.cases+1,'bounded run missed cases')
note('complete frame=' .. emu.framecount());trace:close();writes:close();log:close();client.exit()
