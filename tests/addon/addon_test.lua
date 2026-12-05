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
-- Units the catalog sees. "player" stays the default for every stub.
local units = {}
function UnitName(unit) return units[unit] and units[unit].name or "Veriwind" end
function UnitGUID(unit) if units[unit] then return units[unit].guid end return unit == "player" and "Player-4372-0ABCDEF0" or nil end
function UnitClassification(unit) return units[unit] and units[unit].class or "normal" end
function UnitCreatureType(unit) return units[unit] and units[unit].ctype or "Humanoid" end
function UnitReaction(unit) return units[unit] and units[unit].reaction or 4 end
function UnitPlayerControlled(unit) return units[unit] and units[unit].controlled or false end
function UnitIsDead(unit) return units[unit] and units[unit].dead or false end
function CheckInteractDistance() return true end
local gameTime = 100
function GetTime() return gameTime end
local spells = { [8613] = "Skinning", [133] = "Fireball" }
function GetSpellInfo(id) return spells[id] end
function GetNormalizedRealmName() return "Horizon" end
function GetRealmName() return "Horizon" end
function GetMoney() return money end
function UnitLevel(unit) return units[unit] and units[unit].level or 42 end
function UnitClass() return "Mage", "MAGE" end
function GetRealZoneText() return "Elwynn Forest" end
function GetBuildInfo() return "1.60.1", "71309", "Dec 4 2026", 16001 end
C_Map = {
  GetBestMapForUnit = function() return 37 end,
  GetPlayerMapPosition = function() return { GetXY = function() return 0.4171, 0.6523 end } end,
}
-- A vendor (a recipe with limited stock), a trainer and two loot windows, as the game reports them.
local merchant = {
  { "|cffffffff|Hitem:2320::::::::|h[Coarse Thread]|h|r", "Coarse Thread", 10, 1, -1 },
  { "|cff1eff00|Hitem:6270::::::::|h[Pattern: Blue Linen Vest]|h|r", "Pattern: Blue Linen Vest", 200, 1, 1 },
}
function GetMerchantNumItems() return #merchant end
function GetMerchantItemLink(i) return merchant[i][1] end
function GetMerchantItemInfo(i) local m = merchant[i]; return m[2], 0, m[3], m[4], m[5], true, true, false end
function CanMerchantRepair() return true end
local trainer = {
  { "Recipes", "", "header" },
  { "Brown Linen Pants", "", "available", 50, 5, "Tailoring", 30, "|cffffffff|Hitem:4343::::::::|h[Brown Linen Pants]|h|r" },
}
function GetNumTrainerServices() return #trainer end
function GetTrainerServiceInfo(i) local t = trainer[i]; return t[1], t[2], t[3] end
function GetTrainerServiceCost(i) return trainer[i][4] end
function GetTrainerServiceLevelReq(i) return trainer[i][5] end
function GetTrainerServiceSkillReq(i) return trainer[i][6], trainer[i][7], true end
function GetTrainerServiceItemLink(i) return trainer[i][8] end
local lootSlots = {}
function GetNumLootItems() return #lootSlots end
function GetLootSlotLink(slot) return lootSlots[slot].link end
function GetLootSlotInfo(slot) return 0, "", lootSlots[slot].count end
function GetLootSourceInfo(slot) return lootSlots[slot].guid, lootSlots[slot].count end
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

-- World catalog: a vendor, a trainer, a kill, the same corpse skinned, and units that must stay out.
local wolf = "Creature-0-4372-0-11-299-00004A1B2C"
units.npc = { guid = "Creature-0-4372-0-11-1250-00003C4D5E", name = "Drake Lindgren", level = 10 }
fire(f, "MERCHANT_SHOW")
merchant[2][5] = 0 -- buy the only copy of the pattern
fire(f, "MERCHANT_UPDATE")
units.npc = { guid = "Creature-0-4372-0-11-1103-00005E6F70", name = "Eldrin", level = 12 }
fire(f, "TRAINER_SHOW")
units.target = { guid = wolf, name = "Diseased Young Wolf", level = 2, class = "normal", ctype = "Beast", reaction = 2, dead = true }
fire(f, "PLAYER_TARGET_CHANGED")
fire(f, "UNIT_SPELLCAST_SUCCEEDED", "player", "Cast-3-4372-0-0", 133) -- the killing Fireball is not a loot spell
lootSlots = {
  { link = "|cff9d9d9d|Hitem:7073::::::::|h[Broken Fang]|h|r", count = 1, guid = wolf },
  { link = "|cffffffff|Hitem:2672::::::::|h[Stringy Wolf Meat]|h|r", count = 2, guid = wolf },
}
fire(f, "LOOT_OPENED")
fire(f, "LOOT_OPENED") -- the same window opened again
gameTime = 110
fire(f, "UNIT_SPELLCAST_SUCCEEDED", "player", "Cast-3-4372-0-1", 8613)
gameTime = 111
lootSlots = { { link = "|cffffffff|Hitem:7286::::::::|h[Black Whelp Scale]|h|r", count = 1, guid = wolf } }
fire(f, "LOOT_OPENED")
gameTime = 130
fire(f, "LOOT_OPENED") -- the skinning window reopened without a new cast
local boar = "Creature-0-4372-0-11-524-00007B8C9D"
lootSlots = { { link = nil, count = 0, guid = boar } } -- coins only
fire(f, "LOOT_OPENED")
units.target = { guid = "Player-4372-0BEEF000", name = "Ixchel" }
fire(f, "PLAYER_TARGET_CHANGED")
units.target = { guid = "Creature-0-4372-0-11-1860-0000AAAAAA", name = "Voidwalker", controlled = true }
fire(f, "PLAYER_TARGET_CHANGED")
fire(f, "PLAYER_LOGOUT")

local cat = SpanreedDB.catalog
local vendor = cat.vendor[1250]
check("vendor: items by id with price, stack and limited stock", vendor and vendor.items[2320].price == 10
  and vendor.items[2320].limit == -1 and vendor.items[6270].price == 200)
check("vendor: buying the last copy keeps the stock limit", vendor.items[6270].limit == 1 and vendor.items[6270].available == 0)
check("vendor: NPC marked as vendor and repairer, with a 0.5% map cell", cat.npc[1250].services.vendor
  and cat.npc[1250].services.repair and cat.npc[1250].seen["37:83:130"] == 1)
local service = cat.trainer[1103] and cat.trainer[1103].services
check("trainer: headers skipped; cost, level, skill and item kept", service and #service == 1 and service[1].name == "Brown Linen Pants"
  and service[1].cost == 50 and service[1].level == 5 and service[1].skill == "Tailoring" and service[1].skillRank == 30 and service[1].item == 4343)
local kill = cat.loot["npc:299"]
local wolfSources = 0
for key in pairs(cat.loot) do
  if key:find("npc:299", 1, true) == 1 then wolfSources = wolfSources + 1 end
end
check("loot: kill counted once even when the window reopens, and a combat spell is not an opening action",
  kill and kill.opens == 1 and kill.items[7073].drops == 1 and kill.items[2672].total == 2 and wolfSources == 2)
local skin = cat.loot["npc:299|Skinning"]
check("loot: skinning the same corpse is its own source, kept on reopen", skin and skin.opens == 1 and skin.items[7286].drops == 1)
check("loot: a coins-only window still counts as an opening", cat.loot["npc:524"] and cat.loot["npc:524"].opens == 1
  and next(cat.loot["npc:524"].items) == nil)
check("npc: name, level, type and reaction from the target", cat.npc[299].name == "Diseased Young Wolf" and cat.npc[299].minLevel == 2
  and cat.npc[299].type == "Beast" and cat.npc[299].reaction == 2)
check("npc: players and player-controlled pets stay out", cat.npc[1860] == nil and next(cat.npc, nil) ~= nil
  and (function() for id, n in pairs(cat.npc) do if n.name == "Ixchel" then return false end end return true end)())

local ev = SpanreedDB.events
check("records 6 events (other player's loot ignored)", #ev == 6)
check("login carries character and level", ev[1].k == "login" and ev[1].c == "Veriwind-Horizon" and ev[1].level == 42)
check("first login probes the client's APIs", ev[2].k == "probe" and ev[2].build == "71309" and ev[2].interface == 16001
  and ev[2].apis["C_Map.GetBestMapForUnit"] == true and ev[2].apis["C_TradeSkillUI.GetAllRecipeIDs"] == false)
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
