-- Runs addon/Spanreed/Spanreed.lua under Lua 5.1 with a stubbed WoW API.
-- Usage: lua5.1 tests/addon/addon_test.lua <repo root> <output SavedVariables file>
local root, outPath = arg[1], arg[2]
local clock = 1764900000
function time() clock = clock + 1; return clock end
local money = 123456
local frames = {}
function CreateFrame()
  local f = { events = {} }
  function f:RegisterEvent(e) self.events[e] = true end
  function f:SetScript(_, fn) self.onEvent = fn end
  frames[#frames + 1] = f
  return f
end
function UnitName() return "Veriwind" end
function GetNormalizedRealmName() return "Horizon" end
function GetRealmName() return "Horizon" end
function GetMoney() return money end
function UnitLevel() return 42 end
function UnitClass() return "Mage", "MAGE" end
function GetRealZoneText() return "Elwynn Forest" end
function GetBuildInfo() return "1.60.1", "71309", "Dec 4 2026", 16001 end
C_Map = { GetBestMapForUnit = function() return 37 end }
C_QuestLog = { GetTitleForQuestID = function(id) return id == 783 and "A Threat Within" or nil end }
function Ambiguate(name) return (name:gsub("%-.*$", "")) end
function ReloadUI() end
function print() end
SlashCmdList = {}

local function load()
  frames = {}
  local chunk = assert(loadfile(root .. "/addon/Spanreed/Spanreed.lua"))
  chunk("Spanreed", {})
  return frames[1]
end
local function fire(f, event, ...) f.onEvent(f, event, ...) end

local failures = 0
local function check(name, ok) if ok then print = print else failures = failures + 1 end io.write((ok and "PASS " or "FAIL ") .. name .. "\n") end

local f = load()
fire(f, "ADDON_LOADED", "SomethingElse")
check("ignores other addons' ADDON_LOADED", SpanreedDB == nil)
fire(f, "ADDON_LOADED", "Spanreed")
fire(f, "PLAYER_LOGIN")
money = money + 500
fire(f, "PLAYER_MONEY")
fire(f, "CHAT_MSG_LOOT", "You receive loot: |cffffffff|Hitem:2589::::::::42:::::::|h[Linen Cloth]|h|rx2.", "Veriwind-Horizon")
fire(f, "CHAT_MSG_LOOT", "Anna receives loot: |cffffffff|Hitem:2589::::::::42:::::::|h[Linen Cloth]|h|r.", "Ixchel-Horizon")
fire(f, "QUEST_ACCEPTED", 5, 783)
fire(f, "PLAYER_LOGOUT")

local ev = SpanreedDB.events
check("records 6 events (other player's loot ignored)", #ev == 6)
check("login carries character and level", ev[1].k == "login" and ev[1].c == "Veriwind-Horizon" and ev[1].level == 42)
check("first login probes the client's APIs", ev[2].k == "probe" and ev[2].build == "71309" and ev[2].interface == 16001
  and ev[2].apis["C_Map.GetBestMapForUnit"] == true and ev[2].apis["GetLootSourceInfo"] == false)
check("money delta is +500", ev[3].k == "money" and ev[3].delta == 500)
check("loot parses item id, name and count", ev[4].k == "loot" and ev[4].item == 2589 and ev[4].name == "Linen Cloth" and ev[4].count == 2)
check("classic QUEST_ACCEPTED signature gives quest id and title", ev[5].quest == 783 and ev[5].title == "A Threat Within")
check("sequence numbers run 1..6", ev[1].seq == 1 and ev[6].seq == 6 and SpanreedDB.nextSeq == 7)

-- WoW-style serializer, so the C# tests can parse what the addon really produces.
local function ser(v, indent, out)
  local t = type(v)
  if t == "string" then out[#out + 1] = string.format("%q", v)
  elseif t == "number" or t == "boolean" then out[#out + 1] = tostring(v)
  elseif t == "table" then
    out[#out + 1] = "{\n"
    local n = #v
    for i = 1, n do out[#out + 1] = indent .. "\t"; ser(v[i], indent .. "\t", out); out[#out + 1] = ", -- [" .. i .. "]\n" end
    local keys = {}
    for k in pairs(v) do if not (type(k) == "number" and k >= 1 and k <= n) then keys[#keys + 1] = k end end
    table.sort(keys, function(a, b) return tostring(a) < tostring(b) end)
    for _, k in ipairs(keys) do
      out[#out + 1] = indent .. "\t[" .. (type(k) == "string" and string.format("%q", k) or tostring(k)) .. "] = "
      ser(v[k], indent .. "\t", out); out[#out + 1] = ",\n"
    end
    out[#out + 1] = indent .. "}"
  end
end
if outPath then
  local out = {}
  out[#out + 1] = "\nSpanreedDB = "
  ser(SpanreedDB, "", out)
  out[#out + 1] = "\n"
  local fh = assert(io.open(outPath, "w")); fh:write(table.concat(out)); fh:close()
end

-- Next session: the client acknowledged up to #3, so the reload drops 1..3.
local id = SpanreedDB.id
SpanreedLink = { ack = { [id] = 3 } }
f = load()
fire(f, "ADDON_LOADED", "Spanreed")
check("ack prunes acknowledged events", #SpanreedDB.events == 3 and SpanreedDB.events[1].seq == 4 and SpanreedDB.acked == 3)
check("install id survives reloads", SpanreedDB.id == id)
fire(f, "PLAYER_LOGIN")
check("numbering continues after prune", SpanreedDB.events[4].seq == 7)
check("the same build is not probed twice", #SpanreedDB.events == 4 and SpanreedDB.events[4].k == "login")
SlashCmdList.SPANREED("probe")
check("/spanreed probe records a fresh probe", #SpanreedDB.events == 5 and SpanreedDB.events[5].k == "probe")
GetBuildInfo = function() return "1.60.2", "71400", "Dec 9 2026", 16002 end
fire(f, "PLAYER_LOGIN")
check("a new game build is probed again", SpanreedDB.events[7].k == "probe" and SpanreedDB.events[7].build == "71400")
SpanreedLink = { ack = { other = 99 } }
f = load()
fire(f, "ADDON_LOADED", "Spanreed")
check("another install's ack is ignored", #SpanreedDB.events == 7)

io.write(failures == 0 and "addon: all passed\n" or ("addon: " .. failures .. " failed\n"))
os.exit(failures == 0 and 0 or 1)
