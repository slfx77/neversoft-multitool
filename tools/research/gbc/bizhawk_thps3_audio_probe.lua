-- One source-owned selector40 -> bank3D streamed-wave slot6 intervention.
-- Exact source instruction callbacks retain A before writes; no callback-value
-- or masked wave-RAM read is treated as a raw register event.
local cfg = dofile(assert(os.getenv("NM_GBC_PROBE_CONFIG")))
local bus, out = "System Bus", cfg.output .. "/"
local log = assert(io.open(out .. "probe.txt", "w"))
local states = assert(io.open(out .. "wave-states.tsv", "w"))
local writes = assert(io.open(out .. "wave-writes.tsv", "w"))
local callbacks = {}
local applied, queued, started, initialized, done, failure = false, false, false, false, false, nil
local block, ordinal = 0, 0
local function read(address) return memory.read_u8(address, bus) end
local function hex(address, count)
  local values = {}
  for i=0,count-1 do values[#values+1] = string.format("%02x", read(address+i)) end
  return table.concat(values)
end
local function word(address) return read(address) + 256*read(address+1) end
local function note(value) log:write(value .. "\n"); log:flush() end
local function native_driver()
  return read(0xFF8B) == 0x3D and hex(0x4000, 16) == cfg.fingerprint
end
local function state(phase)
  local r = emu.getregisters()
  states:write(string.format("%s\t%d\t%d\t%d\t%d\t%02X\t%04X\t%04X\t%s\t%s\t%s\t%02X\n",
    phase, block, ordinal, emu.framecount(), emu.totalexecutedcycles(), read(0xFF8B),
    r.PC, r.SP, hex(0xC467, 8), hex(0xFF04, 4), hex(0xFF4D, 1), read(0xFF25)))
  states:flush()
end
local function register(address, action)
  local id = event.onmemoryexecute(function()
    if done or failure then return end
    local ok, reason = pcall(action)
    if not ok then failure=tostring(reason); note("callback-error " .. failure) end
  end, address, "nm-thps3-wave-" .. string.format("%04X", address), bus)
  assert(id and id ~= "" and id ~= "00000000-0000-0000-0000-000000000000", "callback unavailable")
  callbacks[#callbacks+1] = id
end
states:write("phase\tblock\twrite_ordinal\tframe\tcore_cycles\tbank\tPC\tSP\tstate_hex\ttimer_backing_hex\tkey1_backing_hex\trouting_hex\n")
writes:write("ordinal\tblock\tframe\tcore_cycles\tbank\tPC\tinstruction_hex\tregister\tA_before_write\n")
register(0x21EA, function()
  if applied or emu.framecount() < 120 then return end
  applied=true
  local before = emu.getregister("A")
  note(string.format("selector-override frame=%d address=21EA A=%d->%d gates=%s",
    emu.framecount(), before, cfg.selector, hex(0xC974, 2)))
  emu.setregister("A", cfg.selector)
  assert(emu.getregister("A") == cfg.selector, "selector change did not persist")
end)
register(0x21C6, function()
  if not applied or queued then return end
  local r = emu.getregisters()
  if r.B == 0x81 and r.C == cfg.stream then
    queued=true
    note("source-request-queued frame=" .. emu.framecount() .. " B=81 C=" .. r.C)
  end
end)
register(0x476C, function()
  if not queued or started or not native_driver() then return end
  local r = emu.getregisters()
  assert(r.A == cfg.bank and r.H*256+r.L == cfg.address and r.B*256+r.C == cfg.blocks,
    "native stream initialization differs from source descriptor")
  started=true
  state("before-setup")
end)
register(0x47A2, function()
  if not started or initialized or not native_driver() then return end
  initialized=true
  assert(word(0xC467) == cfg.blocks and read(0xC46A) == cfg.bank and word(0xC46B) == cfg.address,
    "native setup state differs")
  state("setup-complete")
end)
register(0x0983, function()
  if not initialized then return end
  block=block+1
  assert(block <= cfg.blocks, "native block bound exceeded")
  assert(read(0xC46A) == cfg.bank and word(0xC46B) == cfg.address+(block-1)*16,
    "native block source differs")
  assert(word(0xC467) == cfg.blocks-block, "native decremented block count differs")
  state("block-before")
end)
register(0x09EC, function()
  if initialized and block > 0 then state("register-block-complete") end
end)
register(0x09FD, function()
  if not initialized or block == 0 then return end
  state("timer-complete")
  if word(0xC467) == 0 then
    assert(block == cfg.blocks and read(0xC469) == 0 and read(0xC46E) == 0, "native stream did not finish")
    done=true
    note("stream-complete frame=" .. emu.framecount() .. " blocks=" .. block .. " writes=" .. ordinal)
  end
end)
for _, site in ipairs(cfg.write_sites) do
  local address, source_hex, opcode, literal = site.address, site.source_hex, site.opcode, site.literal
  register(address, function()
    if not started or (address >= 0x4000 and (initialized or not native_driver())) then return end
    if address < 0x4000 and (not initialized or block == 0) then return end
    local r = emu.getregisters()
    assert(r.PC == address and hex(address, #source_hex/2) == source_hex, "native write instruction changed")
    local target = opcode == 0xE0 and 0xFF00+literal or opcode == 0xE2 and 0xFF00+r.C
      or opcode == 0x12 and r.D*256+r.E or opcode == 0x77 and r.H*256+r.L
    assert(target, "unsupported exact write site")
    if not ((target >= 0xFF10 and target <= 0xFF26) or (target >= 0xFF30 and target <= 0xFF3F)) then return end
    ordinal=ordinal+1; assert(ordinal <= 8192, "register event bound exceeded")
    writes:write(string.format("%d\t%d\t%d\t%d\t%02X\t%04X\t%s\t%04X\t%02X\n",
      ordinal, block, emu.framecount(), emu.totalexecutedcycles(), read(0xFF8B), address, source_hex, target, r.A))
    writes:flush()
  end)
end
client.setscreenshotosd(false)
emu.limitframerate(false); emu.minimizeframeskip(false); client.unpause()
while emu.framecount() < cfg.last_frame and not done and not failure do
  local frame = emu.framecount()
  joypad.set({ Start = frame >= 1200 and frame < 1208 })
  emu.frameadvance()
end
joypad.set({})
for _, id in ipairs(callbacks) do event.unregisterbyid(id) end
if done and not failure then
  client.screenshot(out .. "stream-complete.png")
  savestate.save(out .. "stream-complete.State")
  note("complete frame=" .. emu.framecount())
else note("failed frame=" .. emu.framecount() .. " reason=" .. (failure or "required stream not observed")) end
states:close(); writes:close(); log:close()
client.exit()
