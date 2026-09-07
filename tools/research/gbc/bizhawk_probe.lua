-- Bounded GBC observation probe for the vendored BizHawk 2.6.3 / Lua 5.1.
-- Run through run_bizhawk_probe.py; all files and the emulator install are isolated.
local cfg = dofile(assert(os.getenv("NM_GBC_PROBE_CONFIG"), "missing probe config"))
local out = cfg.output .. "/"
local log = assert(io.open(out .. "probe.txt", "w"))
local trace = assert(io.open(out .. "trace.tsv", "w"))
local frames = assert(io.open(out .. "frames.tsv", "w"))
local hits, callback_id = 0, nil
local level_override_hits, level_callback_id = 0, nil
local in_callback = false
local register_names = { "PC", "SP", "A", "B", "C", "D", "E", "F", "H", "L" }

local function write_log(s) log:write(s .. "\n"); log:flush() end
local function registers()
  local result, values = {}, emu.getregisters()
  for _, name in ipairs(register_names) do
    result[#result + 1] = string.format("%04X", values[name] or 0)
  end
  return table.concat(result, "\t")
end
local function observations()
  local values = { registers() }
  for _, address in ipairs(cfg.peek) do
    values[#values + 1] = string.format("%02X", memory.read_u8(address, "System Bus"))
  end
  return table.concat(values, "\t")
end
local function dump(path, address, length, domain)
  local values = memory.read_bytes_as_array(address, length, domain)
  local file = assert(io.open(path, "wb"))
  for first = 1, length, 2048 do
    file:write(string.char(unpack(values, first, math.min(first + 2047, length))))
  end
  file:close()
end
local function capture(watch_hit)
  local frame = emu.framecount()
  local stem = out .. (watch_hit and string.format("watch_%06d_frame_%06d", watch_hit, frame)
    or string.format("frame_%06d", frame))
  client.screenshot(stem .. ".png")
  -- Gambatte exposes neither raw BG nor OBJ palettes as Lua memory domains.
  -- Text savestates retain those named native state arrays without IO writes.
  savestate.save(stem .. ".State", true)
  for _, name in ipairs({ "VRAM", "OAM", "WRAM", "HRAM" }) do
    dump(stem .. "_" .. string.lower(name) .. ".bin", 0,
      memory.getmemorydomainsize(name), name)
  end
  dump(stem .. "_io.bin", 0xFF00, 0x100, "System Bus")
  frames:write(frame .. "\t" .. emu.totalexecutedcycles() .. "\t" .. observations() .. "\n")
  frames:flush()
  write_log("captured frame=" .. frame)
end
local function stop_trace()
  if callback_id then
    local removed = event.unregisterbyid(callback_id)
    write_log("trace-unregister=" .. tostring(removed) .. " hits=" .. hits)
    callback_id = nil
  end
end
local function on_memory()
  if in_callback or hits >= cfg.max_hits then return end
  in_callback = true
  hits = hits + 1
  -- NamedLuaFunction.MemCallback in this build discards all callback arguments.
  -- Only the exact registered address is known; value and flags are unavailable.
  trace:write(string.format("%d\t%d\t%d\t%04X\t%s\n", hits,
    emu.framecount(), emu.totalexecutedcycles(), cfg.watch_address, observations()))
  trace:flush()
  if cfg.capture_on_watch then capture(hits) end
  if cfg.bitmap_selector ~= nil then
    local before = emu.getregister("A")
    emu.setregister("A", cfg.bitmap_selector)
    assert(emu.getregister("A") == cfg.bitmap_selector, "bitmap selector override failed")
    write_log(string.format("selector-override frame=%d address=0D08 A=%d->%d",
      emu.framecount(), before, cfg.bitmap_selector))
  end
  in_callback = false
  if hits >= cfg.max_hits then stop_trace() end
end
local function start_trace()
  if not cfg.watch_kind then return end
  local fn = ({ read = event.onmemoryread, write = event.onmemorywrite,
    execute = event.onmemoryexecute })[cfg.watch_kind]
  callback_id = fn(on_memory, cfg.watch_address, "nm-gbc-bounded-probe", "System Bus")
  assert(callback_id and callback_id ~= "" and
    callback_id ~= "00000000-0000-0000-0000-000000000000", "callback registration unavailable")
  write_log("trace-register=" .. callback_id)
end

local function stop_level_override()
  if level_callback_id then
    local removed = event.unregisterbyid(level_callback_id)
    write_log("level-override-unregister=" .. tostring(removed) .. " hits=" .. level_override_hits)
    level_callback_id = nil
  end
end
local function start_level_override()
  if cfg.level_selector == nil then return end
  -- A distinct one-shot callback permits the observation watch at 2EE7 to
  -- capture the complete source buffers after the native loader has returned.
  level_callback_id = event.onmemoryexecute(function()
    if level_override_hits ~= 0 then return end
    level_override_hits = 1
    local before = emu.getregister("A")
    emu.setregister("A", cfg.level_selector)
    assert(emu.getregister("A") == cfg.level_selector, "level selector override failed")
    write_log(string.format("level-selector-override frame=%d address=2E68 A=%d->%d",
      emu.framecount(), before, cfg.level_selector))
    stop_level_override()
  end, 0x2E68, "nm-gbc-one-level-override", "System Bus")
  assert(level_callback_id and level_callback_id ~= "" and
    level_callback_id ~= "00000000-0000-0000-0000-000000000000", "level callback registration unavailable")
  write_log("level-override-register=" .. level_callback_id)
end

local function main()
  assert(emu.getsystemid() == "GBC" or emu.getsystemid() == "GB", "expected Game Boy core")
  write_log("system=" .. emu.getsystemid() .. " lua=" .. emu.getluacore())
  write_log("rom=" .. gameinfo.getromname() .. " hash=" .. gameinfo.getromhash())
  write_log("board=" .. emu.getboardname())
  local domains = memory.getmemorydomainlist()
  for index = 0, 31 do
    if domains[index] then write_log("domain=" .. domains[index] .. " size=" .. memory.getmemorydomainsize(domains[index])) end
  end
  local header = table.concat(register_names, "\t")
  for _, address in ipairs(cfg.peek) do header = header .. string.format("\tbus_%04X", address) end
  trace:write("hit\tframe\tcore_cycles\tregistered_address\t" .. header .. "\n")
  frames:write("frame\tcore_cycles\t" .. header .. "\n")
  client.setscreenshotosd(false)
  emu.limitframerate(false)
  emu.minimizeframeskip(false)
  client.unpause()
  local initial = emu.framecount()
  write_log("initial-frame=" .. initial)
  start_level_override()
  while emu.framecount() < cfg.last_frame do
    local frame = emu.framecount()
    if frame == cfg.trace_start then start_trace() end
    if frame == cfg.trace_end then stop_trace() end
    local buttons = { Up=false, Down=false, Left=false, Right=false, A=false, B=false, Start=false, Select=false }
    for _, press in ipairs(cfg.presses) do
      if frame >= press.first and frame < press.first + press.length then
        for _, name in ipairs(press.buttons) do buttons[name] = true end
      end
    end
    joypad.set(buttons)
    emu.frameadvance()
    frame = emu.framecount()
    if frame % cfg.capture_every == 0 or frame == cfg.last_frame then capture() end
  end
  stop_trace()
  stop_level_override()
  write_log("complete frame=" .. emu.framecount() .. " hits=" .. hits)
end

-- Lua 5.1 cannot yield across pcall/xpcall, so frameadvance must stay outside them.
-- The launcher's wall timeout and process manifest expose script failures.
main()
trace:close(); frames:close(); log:close()
client.exit()
