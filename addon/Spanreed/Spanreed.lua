-- Spanreed: records play events into SavedVariables (SpanreedDB).
-- The game writes SpanreedDB to disk at /reload, logout or disconnect. The Spanreed desktop
-- client reads that file, then writes the Spanreed_Link addon with the highest event it kept.
-- On the next load we drop everything up to that sequence number, so the file stays small and
-- nothing is sent twice.
local ADDON = ...
local SCHEMA = 1
local MAX_EVENTS = 5000

local db
local me
local lastMoney

local function newId()
  return string.format("%08x%08x", time(), math.random(0, 0x7fffffff))
end

local function push(kind, data)
  if not db then return end
  local seq = db.nextSeq
  db.nextSeq = seq + 1
  local e = { seq = seq, t = time(), k = kind, c = me }
  if data then
    for key, value in pairs(data) do e[key] = value end
  end
  local events = db.events
  events[#events + 1] = e
  if #events > MAX_EVENTS then
    table.remove(events, 1)
    db.dropped = (db.dropped or 0) + 1
  end
end

local function prune()
  local link = _G.SpanreedLink
  local ack = link and link.ack and link.ack[db.id]
  if type(ack) ~= "number" then return end
  local kept = {}
  for _, e in ipairs(db.events) do
    if e.seq > ack then kept[#kept + 1] = e end
  end
  db.events = kept
  db.acked = ack
end

local function zoneName()
  return GetRealZoneText and GetRealZoneText() or nil
end

local function mapId()
  if C_Map and C_Map.GetBestMapForUnit then return C_Map.GetBestMapForUnit("player") end
  return nil
end

local function questTitle(questId)
  if C_QuestLog and C_QuestLog.GetTitleForQuestID then
    return C_QuestLog.GetTitleForQuestID(questId)
  end
  return nil
end

-- Which game APIs this client has. The world catalog is built around the answer, so the addon records it
-- as a "probe" event once per game build and probe version, and again on /spanreed probe.
local PROBE_VERSION = 1
local PROBE_APIS = {
  -- Where loot came from
  "GetNumLootItems", "GetLootSlotInfo", "GetLootSlotLink", "GetLootSourceInfo",
  -- Positions
  "C_Map.GetBestMapForUnit", "C_Map.GetPlayerMapPosition", "C_Map.GetMapInfo", "GetPlayerMapPosition",
  -- Units and the combat log
  "UnitGUID", "UnitClassification", "UnitCreatureType", "UnitReaction", "UnitPlayerControlled", "UnitIsDead",
  "CheckInteractDistance", "CombatLogGetCurrentEventInfo",
  -- Vendors
  "GetMerchantNumItems", "GetMerchantItemInfo", "GetMerchantItemLink", "GetMerchantItemCostInfo",
  "C_MerchantFrame.GetItemInfo", "CanMerchantRepair",
  -- Trainers
  "GetNumTrainerServices", "GetTrainerServiceInfo", "GetTrainerServiceCost", "GetTrainerServiceLevelReq",
  "GetTrainerServiceSkillReq", "GetTrainerServiceItemLink",
  -- Quests
  "GetQuestID", "GetQuestsCompleted", "C_QuestLog.GetAllCompletedQuestIDs", "C_QuestLog.IsQuestFlaggedCompleted",
  "GetQuestLogRewardInfo",
  -- Gossip and flight paths
  "C_GossipInfo.GetOptions", "GetGossipOptions", "NumTaxiNodes", "TaxiNodeName", "C_TaxiMap.GetAllTaxiNodes",
  -- Professions and recipes
  "GetNumSkillLines", "GetSkillLineInfo", "GetNumTradeSkills", "GetTradeSkillInfo", "GetTradeSkillItemLink",
  "GetNumCrafts", "C_TradeSkillUI.GetAllRecipeIDs",
  -- Bags, bank, mail and reputation
  "C_Container.GetContainerNumSlots", "C_Container.GetContainerItemInfo", "GetContainerItemInfo",
  "GetInboxNumItems", "GetNumFactions", "GetFactionInfo", "C_Reputation.GetFactionDataByIndex",
  -- Items, spells and instances
  "GetItemInfo", "C_Item.GetItemInfo", "GetSpellInfo", "C_Spell.GetSpellInfo", "GetInstanceInfo",
}

local function hasApi(path)
  local value = _G
  for part in path:gmatch("[^.]+") do
    if type(value) ~= "table" then return false end
    value = value[part]
  end
  return type(value) == "function"
end

local function buildInfo()
  if not GetBuildInfo then return nil, nil, nil end
  local version, build, _, interface = GetBuildInfo()
  return version, build, interface
end

local function probeKey()
  local _, build = buildInfo()
  return PROBE_VERSION .. ":" .. tostring(build)
end

local function probe()
  local version, build, interface = buildInfo()
  local apis, missing = {}, {}
  for _, path in ipairs(PROBE_APIS) do
    local present = hasApi(path)
    apis[path] = present
    if not present then missing[#missing + 1] = path end
  end
  push("probe", { probe = PROBE_VERSION, version = version, build = build, interface = interface, apis = apis })
  db.probed = probeKey()
  return #PROBE_APIS - #missing, #PROBE_APIS, missing
end

-- World catalog: facts about NPCs, vendors, trainers and loot, merged by id so the file stays bounded no
-- matter how long you play. It sits beside the event journal in SpanreedDB.catalog. Every API call is
-- guarded, because the probe above is how we learn what WoW Forever really has.
--
-- Each session writes into its own generation (SpanreedDB.catalog.gens[n]). The game saves the file when
-- the session ends, so a saved generation never changes again and the desktop client merges each one
-- exactly once, then acknowledges it through Spanreed_Link (SpanreedLink.catalog[install id]).
local CATALOG_VERSION = 1
local GRID = 200 -- sightings are counted per 0.5% map cell

local function api(path)
  if hasApi(path) then
    local value = _G
    for part in path:gmatch("[^.]+") do value = value[part] end
    return value
  end
  return nil
end

local current -- this session's generation

local function isEmpty(gen)
  return next(gen.npc) == nil and next(gen.vendor) == nil and next(gen.trainer) == nil and next(gen.loot) == nil
end

local function openGeneration()
  local c = db.catalog
  if type(c) ~= "table" or c.v ~= CATALOG_VERSION or (c.gens ~= nil and type(c.gens) ~= "table") then
    c = { v = CATALOG_VERSION, gen = 0, gens = {} }
    db.catalog = c
  elseif c.gens == nil then
    -- The first v1 format kept all observations in one table. Seal that snapshot as its first generation.
    c = { v = CATALOG_VERSION, gen = 1, gens = {
      [1] = { t = db.savedAt, npc = c.npc or {}, vendor = c.vendor or {}, trainer = c.trainer or {}, loot = c.loot or {} },
    } }
    db.catalog = c
  end
  -- Drop every generation the desktop client has merged.
  local link = _G.SpanreedLink
  local merged = link and type(link.catalog) == "table" and link.catalog[db.id]
  if type(merged) == "number" then
    for n in pairs(c.gens) do
      if n <= merged then c.gens[n] = nil end
    end
  end
  -- An empty generation carries nothing, so drop it rather than reuse it: the client may already have
  -- merged it, and numbers must only grow for its watermark to stay right.
  local last = c.gens[c.gen]
  if last and isEmpty(last) then c.gens[c.gen] = nil end
  c.gen = (tonumber(c.gen) or 0) + 1
  c.gens[c.gen] = { t = time(), npc = {}, vendor = {}, trainer = {}, loot = {} }
  current = c.gens[c.gen]
end

local function catalog() return current end

-- WoW Forever has the mainline "secret values" rules: when unit identity is restricted, APIs such as
-- UnitGUID and UnitCreatureType return values an addon can't read, compare or test. The catalog treats
-- them as unknown instead of raising an error.
local issecret = _G.issecretvalue
local function secret(value)
  return value ~= nil and issecret ~= nil and issecret(value) == true
end
local function plain(value)
  if secret(value) then return nil end
  return value
end

-- "Creature-0-4372-1-11-<npcId>-<spawn>" gives ("npc", npcId); GameObject GUIDs give ("object", id).
-- Players, pets and anything else return nil, so they never enter the catalog.
local function parseGuid(guid)
  guid = plain(guid)
  if type(guid) ~= "string" then return nil end
  local kind, id = guid:match("^(%a+)%-%d+%-%d+%-%d+%-%d+%-(%d+)%-")
  if kind == "Creature" or kind == "Vehicle" then return "npc", tonumber(id) end
  if kind == "GameObject" then return "object", tonumber(id) end
  return nil
end

local function npcIdOf(unit)
  local guid = UnitGUID and UnitGUID(unit)
  local kind, id = parseGuid(guid)
  if kind ~= "npc" then return nil end
  local controlled = api("UnitPlayerControlled")
  if controlled then
    local isControlled = controlled(unit)
    if secret(isControlled) or isControlled then return nil end
  end
  return id
end

local function cell()
  local map = plain(mapId())
  local position = api("C_Map.GetPlayerMapPosition")
  if not map or not position then return nil end
  local point = position(map, "player")
  if not point then return nil end
  local x, y
  if type(point) == "table" and point.GetXY then x, y = point:GetXY() else x, y = point.x, point.y end
  x, y = plain(x), plain(y)
  if type(map) ~= "number" or not x or not y or (x == 0 and y == 0) then return nil end
  return string.format("%d:%d:%d", map, math.floor(x * GRID), math.floor(y * GRID))
end

-- What the player can see about an NPC; where is only counted when the NPC is close enough to talk to,
-- because the game reports the player's position, not the NPC's.
local function noteNpc(unit, service, near)
  if not current then return nil end
  local id = npcIdOf(unit)
  if not id then return nil end
  local npcs = catalog().npc
  local n = npcs[id] or {}
  npcs[id] = n
  n.name = plain(UnitName(unit)) or n.name
  local level = UnitLevel and plain(UnitLevel(unit))
  if type(level) == "number" and level > 0 then
    n.minLevel = math.min(n.minLevel or level, level)
    n.maxLevel = math.max(n.maxLevel or level, level)
  end
  local classification = api("UnitClassification")
  if classification then n.class = plain(classification(unit)) or n.class end
  local creatureType = api("UnitCreatureType")
  if creatureType then n.type = plain(creatureType(unit)) or n.type end
  local reaction = api("UnitReaction")
  if reaction then n.reaction = plain(reaction(unit, "player")) or n.reaction end
  if service then
    n.services = n.services or {}
    n.services[service] = true
  end
  if near then
    local where = cell()
    if where then
      n.seen = n.seen or {}
      n.seen[where] = (n.seen[where] or 0) + 1
    end
  end
  n.t = time()
  return id
end

local function itemIdOf(link)
  link = plain(link)
  return type(link) == "string" and tonumber(link:match("|Hitem:(%d+)")) or nil
end

-- WoW Forever runs the mainline UI, which reads a merchant row through C_MerchantFrame.GetItemInfo (a
-- table). Older clients only have the positional GetMerchantItemInfo.
local function merchantRow(i)
  local modern = api("C_MerchantFrame.GetItemInfo")
  if modern then
    local row = modern(i)
    if type(row) ~= "table" then return nil end
    return row.price, row.stackCount, row.numAvailable, row.hasExtendedCost
  end
  local _, _, price, stack, available, _, _, extendedCost = api("GetMerchantItemInfo")(i)
  return price, stack, available, extendedCost
end

-- MERCHANT_UPDATE refreshes the list during the same visit, so only MERCHANT_SHOW counts a sighting.
local function snapshotVendor(visit)
  local id = noteNpc("npc", "vendor", visit)
  local count = api("GetMerchantNumItems")
  local hasInfo = api("C_MerchantFrame.GetItemInfo") or api("GetMerchantItemInfo")
  local link = api("GetMerchantItemLink")
  if not id or not count or not hasInfo or not link then return end
  -- "available" is what is left right now (-1 for unlimited); "limit" keeps the most ever seen, so
  -- buying the last copy of a limited recipe doesn't erase how many the vendor stocks.
  local previous = catalog().vendor[id]
  local before = previous and previous.items or {}
  local items = {}
  for i = 1, count() do
    local itemId = itemIdOf(link(i))
    local price, stack, available, extendedCost = merchantRow(i)
    if itemId and price then
      local limit = available
      local old = before[itemId]
      if type(available) == "number" and available >= 0 and old and type(old.limit) == "number" and old.limit > available then
        limit = old.limit
      end
      items[itemId] = { price = price, stack = stack, limit = limit, available = available, extended = extendedCost or nil }
    end
  end
  local canRepair = api("CanMerchantRepair")
  if canRepair and canRepair() then catalog().npc[id].services.repair = true end
  catalog().vendor[id] = { t = time(), items = items }
end

local function nonEmpty(value)
  return type(value) == "string" and value ~= "" and value or nil
end

-- WoW Forever runs the mainline trainer UI. GetTrainerServiceInfo returns the name, this character's
-- status ("available", "unavailable" or "used", left out because it isn't a fact about the trainer), the
-- icon, the required level, the sub text ("Rank 4") and a category. There are no header rows: categories
-- group the list instead. GetTrainerServiceStepIndex names the row that teaches a profession's next rank.
local function snapshotTrainer()
  local id = noteNpc("npc", "trainer", true)
  local count = api("GetNumTrainerServices")
  local info = api("GetTrainerServiceInfo")
  if not id or not count or not info then return end
  local cost = api("GetTrainerServiceCost")
  local levelReq = api("GetTrainerServiceLevelReq")
  local skillReq = api("GetTrainerServiceSkillReq")
  local itemLink = api("GetTrainerServiceItemLink")
  local stepIndex = api("GetTrainerServiceStepIndex")
  local step = stepIndex and stepIndex()
  local services = {}
  for i = 1, count() do
    local name, _, _, reqLevel, subText, category = info(i)
    if name then
      local s = { name = name, rank = nonEmpty(subText), category = nonEmpty(category), step = (i == step) or nil }
      if cost then s.cost = cost(i) end
      if type(reqLevel) == "number" then
        s.level = reqLevel
      elseif levelReq then
        s.level = levelReq(i)
      end
      if skillReq then
        local skill, skillRank = skillReq(i)
        if skill then s.skill, s.skillRank = skill, skillRank end
      end
      if itemLink then s.item = itemIdOf(itemLink(i)) end
      services[#services + 1] = s
    end
  end
  -- The trainer window only lists what its filters show (by default, what your class can learn).
  catalog().trainer[id] = { t = time(), services = services, viewer = me }
end

-- Loot is filed under how its window was opened. Kill loot has no spell; these spells open loot of their own,
-- from the same corpse (skinning, pick pocketing) or from a node or chest. The names are the enUS spell
-- names; on another client language every window counts as plain loot. Keying by name, not spell id, keeps
-- every rank of a profession under one source.
local LOOT_SPELLS = {
  ["Skinning"] = true, ["Herb Gathering"] = true, ["Mining"] = true, ["Pick Pocket"] = true,
  ["Fishing"] = true, ["Opening"] = true,
}
local LOOT_SPELL_WINDOW = 2
local lastCast
local lootCounted = {}  -- "<guid>|<action>" already counted this session
local lootActionOf = {} -- guid -> the action its last window was opened with (false for none)

local function spellName(spellId)
  local legacy = api("GetSpellInfo")
  if legacy then return (legacy(spellId)) end
  local modern = api("C_Spell.GetSpellInfo")
  local data = modern and modern(spellId)
  return type(data) == "table" and data.name or nil
end

local function freshAction()
  local now = GetTime and GetTime()
  if lastCast and now and now - lastCast.at <= LOOT_SPELL_WINDOW then return lastCast.spell end
  return nil
end

local function recordLoot()
  local count = api("GetNumLootItems")
  if not count or not current then return end
  local slotLink = api("GetLootSlotLink")
  local slotInfo = api("GetLootSlotInfo")
  local sources = api("GetLootSourceInfo")
  local fallback
  if not sources then
    -- Without per-slot sources, only a dead target is a safe guess.
    local dead = api("UnitIsDead")
    if dead and plain(dead("target")) then fallback = plain(UnitGUID("target")) end
  end
  -- Every slot, coins included, names its sources, so a window with no items still counts as opened.
  local slots, order, known = {}, {}, {}
  for slot = 1, count() do
    local list = {}
    if sources then
      local raw = { sources(slot) }
      for i = 1, #raw, 2 do list[#list + 1] = { guid = raw[i], quantity = tonumber(plain(raw[i + 1])) or 1 } end
    elseif fallback then
      local quantity = slotInfo and tonumber(plain((select(3, slotInfo(slot))))) or 1
      list[1] = { guid = fallback, quantity = quantity }
    end
    slots[#slots + 1] = { item = slotLink and itemIdOf(slotLink(slot)) or nil, sources = list }
    for _, source in ipairs(list) do
      if parseGuid(source.guid) and not known[source.guid] then
        known[source.guid] = true
        order[#order + 1] = source.guid
      end
    end
  end

  local loot = catalog().loot
  local fresh = freshAction()
  local counting = {}
  for _, guid in ipairs(order) do
    -- A fresh loot spell decides the action; a window reopened without one keeps the action it had.
    local action = fresh
    if action == nil and lootActionOf[guid] then action = lootActionOf[guid] end
    lootActionOf[guid] = action or false
    -- A window opened again is not counted twice; skinning a looted corpse is a new action and counts.
    local once = guid .. "|" .. tostring(action or "")
    if not lootCounted[once] then
      lootCounted[once] = true
      local kind, id = parseGuid(guid)
      local key = kind .. ":" .. id .. (action and ("|" .. action) or "")
      local entry = loot[key] or { opens = 0, items = {} }
      loot[key] = entry
      entry.opens = entry.opens + 1
      counting[guid] = entry
    end
  end
  for _, slot in ipairs(slots) do
    if slot.item then
      for _, source in ipairs(slot.sources) do
        local entry = counting[source.guid]
        if entry then
          local item = entry.items[slot.item] or { drops = 0, total = 0 }
          entry.items[slot.item] = item
          item.drops = item.drops + 1
          item.total = item.total + source.quantity
        end
      end
    end
  end
  lastCast = nil
end

local frame = CreateFrame("Frame")
local handlers = {}

function handlers.ADDON_LOADED(name)
  if name ~= ADDON then return end
  SpanreedDB = SpanreedDB or {}
  db = SpanreedDB
  db.schema = SCHEMA
  db.id = db.id or newId()
  db.nextSeq = db.nextSeq or 1
  db.events = db.events or {}
  prune()
  openGeneration()
end

function handlers.PLAYER_LOGIN()
  local realm = GetNormalizedRealmName and GetNormalizedRealmName() or GetRealmName()
  me = UnitName("player") .. "-" .. (realm or "?")
  lastMoney = GetMoney()
  local _, class = UnitClass("player")
  push("login", { level = UnitLevel("player"), class = class, money = lastMoney, zone = zoneName(), map = mapId() })
  if db.probed ~= probeKey() then probe() end
end

function handlers.PLAYER_LOGOUT()
  push("logout", { money = GetMoney(), zone = zoneName() })
  db.savedAt = time()
end

function handlers.PLAYER_MONEY()
  local money = GetMoney()
  local delta = money - (lastMoney or money)
  lastMoney = money
  if delta ~= 0 then push("money", { money = money, delta = delta }) end
end

function handlers.ZONE_CHANGED_NEW_AREA()
  push("zone", { zone = zoneName(), map = mapId() })
end

function handlers.PLAYER_LEVEL_UP(level)
  push("level", { level = level })
end

function handlers.QUEST_ACCEPTED(a, b)
  -- Retail passes (questId); older clients pass (questLogIndex, questId).
  local questId = b or a
  push("quest_accepted", { quest = questId, title = questTitle(questId) })
end

function handlers.QUEST_TURNED_IN(questId, xp, money)
  push("quest_done", { quest = questId, title = questTitle(questId), xp = xp, reward = money })
end

function handlers.CHAT_MSG_LOOT(text, playerName)
  if not text or not playerName then return end
  if Ambiguate(playerName, "short") ~= UnitName("player") then return end
  local itemId = text:match("|Hitem:(%d+)")
  if not itemId then return end
  local name = text:match("|h%[(.-)%]|h")
  local count = tonumber(text:match("x(%d+)%.?$")) or 1
  push("loot", { item = tonumber(itemId), name = name, count = count })
end

function handlers.PLAYER_TARGET_CHANGED()
  local close = api("CheckInteractDistance")
  noteNpc("target", nil, close and close("target", 3) or false)
end

function handlers.MERCHANT_SHOW() snapshotVendor(true) end
function handlers.MERCHANT_UPDATE() snapshotVendor(false) end
function handlers.TRAINER_SHOW() snapshotTrainer() end
function handlers.GOSSIP_SHOW() noteNpc("npc", "gossip", true) end
function handlers.TAXIMAP_OPENED() noteNpc("npc", "flight", true) end
function handlers.BANKFRAME_OPENED() noteNpc("npc", "banker", true) end
function handlers.AUCTION_HOUSE_SHOW() noteNpc("npc", "auctioneer", true) end
function handlers.LOOT_OPENED() recordLoot() end
function handlers.UNIT_SPELLCAST_SUCCEEDED(unit, _, spellId)
  if unit ~= "player" or type(spellId) ~= "number" or not GetTime then return end
  local name = spellName(spellId)
  if name and LOOT_SPELLS[name] then lastCast = { spell = name, at = GetTime() } end
end

function handlers.PLAYER_DEAD()
  push("death", { zone = zoneName() })
end

frame:SetScript("OnEvent", function(_, event, ...)
  local handler = handlers[event]
  if handler then handler(...) end
end)
for event in pairs(handlers) do frame:RegisterEvent(event) end

SLASH_SPANREED1 = "/spanreed"
SlashCmdList.SPANREED = function(msg)
  msg = (msg or ""):lower()
  if msg == "sync" then
    -- A reload makes the game write SpanreedDB now, so the client syncs without logging out.
    ReloadUI()
  elseif msg == "probe" then
    if not db then return end
    local present, total, missing = probe()
    print(string.format("|cffff6f91Spanreed|r: %d of %d game APIs present. Missing: %s. Type /spanreed sync to send the result.",
      present, total, #missing > 0 and table.concat(missing, ", ") or "none"))
  else
    local pending = db and #db.events or 0
    print(string.format("|cffff6f91Spanreed|r: %d events waiting, last acknowledged #%s. Type /spanreed sync to send them now.",
      pending, tostring(db and db.acked or 0)))
  end
end
