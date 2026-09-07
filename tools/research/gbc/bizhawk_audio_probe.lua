-- Bounded THPS1/2 native driver oracle. No ROM patch, PC change, or clock estimate.
local cfg = dofile(assert(os.getenv("NM_GBC_PROBE_CONFIG"), "missing probe config"))
local out, bus = cfg.output .. "/", "System Bus"
local log = assert(io.open(out .. "probe.txt", "w"))
local drains = assert(io.open(out .. "drains.tsv", "w"))
local writes = assert(io.open(out .. "register-writes.tsv", "w"))
local selectors = assert(io.open(out .. "selector-observations.tsv", "w"))
local restores = assert(io.open(out .. "restorations.tsv", "w"))
local callbacks = {}
local drain_count, write_count, active = 0, 0, nil
local music_applied, effect_applied, overlap, restored = false, false, false, false
local applying = false
local callback_failure = nil

local function note(value) log:write(value .. "\n"); log:flush() end
local function read(address) return memory.read_u8(address, bus) end
local function hex(address, length)
  local value = {}
  for i = 0, length - 1 do value[#value+1] = string.format("%02x", read(address+i)) end
  return table.concat(value)
end
local function bank()
  local signature = hex(0x6000, 16)
  for number, expected in pairs(cfg.fingerprints) do
    if signature == expected then return number, signature end
  end
  return nil, signature
end
local function registers()
  local r = emu.getregisters()
  return r, (r.D or 0)*256+(r.E or 0)
end
local function is_active(address) return read(address) >= 128 end
local function effect_address(index) return cfg.state+0x18+index*0x21 end
local function music_address(index) return cfg.state+0x9C+index*0x21 end
local function snapshot(kind, id, first_write, current_bank)
  local r = registers()
  drains:write(string.format("%s\t%d\t%d\t%d\t%d\t%d\t%d\t%d\t%04X\t%04X\t%s\n",
    kind, id, emu.framecount(), emu.totalexecutedcycles(), current_bank,
    read(cfg.selected_bank), first_write, write_count, r.PC, r.SP, hex(cfg.state, 0x120)))
  drains:flush()
end
local function register(kind, address, fn)
  local method = kind == "execute" and event.onmemoryexecute or event.onmemorywrite
  local id = method(function()
    if callback_failure then return end
    -- BizHawk can swallow a callback exception and keep advancing frames. These
    -- callbacks never yield, so pcall is legal here and lets the outer loop fail.
    local ok, reason = pcall(fn)
    if not ok then
      callback_failure = tostring(reason)
      note("callback-error address=" .. string.format("%04X", address) .. " reason=" .. callback_failure)
    end
  end, address, "nm-audio-" .. kind .. "-" .. string.format("%04X", address), bus)
  assert(id and id ~= "" and id ~= "00000000-0000-0000-0000-000000000000", "callback unavailable")
  callbacks[#callbacks+1] = id
end
local function source_request(address, value, label)
  local before = read(address)
  applying = true
  memory.write_u8(address, value, bus)
  applying = false
  assert(read(address) == value, "request write did not persist")
  note(string.format("intervention-write frame=%d cycles=%d address=%04X before=%02X after=%02X purpose=%s",
    emu.framecount(), emu.totalexecutedcycles(), address, before, value, label))
end
local function start_drain()
  local current_bank = bank()
  if not current_bank then return end
  -- An interrupt can enqueue work after an initially empty 4002 entry. Keep
  -- every entry throughout the bounded injected-effect window so its exact
  -- restoration transition cannot disappear into an unpaired drain0 interval.
  if read(cfg.state+0x12) == 0 and read(cfg.state+0x13) == 0
    and not (effect_applied and not restored) then return end
  assert(active == nil, "nested audio drain")
  drain_count = drain_count+1
  assert(drain_count <= cfg.max_drains, "drain bound")
  active = { id=drain_count, first_write=write_count+1 }
  snapshot("before", active.id, active.first_write, current_bank)
end
local function complete_drain()
  if emu.getregister("A") ~= 0 then return end
  local current_bank = bank()
  if not current_bank then return end
  if active then
    snapshot("after", active.id, active.first_write, current_bank)
    active = nil
    if effect_applied and not overlap and read(cfg.state+2)%128 == cfg.effect_slot then
      for index = 0, 3 do
        if is_active(effect_address(index)) and is_active(music_address(index)) then
          overlap = true
          note("effect-overlap-observed frame=" .. emu.framecount() .. " channel=" .. index)
          break
        end
      end
    end
    if not music_applied and emu.framecount() >= cfg.music_frame then
      -- These are the exact selector output bytes. Bank hardware is restored
      -- by the original next VBlank; no mapper or CPU register is changed here.
      source_request(cfg.selected_music, cfg.music_slot, "music-game-mirror")
      source_request(cfg.state+1, cfg.music_slot, "music-pending-selector")
      source_request(cfg.selected_bank, cfg.music_bank, "music-selected-bank-shadow")
      music_applied = true
      note("music-request-applied frame=" .. emu.framecount() .. " source-equivalent-selector-writes=true")
    elseif music_applied and not effect_applied and emu.framecount() >= cfg.effect_frame
      and is_active(music_address(1)) and not is_active(effect_address(1)) then
      source_request(cfg.state+2, cfg.effect_slot, "accepted-effect-pending-selector-priority-gate-bypassed")
      effect_applied = true
      note("effect-request-applied frame=" .. emu.framecount() .. " priority-and-repeat-gate-bypassed=true")
    end
  end
end
local function observe_write(site)
  local current_bank, signature = bank()
  if not current_bank then return end
  local r = registers()
  assert(r.PC == site.address, "execute callback PC differs from registered instruction")
  assert(hex(site.address, #site.source_hex/2) == site.source_hex, "write instruction bytes differ")
  local address = 0xFF00+(site.opcode == 0xE0 and site.literal or r.C)
  if not ((address >= 0xFF10 and address <= 0xFF26) or (address >= 0xFF30 and address <= 0xFF3F)) then return end
  write_count = write_count+1
  assert(write_count <= cfg.max_writes, "register write bound")
  -- Executed-instruction callback precedes LDH; A is the source register. The
  -- memory-write callback arguments are unavailable in this BizHawk build.
  writes:write(string.format("%d\t%d\t%d\t%d\t%d\t%d\t%04X\t%s\t%04X\t%02X\t%02X\t%s\n",
    write_count, active and active.id or 0, emu.framecount(), emu.totalexecutedcycles(),
    current_bank, read(cfg.selected_bank), site.address, site.source_hex, address, r.A,
    read(address), signature))
  writes:flush()
end
local function observe_restoration()
  local current_bank = bank()
  if not current_bank then return end
  local r, de = registers()
  if de < effect_address(0) or de > effect_address(3) or (de-effect_address(0))%0x21 ~= 0 then return end
  local channel = (de-effect_address(0))/0x21
  if read(cfg.state+0x16) ~= 0 then return end
  local value = read(music_address(channel))
  restores:write(string.format("%d\t%d\t%d\t%d\t%d\t%04X\t%02X\t%s\n",
    active and active.id or 0, emu.framecount(), emu.totalexecutedcycles(), current_bank,
    channel, r.PC, value, hex(cfg.state, 0x120)))
  restores:flush()
  if overlap and channel == 1 and not restored and (value == 0x9B or value == 0xAB or value == 0xC1) then
    restored = true
    note("effect-restoration-observed frame=" .. emu.framecount() .. " flags=" .. string.format("%02X", value))
  end
end
local function main()
  note("profile=" .. cfg.id .. " register-values=CPU-A-before-source-LDH-instruction")
  drains:write("kind\tdrain\tframe\tcore_cycles\tactual_bank\tbank_shadow\tfirst_write\tlast_write\tPC\tSP\tstate_hex\n")
  writes:write("ordinal\tdrain\tframe\tcore_cycles\tactual_bank\tbank_shadow\tPC\tinstruction_hex\tregister\tA_before_LDH\tbus_before_masked\tbank_fingerprint\n")
  selectors:write("frame\tcore_cycles\tdrain\taddress\tPC\tA_sample\tbus_sample\tintervention\n")
  restores:write("drain\tframe\tcore_cycles\tactual_bank\tchannel\tPC\tmusic_flags\tstate_hex\n")
  register("execute", 0x4002, start_drain)
  register("execute", 0x405D+cfg.delta, complete_drain)
  register("execute", 0x48C2+cfg.delta, observe_restoration)
  for _, site in ipairs(cfg.write_sites) do
    local current = site
    register("execute", current.address, function() observe_write(current) end)
  end
  for _, address in ipairs({cfg.state+1, cfg.state+2, cfg.selected_music, cfg.selected_bank}) do
    local current = address
    register("write", current, function()
      local r = registers()
      selectors:write(string.format("%d\t%d\t%d\t%04X\t%04X\t%02X\t%02X\t%s\n",
        emu.framecount(), emu.totalexecutedcycles(), active and active.id or 0, current,
        r.PC, r.A, read(current), tostring(applying)))
      selectors:flush()
    end)
  end
  emu.limitframerate(false)
  client.setscreenshotosd(false)
  client.unpause()
  while emu.framecount() < cfg.last_frame and not callback_failure do
    joypad.set({Up=false,Down=false,Left=false,Right=false,A=false,B=false,Start=false,Select=false})
    emu.frameadvance()
    if emu.framecount()%cfg.capture_every == 0 or emu.framecount() == cfg.last_frame then
      client.screenshot(out .. string.format("frame_%06d.png", emu.framecount()))
      note("progress frame=" .. emu.framecount() .. " drains=" .. drain_count .. " writes=" .. write_count)
    end
  end
  for _, id in ipairs(callbacks) do assert(event.unregisterbyid(id), "callback cleanup failed") end
  note((callback_failure and "failed" or "complete") .. " frame=" .. emu.framecount() .. " drains=" .. drain_count .. " writes=" .. write_count)
end
main()
drains:close(); writes:close(); selectors:close(); restores:close(); log:close()
client.exit()
