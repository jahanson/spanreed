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
-- A stand-in for the game's secret values: reading it as a string or number raises an error.
local function refuse() error("an addon read a secret value") end
local SECRET = setmetatable({}, { __index = refuse, __tostring = refuse, __concat = refuse, __lt = refuse, __le = refuse })
function issecretvalue(value) return rawequal(value, SECRET) end
local rawtype = type
function type(value) if rawequal(value, SECRET) then return "string" end return rawtype(value) end -- assumed: a secret keeps its type
local playerSurname
function UnitName(unit)
  if unit == "player" then return "Veriwind", playerSurname end
  return units[unit] and units[unit].name or "Veriwind"
end
function UnitGUID(unit) if units[unit] then return units[unit].guid end return unit == "player" and "Player-4372-0ABCDEF0" or nil end
function UnitClassification(unit) return units[unit] and units[unit].class or "normal" end
function UnitCreatureType(unit) return units[unit] and units[unit].ctype or "Humanoid" end
function UnitReaction(unit) return units[unit] and units[unit].reaction or 4 end
function UnitPlayerControlled(unit) return units[unit] and units[unit].controlled or false end
function UnitIsDead(unit) return units[unit] and units[unit].dead or false end
local inCombat = false
function InCombatLockdown() return inCombat end
function CheckInteractDistance()
  assert(not inCombat, "range checks are protected during combat")
  return true
end
local gameTime = 100
function GetTime() return gameTime end
-- WoW Forever runs the mainline UI: spells, merchant rows and trainer rows have the mainline shapes, and
-- the global GetSpellInfo and GetMerchantItemInfo are gone.
local spells = { [8613] = "Skinning", [133] = "Fireball" }
C_Spell = { GetSpellInfo = function(id) return spells[id] and { name = spells[id], spellID = id } or nil end }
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
C_MerchantFrame = {
  GetItemInfo = function(i)
    local m = merchant[i]
    return { name = m[2], texture = 0, price = m[3], stackCount = m[4], numAvailable = m[5], isPurchasable = true,
      isUsable = true, hasExtendedCost = false, isQuestStartItem = false }
  end,
}
function CanMerchantRepair() return true end
-- Trainer rows as Blizzard_TrainerUI (Mainline) reads them on the forever branch: name, this character's
-- status, icon, required level, sub text, category. Row 1 is the profession's next rank.
local trainer = {
  { name = "Journeyman Tailoring", status = "available", icon = 136249, level = 10, sub = "", category = "",
    cost = 500, skill = "Tailoring", skillRank = 50 },
  { name = "Brown Linen Pants", status = "available", icon = 134586, level = 5, sub = "", category = "Pants",
    cost = 50, skill = "Tailoring", skillRank = 30, link = "|cffffffff|Hitem:4343::::::::|h[Brown Linen Pants]|h|r" },
  { name = "Frost Armor", status = "used", icon = 135843, level = 10, sub = "Rank 2", category = "Frost", cost = 100 },
}
function GetNumTrainerServices() return #trainer end
function GetTrainerServiceInfo(i)
  local t = trainer[i]
  return t.name, t.status, t.icon, t.level, t.sub, t.category
end
function GetTrainerServiceStepIndex() return 1 end
function GetTrainerServiceCost(i) return trainer[i].cost, trainer[i].skill ~= nil end
function GetTrainerServiceSkillReq(i) return trainer[i].skill, trainer[i].skillRank, trainer[i].skill ~= nil end
function GetTrainerServiceItemLink(i) return trainer[i].link end
local lootSlots = {}
function GetNumLootItems() return #lootSlots end
function GetLootSlotLink(slot) return lootSlots[slot].link end
function GetLootSlotInfo(slot) return 0, "", lootSlots[slot].count end
function GetLootSourceInfo(slot)
  local row = lootSlots[slot]
  if row.sources then return unpack(row.sources) end
  return row.guid, row.count
end
C_QuestLog = { GetTitleForQuestID = function(id) return id == 783 and "A Threat Within" or nil end }
function Ambiguate(name) return (name:gsub("%-.*$", "")) end
local reloads = 0
local reloadFailure
local function nativeReload()
  if reloadFailure == "error" then error("reload blocked") end
  if reloadFailure ~= "silent" then reloads = reloads + 1 end
end
function hooksecurefunc(target, name, hook)
  if type(target) == "string" then target, name, hook = _G, target, name end
  local original = assert(target[name])
  target[name] = function(...) original(...); hook(...) end
end
local pendingTimers
C_Timer = { After = function(delay, callback)
  assert(delay == 0, "the fixture only runs next-frame timers")
  pendingTimers[#pendingTimers + 1] = callback
end }
local function nextFrame()
  local callbacks = pendingTimers
  pendingTimers = {}
  for _, callback in ipairs(callbacks) do callback() end
end
function print() end
SlashCmdList = {}
-- Bags, worn gear, the bank and item details, in the mainline shapes WoW Forever has: ContainerItemInfo tables
-- from C_Container, the tabbed bank from C_Bank (character tabs are bags 6-14, warband tabs 15-23), and
-- C_Item.GetItemInfo's positional returns. Silk Cloth starts outside the game's item cache.
Enum = { BankType = { Character = 0, Guild = 1, Account = 2 }, BagIndex = { Characterbanktab = -2, Accountbanktab = -3 } }
local function slotItem(id, name, count, quality) return { itemID = id, itemName = name, stackCount = count, quality = quality, iconFileID = 100 + id } end
local containers = {
  [0] = { size = 16, [1] = slotItem(2589, "Linen Cloth", 12, 1), [3] = slotItem(2589, "Linen Cloth", 8, 1), [4] = slotItem(6948, "Hearthstone", 1, 1) },
  [1] = { size = 6, [2] = slotItem(4306, "Silk Cloth", 5, 1) },
  [6] = { size = 28, [1] = slotItem(2770, "Copper Ore", 20, 1), [2] = slotItem(2589, "Linen Cloth", 20, 1) },
  [15] = { size = 28, [1] = slotItem(2592, "Wool Cloth", 10, 1) },
}
C_Container = {
  GetContainerNumSlots = function(bag) return containers[bag] and containers[bag].size or 0 end,
  GetContainerItemInfo = function(bag, slot) return containers[bag] and containers[bag][slot] end,
  ContainerIDToInventoryID = function(bag) assert(bag >= 1 and bag <= 5, "not an equippable bag"); return 30 + bag end,
}
local worn = { [5] = 2580, [16] = 2489, [31] = 4245 } -- chest, main hand, and a bag in the first bag slot
function GetInventoryItemID(unit, slot) assert(unit == "player"); return worn[slot] end
local cachedItems = {
  [2589] = { "Linen Cloth", "link", 1, 5, 0, "Tradeskill", "Cloth", 200, "", 132889, 13, 7, 5, 0 },
  [2580] = { "Reinforced Linen Cape", "link", 2, 12, 7, "Armor", "Cloth", 1, "INVTYPE_CHEST", 133770, 175, 4, 1, 2 },
}
local socketItems = { [-2] = {}, [-3] = {} }
ItemLocation = { CreateFromBagAndSlot = function(_, bag, slot) return { bag = bag, slot = slot } end }
local itemRequests = {}
C_Item = {
  GetItemInfo = function(id) local i = cachedItems[id]; if i then return unpack(i) end end,
  RequestLoadItemDataByID = function(id) itemRequests[#itemRequests + 1] = id end,
  DoesItemExist = function(loc) return socketItems[loc.bag][loc.slot] ~= nil end,
  GetItemID = function(loc) return socketItems[loc.bag][loc.slot] end,
}
local bankTypesViewable = { [0] = true, [2] = true }
C_Bank = {
  CanViewBank = function(bankType) return bankTypesViewable[bankType] == true end,
  ShouldUsePlayerBagsInBank = function() return true end,
  FetchNumPurchasedBankTabs = function(bankType) return bankType == Enum.BankType.Character and 2 or 1 end,
  FetchPurchasedBankTabData = function(bankType)
    if bankType == Enum.BankType.Character then return { { ID = 6, name = "Tab 1" }, { ID = 7, name = "Tab 2" } } end
    if bankType == Enum.BankType.Account then return { { ID = 15, name = "Warband 1" } } end
  end,
}

local function load()
  frames = {}
  pendingTimers = {}
  C_UI = { Reload = nativeReload }
  UIReload = nativeReload -- The Settings panel calls this separate global entry point.
  -- Forever's global wrapper calls the current C_UI.Reload. A new UI session discards all hooks.
  function ReloadUI() C_UI.Reload() end
  local chunk = assert(loadfile(root .. "/addon/Spanreed/Spanreed.lua"))
  chunk("Spanreed", {})
  return frames[1]
end
local function fire(f, event, ...)
  if f.events[event] then f.onEvent(f, event, ...) end
end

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

-- Inventory: bags at login, then the bank while it is open, then a bag change after it closes.
fire(f, "BAG_UPDATE_DELAYED")
local inv = SpanreedDB.inventory and SpanreedDB.inventory["Veriwind-Horizon"]
check("bags: stacks of one item add up across slots", inv and inv.bags.items[2589] == 20 and inv.bags.items[6948] == 1
  and inv.bags.items[4306] == 5)
check("equipped: worn gear and the bag in a bag slot", inv and inv.equipped.items[2580] == 1 and inv.equipped.items[2489] == 1
  and inv.equipped.items[4245] == 1)
check("bank: nothing is read before the bank opens", inv and inv.bank == nil and SpanreedDB.warband == nil)
local linen = SpanreedDB.items[2589]
check("items: cached details from C_Item.GetItemInfo", linen and linen.full and linen.name == "Linen Cloth" and linen.quality == 1
  and linen.level == 5 and linen.type == "Tradeskill" and linen.subtype == "Cloth" and linen.stack == 200 and linen.price == 13
  and linen.class == 7 and linen.subclass == 5 and linen.equip == nil)
check("items: an equip slot is kept", SpanreedDB.items[2580].equip == "INVTYPE_CHEST" and SpanreedDB.items[2580].minLevel == 7)
local silk = SpanreedDB.items[4306]
local requestedSilk = 0
for _, id in ipairs(itemRequests) do if id == 4306 then requestedSilk = requestedSilk + 1 end end
check("items: an uncached item keeps the slot's name and is requested once", silk and not silk.full and silk.name == "Silk Cloth"
  and silk.quality == 1 and requestedSilk == 1)
cachedItems[4306] = { "Silk Cloth", "link", 1, 25, 0, "Tradeskill", "Cloth", 200, "", 132905, 38, 7, 5, 0 }
fire(f, "GET_ITEM_INFO_RECEIVED", 9999, true) -- an item another addon asked for
fire(f, "GET_ITEM_INFO_RECEIVED", 4306, true)
check("items: the details arrive once the game loads the item", SpanreedDB.items[4306].full and SpanreedDB.items[4306].price == 38
  and SpanreedDB.items[9999] == nil)
fire(f, "BANKFRAME_OPENED")
check("bank: character tabs counted while open", inv.bank and inv.bank.items[2770] == 20 and inv.bank.items[2589] == 20)
check("bank: the warband bank is the account's, noting who saw it", SpanreedDB.warband and SpanreedDB.warband.items[2592] == 10
  and SpanreedDB.warband.by == "Veriwind-Horizon" and inv.bank.items[2592] == nil)
fire(f, "BANKFRAME_CLOSED")
containers[6][1] = nil
containers[1][2] = nil
fire(f, "BAG_UPDATE_DELAYED")
check("bank: a closed bank keeps its last snapshot", inv.bank.items[2770] == 20)
check("bags: a later scan replaces the bag snapshot", inv.bags.items[4306] == nil and inv.bags.items[2589] == 20)
bankTypesViewable[2] = nil
fire(f, "BANKFRAME_OPENED")
check("bank: an emptied tab is seen again, and an unviewable warband bank keeps its snapshot",
  inv.bank.items[2770] == nil and SpanreedDB.warband.items[2592] == 10)
fire(f, "BANKFRAME_CLOSED")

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
-- Under unit identity restrictions the game returns secret values: no error, and nothing enters the catalog.
units.target = { guid = SECRET, name = SECRET, level = SECRET, class = SECRET, ctype = SECRET, reaction = SECRET,
  controlled = SECRET, dead = SECRET }
fire(f, "PLAYER_TARGET_CHANGED")
lootSlots = { { link = "|cffffffff|Hitem:2672::::::::|h[Stringy Wolf Meat]|h|r", count = SECRET, guid = SECRET } }
fire(f, "LOOT_OPENED")
units.target = { guid = "Player-4372-0BEEF000", name = "Ixchel" }
fire(f, "PLAYER_TARGET_CHANGED")
units.target = { guid = "Creature-0-4372-0-11-1860-0000AAAAAA", name = "Voidwalker", controlled = true }
fire(f, "PLAYER_TARGET_CHANGED")
fire(f, "PLAYER_LOGOUT")

local cat = SpanreedDB.catalog.gens[SpanreedDB.catalog.gen]
check("catalog: the first session writes generation 1", SpanreedDB.catalog.gen == 1 and SpanreedDB.catalog.v == 1)
local vendor = cat.vendor[1250]
check("vendor: items by id with price, stack and limited stock", vendor and vendor.items[2320].price == 10
  and vendor.items[2320].limit == -1 and vendor.items[6270].price == 200)
check("vendor: buying the last copy keeps the stock limit", vendor ~= nil and vendor.items[6270].limit == 1 and vendor.items[6270].available == 0)
check("vendor: NPC marked as vendor and repairer, with a 0.5% map cell", cat.npc[1250].services.vendor
  and cat.npc[1250].services.repair and cat.npc[1250].seen["37:83:130"] == 1)
local service = cat.trainer[1103] and cat.trainer[1103].services
check("trainer: every row kept, the next profession rank marked as the step", service and #service == 3
  and service[1].name == "Journeyman Tailoring" and service[1].step == true and service[1].level == 10 and service[2].step == nil)
check("trainer: cost, level from the row, skill, item and category kept", service ~= nil and service[2].name == "Brown Linen Pants"
  and service[2].cost == 50 and service[2].level == 5 and service[2].skill == "Tailoring" and service[2].skillRank == 30
  and service[2].item == 4343 and service[2].category == "Pants" and service[2].rank == nil)
check("trainer: rank comes from the sub text, never the character's status", service ~= nil and service[3] ~= nil and service[3].rank == "Rank 2"
  and service[3].category == "Frost" and service[3].level == 10 and service[1].rank == nil)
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
local function size(map) local n = 0; for _ in pairs(map) do n = n + 1 end; return n end
check("secret values: a restricted unit and its loot are skipped", size(cat.npc) == 3 and size(cat.loot) == 3)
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

do
  local fetchTabs = C_Bank.FetchPurchasedBankTabData
  local oldNpc = units.npc
  units.npc = nil
  local saved = inv.bank
  C_Bank.FetchPurchasedBankTabData = function() return nil end
  fire(f, "BANKFRAME_OPENED")
  fire(f, "BANKFRAME_CLOSED")
  check("bank: opening and closing before tabs arrive keeps the last complete scan", inv.bank == saved)
  C_Bank.FetchPurchasedBankTabData = function() return { { ID = 6 } } end
  fire(f, "BANKFRAME_OPENED")
  check("bank: a partial tab list keeps the previous snapshot", inv.bank == saved)
  C_Bank.FetchPurchasedBankTabData = fetchTabs
  socketItems[-2][2] = 4245
  fire(f, "BAG_CONTAINER_UPDATE")
  check("bank: contents pending for a filled socket keep the previous snapshot", inv.bank == saved)
  containers[7] = { size = 10, [1] = slotItem(2770, "Copper Ore", 7, 1) }
  fire(f, "BANK_TABS_CHANGED", Enum.BankType.Character)
  check("bank: tab updates count both a socketed bag and the stack inside it",
    inv.bank.items[4245] == 1 and inv.bank.items[2770] == 7 and inv.bank.items[2589] == 20)
  socketItems[-2][2], containers[7] = nil, nil
  fire(f, "BAG_CONTAINER_UPDATE")
  check("bank: removing a socketed bag accepts a genuinely empty socket",
    inv.bank.items[4245] == nil and inv.bank.items[2770] == nil and inv.bank.items[2589] == 20)
  local savedWarband = SpanreedDB.warband
  bankTypesViewable[2] = true
  C_PlayerInfo = { IsAccountBankEnabled = function() return false end }
  containers[15][1].stackCount = 16
  containers[6][2].stackCount = 17
  fire(f, "BAG_CONTAINER_UPDATE")
  check("bank: a disabled account bank preserves its snapshot while personal deposits update",
    SpanreedDB.warband == savedWarband and inv.bank.items[2589] == 17)
  C_PlayerInfo.IsAccountBankEnabled = function() return true end
  fire(f, "PLAYER_ACCOUNT_BANK_TAB_SLOTS_CHANGED")
  check("bank: enabling the account bank lets the next update record its contents", SpanreedDB.warband.items[2592] == 16)
  C_PlayerInfo, bankTypesViewable[2] = nil, nil
  containers[6][2].stackCount, containers[15][1].stackCount = 20, 10
  fire(f, "BANKFRAME_CLOSED")
  units.npc = oldNpc
end

inCombat = true
units.target = { guid = "Player-4372-0BEEF000", name = "Party member" }
fire(f, "PLAYER_TARGET_CHANGED")
units.target = { guid = "Creature-0-4372-0-11-300-0000000001", name = "Combat target", level = 3 }
fire(f, "PLAYER_TARGET_CHANGED")
check("combat targeting keeps NPC metadata without a location", cat.npc[300] and cat.npc[300].minLevel == 3 and not cat.npc[300].seen)
inCombat = false
fire(f, "PLAYER_TARGET_CHANGED")
check("target range checks resume after combat", cat.npc[300].seen and cat.npc[300].seen["37:83:130"] == 1)

-- A filtered or uncached merchant refresh must not erase a previously observed limited item.
units.npc = { guid = "Creature-0-4372-0-11-1250-00003C4D5E", name = "Drake Lindgren" }
local merchantInfo = C_MerchantFrame.GetItemInfo
local previousVendorTime = cat.vendor[1250].t
cat.vendor[1250].items[6270].t = nil -- an older v1 snapshot only timestamped the vendor
C_MerchantFrame.GetItemInfo = function(i) if i ~= 2 then return merchantInfo(i) end end
merchant[1][3] = 8
fire(f, "MERCHANT_UPDATE")
local refreshedItems = cat.vendor[1250].items
check("vendor: partial refresh updates visible prices and retains the missing stock record",
  refreshedItems[2320].price == 8 and refreshedItems[6270] and refreshedItems[6270].limit == 1
  and refreshedItems[2320].t == cat.vendor[1250].t and refreshedItems[2320].t > previousVendorTime
  and refreshedItems[6270].t == previousVendorTime)
C_MerchantFrame.GetItemInfo = merchantInfo

-- The service name can arrive after the window opens. Later filters can hide older ranks.
units.npc = { guid = "Creature-0-4372-0-11-1103-00005E6F70", name = "Eldrin" }
local newRank = { status = "available", level = 20, sub = "Rank 3", category = "Frost", cost = 200 }
local oldRank = trainer[3]
local previousTrainerTime = cat.trainer[1103].t
cat.trainer[1103].services[2].t = nil -- also accept older undated trainer rows
trainer = { newRank }
GetTrainerServiceStepIndex = function() return nil end
fire(f, "TRAINER_SHOW")
newRank.name = "Frost Armor"
fire(f, "TRAINER_SERVICE_INFO_NAME_UPDATE")
oldRank.cost = 90
trainer = { oldRank }
fire(f, "TRAINER_UPDATE")
service = cat.trainer[1103].services
check("trainer: late names and filtered refreshes merge distinct ranks and update existing rows",
  #service == 4 and service[2].item == 4343 and service[3].rank == "Rank 2" and service[3].cost == 90
  and service[4].rank == "Rank 3" and service[4].level == 20 and service[1].step == nil
  and service[2].t == previousTrainerTime and service[3].t == cat.trainer[1103].t
  and service[4].t > previousTrainerTime and service[4].t < service[3].t)
check("trainer: update events do not count extra visits", cat.npc[1103].seen["37:83:130"] == 2)
fire(f, "TRAINER_CLOSED")
oldRank.cost = 0
fire(f, "TRAINER_UPDATE")
check("trainer: ignored updates after close leave previous observations intact", service[3].cost == 90)

-- Classic Era interleaves headers and reports the rank before the status. Header expansion is not a level.
units.npc = { guid = "Creature-0-4372-0-11-1104-00005E6F71", name = "Classic trainer" }
trainer = {
  { name = "Tailoring", status = "header" },
  { name = "Brown Linen Pants", status = "used", level = 5, cost = 50 },
  { name = "Tailoring", sub = "Journeyman", status = "available", level = 10, cost = 100 },
}
GetTrainerServiceInfo = function(i)
  local row = trainer[i]
  return row.name, row.sub, row.status, row.status == "header"
end
GetTrainerServiceLevelReq = function(i) return trainer[i].level end
GetTrainerServiceStepIndex = function() return 3 end
fire(f, "TRAINER_SHOW")
service = cat.trainer[1104].services
check("trainer: Classic headers are skipped and the profession step uses the original row index",
  #service == 2 and service[1].name == "Brown Linen Pants" and service[1].step == nil
  and service[2].name == "Tailoring" and service[2].rank == "Journeyman" and service[2].level == 10
  and service[2].category == "Tailoring" and service[2].step == true)
fire(f, "TRAINER_CLOSED")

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
check("catalog: a new session opens a new generation and keeps the unmerged one",
  SpanreedDB.catalog.gen == 2 and SpanreedDB.catalog.gens[1] ~= nil and SpanreedDB.catalog.gens[2] ~= nil)
SpanreedLink = { ack = { other = 99 } }
f = load()
fire(f, "ADDON_LOADED", "Spanreed")
check("another install's ack is ignored", #SpanreedDB.events == 7)
check("catalog: an empty generation is dropped, never reused", SpanreedDB.catalog.gen == 3
  and SpanreedDB.catalog.gens[2] == nil and SpanreedDB.catalog.gens[1] ~= nil)
SpanreedLink = { ack = {}, catalog = { [id] = 1 } }
f = load()
fire(f, "ADDON_LOADED", "Spanreed")
check("catalog: merged generations are dropped", SpanreedDB.catalog.gens[1] == nil and SpanreedDB.catalog.gens[3] == nil
  and SpanreedDB.catalog.gen == 4 and SpanreedDB.catalog.gens[4] ~= nil)

cat = SpanreedDB.catalog.gens[SpanreedDB.catalog.gen]

local function lootItem(guid, item, count)
  return { guid = guid, link = "|Hitem:" .. item .. "|h[item]|h", count = count }
end

spells[921] = "Pick Pocket"
local bandit = "Creature-0-4372-0-11-301-0000000011"
units.target = { guid = bandit, dead = false }
fire(f, "UNIT_SPELLCAST_SUCCEEDED", "player", "Cast-pick", 921)
lootSlots = { lootItem(bandit, 2589, 1) }
fire(f, "LOOT_OPENED")
fire(f, "LOOT_CLOSED")
gameTime = gameTime + 10
fire(f, "LOOT_OPENED")
fire(f, "LOOT_CLOSED")
units.target = nil -- Looting the corpse still supplies its GUID in each slot.
lootSlots = { lootItem(bandit, 7073, 2) }
fire(f, "LOOT_OPENED")
local pockets, corpse = cat.loot["npc:301|Pick Pocket"], cat.loot["npc:301"]
check("loot: reopening pockets and later looting the kill count each action once",
  pockets and pockets.opens == 1 and pockets.items[2589].total == 1 and not pockets.items[7073]
  and corpse and corpse.opens == 1 and corpse.items[7073].total == 2)

local vein = "GameObject-0-4372-0-11-1731-0000000012"
spells[2575] = "Mining"
lootSlots = { lootItem(vein, 2770, 3), lootItem(vein, 2835, 2) }
fire(f, "UNIT_SPELLCAST_SUCCEEDED", "player", "Cast-mine-1", 2575)
fire(f, "LOOT_OPENED")
fire(f, "LOOT_SLOT_CLEARED", 1)
fire(f, "LOOT_CLOSED")
lootSlots = { lootItem(vein, 2835, 2) } -- We left the stone behind.
gameTime = gameTime + 5
fire(f, "LOOT_OPENED")
fire(f, "LOOT_CLOSED")
fire(f, "UNIT_SPELLCAST_SUCCEEDED", "player", "Cast-mine-reopen", 2575)
fire(f, "LOOT_OPENED")
local ore = cat.loot["object:1731|Mining"]
check("loot: recasting on a partially looted vein does not count its remaining stone again",
  ore and ore.opens == 1 and ore.items[2835].total == 2)
fire(f, "LOOT_SLOT_CLEARED", 1)
fire(f, "LOOT_CLOSED")
fire(f, "UNIT_SPELLCAST_SUCCEEDED", "player", "Cast-mine-2", 2575)
fire(f, "LOOT_OPENED")
check("loot: a second mining cast on a vein counts a new roll but reopening does not",
  ore and ore.opens == 2 and ore.items[2770].drops == 1 and ore.items[2770].total == 3
  and ore.items[2835] and ore.items[2835].total == 4)

local hare = "Creature-0-4372-0-11-302-0000000013"
units.target = { guid = hare, dead = true }
lootSlots = {}
fire(f, "LOOT_OPENED", false, true) -- A bag item is opened with a corpse still targeted.
check("loot: an empty item container does not count the targeted corpse", cat.loot["npc:302"] == nil)
IsFishingLoot = function() return true end
fire(f, "LOOT_OPENED", false, false)
IsFishingLoot = nil
fire(f, "UNIT_SPELLCAST_SUCCEEDED", "player", "Cast-unidentified-node", 2575)
fire(f, "LOOT_OPENED", false, false)
check("loot: an empty fishing or gathering window does not count the targeted corpse", cat.loot["npc:302"] == nil)
units.softinteract = { guid = "Creature-0-4372-0-11-304-0000000014", dead = true }
fire(f, "LOOT_OPENED", false, false)
check("loot: the nearby interact corpse takes precedence over a different selected target",
  cat.loot["npc:304"] and cat.loot["npc:304"].opens == 1 and cat.loot["npc:302"] == nil)
units.softinteract = nil
fire(f, "LOOT_CLOSED")
fire(f, "LOOT_OPENED", false, false)
fire(f, "LOOT_CLOSED")
fire(f, "LOOT_OPENED", false, false)
local empty = cat.loot["npc:302"]
check("loot: an empty corpse counts once even with the per-slot source API present",
  empty and empty.opens == 1 and next(empty.items) == nil)

spells[7620] = "Fishing"
gameTime = gameTime + 5
fire(f, "UNIT_SPELLCAST_SUCCEEDED", "player", "Cast-fish", 7620)
gameTime = gameTime + 10 -- The bite comes well after the cast.
units.target = nil
function IsFishingLoot() return true end
lootSlots = { lootItem("GameObject-0-4372-0-11-35591-0000000014", 6291, 1) }
fire(f, "LOOT_OPENED")
local fish = cat.loot["object:35591|Fishing"]
check("loot: a late fishing bite keeps the fishing action",
  fish and fish.opens == 1 and fish.items[6291].total == 1 and not cat.loot["object:35591"])
IsFishingLoot = nil

-- Reload as on a localized client. All mining ranks have the same localized spell name.
spells[2575], spells[10248] = nil, "Bergbau"
f = load()
fire(f, "ADDON_LOADED", "Spanreed")
cat = SpanreedDB.catalog.gens[SpanreedDB.catalog.gen]
fire(f, "UNIT_SPELLCAST_SUCCEEDED", "player", "Cast-before-mining-data", 133)
spells[2575] = "Bergbau"
local deposit = "GameObject-0-4372-0-11-175404-0000000015"
fire(f, "UNIT_SPELLCAST_SUCCEEDED", "player", "Cast-bergbau", 10248)
lootSlots = { lootItem(deposit, 10620, 2) }
fire(f, "LOOT_OPENED")
local localized = cat.loot["object:175404|Mining"]
check("loot: a localized rank uses the canonical key after its base spell becomes available",
  localized and localized.items[10620].total == 2 and not cat.loot["object:175404"])

-- A single slot can contain contributions from several sources, including one we cannot read.
local plainGuid = "Creature-0-4372-0-11-303-0000000016"
local mixed = lootItem(nil, 2589, 5)
mixed.sources = { SECRET, 3, plainGuid, 2 }
lootSlots = { mixed }
local beforeMixed = size(cat.loot)
fire(f, "LOOT_OPENED")
local readable = cat.loot["npc:303"]
check("loot: a restricted contributor leaves only the readable source's quantity",
  size(cat.loot) == beforeMixed + 1 and readable and readable.opens == 1 and readable.items[2589].total == 2)

-- WoW Forever has no realms: both realm functions return an empty string, so the character is the name
-- alone, never "Veriwind-". Other flavors keep "Name-Realm" (above).
local function lastEvent(kind)
  local events = SpanreedDB.events
  for i = #events, 1, -1 do if events[i].k == kind then return events[i] end end
end
GetNormalizedRealmName = function() return "" end
GetRealmName = function() return "" end
f = load()
fire(f, "ADDON_LOADED", "Spanreed")
fire(f, "PLAYER_LOGIN")
check("character: without a realm the name stands alone", lastEvent("login").c == "Veriwind")
money = money + 5
fire(f, "PLAYER_MONEY")
check("character: later events keep the name alone", lastEvent("money").c == "Veriwind")
do
  -- The game can expose just the given name in the first return. The old given-name snapshot may have
  -- belonged to either alt. Leave the journal alone and retire those counts when the new identity arrives.
  playerSurname = "Winterwind"
  RegionalUniqueNamesEnabled = function() return true end
  GetNormalizedRealmName = function() return "Realm5PvE" end
  SpanreedDB.inventory["Veriwind-Realm5PvE"] = { bank = { t = time(), items = { [2589] = 30 } } }
  SpanreedDB.inventory["Other-Realm5PvE"] = { bank = { t = time(), items = { [2589] = 40 } } }
  local priorLoot = lastEvent("loot")
  local priorInfo = SpanreedDB.items[2589]
  local oldData = cachedItems[2589]
  cachedItems[2589] = nil
  f = load()
  fire(f, "ADDON_LOADED", "Spanreed")
  fire(f, "PLAYER_LOGIN")
  local winter = SpanreedDB.inventory["Veriwind Winterwind"]
  local output = {}
  ser(SpanreedDB.retiredInventory, "", output)
  local retired = assert(loadstring("return " .. table.concat(output)))()
  check("character: full regional identity ignores a synthetic realm and retires ambiguous holdings",
    winter and winter.bags.items[2589] == 20 and winter.bank == nil and SpanreedDB.inventory.Veriwind == nil
    and SpanreedDB.inventory["Veriwind-Realm5PvE"] == nil and SpanreedDB.inventory["Other-Realm5PvE"].bank.items[2589] == 40
    and retired.Veriwind == true and retired["Veriwind-Realm5PvE"] == true and retired["Other-Realm5PvE"] == nil)
  check("items: keep full persisted details while this session's cache loads", SpanreedDB.items[2589] == priorInfo)
  cachedItems[2589] = { unpack(oldData) }
  cachedItems[2589][1], cachedItems[2589][11] = "Toile de lin", 5
  fire(f, "GET_ITEM_INFO_RECEIVED", 2589, true)
  check("items: a later session refreshes an item's name and vendor price",
    SpanreedDB.items[2589].name == "Toile de lin" and SpanreedDB.items[2589].price == 5)
  cachedItems[2589] = oldData
  local loot = "You receive loot: |cffffffff|Hitem:2589::::::::42:::::::|h[Linen Cloth]|h|rx2."
  fire(f, "CHAT_MSG_LOOT", loot, "Veriwind Sunwind")
  check("loot: ignore a different character with the same given name", lastEvent("loot") == priorLoot)
  fire(f, "CHAT_MSG_LOOT", loot, "Veriwind Winterwind-Realm5PvE")
  check("loot: a realm-qualified regional sender credits the correct alt", lastEvent("loot").c == "Veriwind Winterwind")
  playerSurname = nil
  containers[0][1].stackCount = 4
  f = load()
  fire(f, "ADDON_LOADED", "Spanreed")
  fire(f, "PLAYER_LOGIN")
  check("character: an unavailable regional surname does not recreate ambiguous inventory",
    SpanreedDB.inventory.Veriwind == nil and SpanreedDB.inventory["Veriwind-Realm5PvE"] == nil)
  local beforeSurname = lastEvent("loot")
  fire(f, "CHAT_MSG_LOOT", loot, "Veriwind", "", "", "", "", 0, 0, "", 0, 11, UnitGUID("player"))
  local guidLoot = lastEvent("loot")
  check("loot: a matching sender GUID records loot before the surname is known",
    guidLoot ~= beforeSurname and guidLoot.c == "Veriwind" and guidLoot.item == 2589 and guidLoot.count == 2)
  fire(f, "CHAT_MSG_LOOT", loot, "Veriwind")
  check("loot: a given name alone records nothing before the surname is known", lastEvent("loot") == guidLoot)
  fire(f, "CHAT_MSG_LOOT", loot, "Veriwind", "", "", "", "", 0, 0, "", 0, 14, "Player-other")
  check("loot: another sender's GUID records nothing before the surname is known", lastEvent("loot") == guidLoot)
  GetUnitName = function() return "Veriwind Sunwind" end
  fire(f, "BAG_UPDATE_DELAYED")
  local sun = SpanreedDB.inventory["Veriwind Sunwind"]
  check("character: two alts sharing a given name have independent counts",
    sun and sun.bags.items[2589] == 12 and winter.bags.items[2589] == 20)
  fire(f, "CHAT_MSG_LOOT", loot, "Veriwind", "", "", "", "", 0, 0, "", 0, 12, UnitGUID("player"))
  local myLoot = lastEvent("loot")
  check("loot: a matching sender GUID credits an abbreviated sender", myLoot.c == "Veriwind Sunwind")
  check("loot: resolving the surname preserves the original event label", guidLoot.c == "Veriwind")
  fire(f, "CHAT_MSG_LOOT", loot, "Veriwind Sunwind", "", "", "", "", 0, 0, "", 0, 13, "Player-other")
  check("loot: a different sender GUID takes precedence over the displayed name", lastEvent("loot") == myLoot)
  GetNormalizedRealmName = function() return "" end
  RegionalUniqueNamesEnabled = function() return false end
  playerSurname = "Elsewhere"
  f = load()
  fire(f, "ADDON_LOADED", "Spanreed")
  fire(f, "PLAYER_LOGIN")
  check("character: a temporarily blank conventional realm never treats a realm return as a surname",
    lastEvent("login").c == "Veriwind")
  playerSurname, GetUnitName, RegionalUniqueNamesEnabled, containers[0][1].stackCount = nil, nil, nil, 12
end
-- An empty normalized name falls back to the display name, without its spaces.
GetRealmName = function() return "Argent Dawn" end
f = load()
fire(f, "ADDON_LOADED", "Spanreed")
fire(f, "PLAYER_LOGIN")
check("character: an empty normalized realm falls back to the realm name", lastEvent("login").c == "Veriwind-ArgentDawn")
GetNormalizedRealmName = function() return "Horizon" end
GetRealmName = function() return "Horizon" end

-- A UI reload is one "reload" event, never a logout followed by a login. /spanreed sync marks it as a sync.
local function session(isInitialLogin)
  f = load()
  fire(f, "ADDON_LOADED", "Spanreed")
  fire(f, "PLAYER_LOGIN")
  fire(f, "PLAYER_ENTERING_WORLD", isInitialLogin, not isInitialLogin)
end
local function last() return SpanreedDB.events[#SpanreedDB.events] end
session(true)
local login = lastEvent("login")
SlashCmdList.SPANREED("sync")
check("sync: /spanreed sync reloads the UI", reloads == 1)
fire(f, "PLAYER_LOGOUT")
check("sync: the reload is recorded as a sync, not a logout", last().k == "reload" and last().sync == true
  and last().zone == "Elwynn Forest" and last().money == money)
session(false)
check("sync: the session after the reload records no login", lastEvent("login") == login and last().k == "reload")
ReloadUI() -- /reload, or another addon reloading the UI
fire(f, "PLAYER_LOGOUT")
check("reload: a plain reload is a reload without the sync mark", last().k == "reload" and last().sync == nil)
session(false)
C_UI.Reload() -- An addon can call the native API directly.
fire(f, "PLAYER_LEAVING_WORLD")
nextFrame()
fire(f, "PLAYER_LOGOUT")
check("reload: the native API records a plain reload across a final UI frame", last().k == "reload" and last().sync == nil)
session(false)
check("reload: the native API does not add another login", lastEvent("login") == login)
UIReload()
fire(f, "PLAYER_LOGOUT")
check("reload: applying UI settings records a plain reload", last().k == "reload" and last().sync == nil)
session(false)
fire(f, "PLAYER_LOGOUT")
check("logout: quitting after reloads is still a logout", last().k == "logout")
session(true)
check("login: the next game session records its login", last().k == "login" and lastEvent("login") ~= login)
-- A reload that was written but never happened must not hide the next real login.
login = lastEvent("login")
ReloadUI()
fire(f, "PLAYER_LOGOUT")
session(true)
check("login: a fresh login is recorded even after an unfinished reload", lastEvent("login") ~= login and last().k == "login")

-- A protected reload can fail before PLAYER_LOGOUT. The current session keeps running.
reloadFailure = "error"
local ok, reloadError = pcall(SlashCmdList.SPANREED, "sync")
reloadFailure = nil
check("sync: the original reload error reaches the caller", not ok and tostring(reloadError):find("reload blocked", 1, true))
fire(f, "PLAYER_LEAVING_WORLD")
fire(f, "PLAYER_LOGOUT")
check("logout: a reload error does not change an immediate logout", last().k == "logout" and last().sync == nil)
session(true)

local function silentlyBlockedSync()
  reloadFailure = "silent"
  SlashCmdList.SPANREED("sync")
  reloadFailure = nil
  nextFrame()
  money = money + 1
  fire(f, "PLAYER_MONEY")
end
silentlyBlockedSync()
ReloadUI()
fire(f, "PLAYER_LOGOUT")
check("reload: a plain reload after a rejected sync has no sync mark", last().k == "reload" and last().sync == nil)
session(false)
silentlyBlockedSync()
fire(f, "PLAYER_LOGOUT")
check("logout: a silently blocked sync does not change a later logout", last().k == "logout" and last().sync == nil)

-- Upgrade an existing flat v1 catalog before collecting any new observations.
SpanreedDB = { id = "previous", catalog = { v = 1, gen = 1, vendor = { [1250] = { items = { [6270] = { limit = 1 } } } } } }
f = load()
fire(f, "ADDON_LOADED", "Spanreed")
local migrated = SpanreedDB.catalog
check("catalog: an upgrade preserves previous observations in a sealed generation", migrated.gen == 2
  and migrated.gens[1].vendor[1250].items[6270].limit == 1 and next(migrated.gens[2].vendor) == nil)

io.write(failures == 0 and "addon: all passed\n" or ("addon: " .. failures .. " failed\n"))
os.exit(failures == 0 and 0 or 1)
