-- Private read-only paired observations of original fixed37BE sprite stepping.
-- Inserted before the generic on_memory callback by the private wrapper.
local timeline = assert(io.open(out .. "sprite-timeline.tsv", "w"))
timeline:write("operation\tphase\tframe\tobject\tobject_hex\tbank\t" .. table.concat(register_names,"\t") .. "\n")
local timeline_pending, timeline_operations = nil, 0
local timeline_callbacks = {}
local function timeline_record(phase,address)
  local bytes={}
  for n=0,26 do bytes[#bytes+1]=string.format("%02X",memory.read_u8(address+n,"System Bus")) end
  timeline:write(string.format("%d\t%s\t%d\t%04X\t%s\t%02X\t%s\n",timeline_operations,phase,
    emu.framecount(),address,table.concat(bytes),memory.read_u8(0xFF8B,"System Bus"),registers()))
  timeline:flush()
  dump(string.format("%stimeline_%06d_%s_bus.bin",out,timeline_operations,phase),0xC000,0x2000,"System Bus")
end
local function timeline_before()
  assert(timeline_pending==nil,"nested timeline step")
  local address=emu.getregister("H")*256+emu.getregister("L")
  assert(address>=0xD4BA and address<=0xD64F and (address-0xD4BA)%27==0,"unexpected object")
  timeline_operations=timeline_operations+1
  timeline_pending=address
  timeline_record("before",address)
end
local function timeline_after()
  if timeline_pending==nil then return end
  timeline_record("after",timeline_pending)
  timeline_pending=nil
end
for _,address in ipairs({0x3819,0x3837,0x384A}) do
  local id=event.onmemoryexecute(timeline_after,address,"nm-thps3-sprite-return","System Bus")
  assert(id and id~="" and id~="00000000-0000-0000-0000-000000000000")
  timeline_callbacks[#timeline_callbacks+1]=id
end
local function timeline_finish()
  assert(timeline_pending==nil,"unpaired timeline step")
  for _,id in ipairs(timeline_callbacks) do event.unregisterbyid(id) end
  timeline:close()
  write_log(string.format("sprite-timeline-complete operations=%d",timeline_operations))
end
