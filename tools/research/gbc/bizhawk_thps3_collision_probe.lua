-- One bounded native collision case from thps3_collision_cases.py. No ROM,
-- map/dictionary, PC or SP writes. All register/state interventions are logged.
local cfg = dofile(assert(os.getenv("NM_GBC_PROBE_CONFIG")))
local bus, out = "System Bus", cfg.output .. "/"
local log = assert(io.open(out .. "probe.txt", "w"))
local trace = assert(io.open(out .. "collision.tsv", "w"))
local edits = assert(io.open(out .. "interventions.tsv", "w"))
local names = { "PC", "SP", "A", "B", "C", "D", "E", "F", "H", "L" }
local callbacks, applied, level_applied, done, failed = {}, false, false, false, nil
local entry_sp = nil
local function note(s) log:write(s .. "\n"); log:flush() end
local function read(a) return memory.read_u8(a, bus) end
local function hex(a, n)
  local result = {}
  for i=0,n-1 do result[#result+1] = string.format("%02x", read(a+i)) end
  return table.concat(result)
end
local function native_bank()
  return read(0xFF8B) == 2 and hex(0x6695, 16) == cfg.fingerprint
end
local function dump(path, a, n, domain)
  local values = memory.read_bytes_as_array(a, n, domain)
  local file = assert(io.open(path, "wb"))
  for i=1,n,2048 do file:write(string.char(unpack(values, i, math.min(i+2047,n)))) end
  file:close()
end
local function snapshot(phase)
  local r, fields = emu.getregisters(), {}
  for _, name in ipairs(names) do fields[#fields+1] = string.format("%04X", r[name]) end
  trace:write(string.format("%s\t%d\t%d\t%02X\t%s\t%s\t%s\n", phase,
    emu.framecount(), emu.totalexecutedcycles(), read(0xFF8B), table.concat(fields,"\t"),
    hex(0xD7CC, 6), hex(0xD7B9, 7)))
  trace:flush()
  dump(out .. phase .. "_wram.bin", 0, 32768, "WRAM")
  dump(out .. phase .. "_io.bin", 0xFF00, 256, bus)
end
local function edit(kind, key, value)
  local before = kind == "register" and emu.getregister(key) or read(key)
  if kind == "register" then emu.setregister(key, value) else memory.write_u8(key, value, bus) end
  local after = kind == "register" and emu.getregister(key) or read(key)
  assert(after == value, "intervention did not persist")
  edits:write(string.format("%d\t%d\t%s\t%s\t%d\t%d\n", emu.framecount(),
    emu.totalexecutedcycles(), kind, tostring(key), before, after)); edits:flush()
end
local function register(address, action)
  local id = event.onmemoryexecute(function()
    if done or failed then return end
    local ok, reason = pcall(action)
    if not ok then failed=tostring(reason); note("callback-error " .. failed) end
  end, address, "nm-thps3-collision-" .. string.format("%04X", address), bus)
  assert(id and id ~= "" and id ~= "00000000-0000-0000-0000-000000000000", "callback unavailable")
  callbacks[#callbacks+1] = id
end
local function complete()
  snapshot("return")
  done = true
  note("collision-return-observed frame=" .. emu.framecount())
end
trace:write("phase\tframe\tcore_cycles\tbank\t" .. table.concat(names,"\t") .. "\tflagsHex\tanchorHex\n")
edits:write("frame\tcore_cycles\tkind\ttarget\tbefore\tafter\n")
register(0x2E68, function()
  if level_applied then return end
  level_applied=true
  local before = emu.getregister("A")
  edit("register", "A", cfg.level)
  note(string.format("level-selector-override frame=%d address=2E68 A=%d->%d", emu.framecount(), before, cfg.level))
end)
register(cfg.entry, function()
  if applied or not level_applied or not native_bank() then return end
  -- The anchor route is specifically the source-backed 412B -> 6619 caller.
  -- Its first raw query's stack is return663B followed by outer return412E.
  if cfg.kind == "span" then
    local sp = emu.getregister("SP")
    if read(sp) + 256*read(sp+1) ~= 0x663B or read(sp+2) + 256*read(sp+3) ~= 0x412E then return end
  end
  assert(read(0xC9B3) == cfg.level, "wrong loaded descriptor")
  applied=true
  entry_sp=emu.getregister("SP")
  snapshot("before")
  edit("register", "B", math.floor(cfg.x/256)); edit("register", "C", cfg.x%256)
  edit("register", "D", math.floor(cfg.y/256)); edit("register", "E", cfg.y%256)
  if cfg.kind == "mask" then edit("register", "A", cfg.shape) end
  edit("memory", 0xD7D0, cfg.active_plane)
  for address, value in pairs(cfg.canaries) do edit("memory", address, value) end
  snapshot("injected")
  note("collision-input-applied frame=" .. emu.framecount() .. " case=" .. cfg.case_id)
end)
if cfg.kind == "mask" then
  register(0x6684, function()
    if applied and native_bank() and emu.getregister("SP") == entry_sp+2 then complete() end
  end)
else
  register(0x6698, function()
    if applied and native_bank() and emu.getregister("SP") == entry_sp then snapshot("raw") end
  end)
  register(cfg.class_return, function()
    if not applied or not native_bank() or emu.getregister("SP") ~= entry_sp then return end
    if cfg.kind == "span" then snapshot("class") else complete() end
  end)
  if cfg.kind == "span" then
    register(0x584A, function()
      if applied and native_bank() then snapshot("anchor-entry") end
    end)
    register(0x58D7, function()
      if applied and native_bank() then complete() end
    end)
  end
end
client.setscreenshotosd(false)
emu.limitframerate(false); emu.minimizeframeskip(false); client.unpause()
while emu.framecount() < cfg.last_frame and not done and not failed do
  local frame = emu.framecount()
  local buttons = {Up=false,Down=false,Left=false,Right=false,A=false,B=false,Start=false,Select=false}
  for _, press in ipairs(cfg.presses) do
    if frame >= press.first and frame < press.first+press.length then
      for _, name in ipairs(press.buttons) do buttons[name]=true end
    end
  end
  joypad.set(buttons)
  emu.frameadvance()
end
for _, id in ipairs(callbacks) do event.unregisterbyid(id) end
assert(not failed, failed)
assert(level_applied and applied and done, "bounded run missed requested collision return")
note("complete frame=" .. emu.framecount())
trace:close(); edits:close(); log:close()
client.exit()
