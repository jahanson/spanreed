-- Spanreed: records play events into SavedVariables (SpanreedDB).
-- The game writes SpanreedDB to disk at /reload, logout or disconnect. The Spanreed desktop
-- client reads that file, then writes the Spanreed_Link addon with the highest event it kept.
-- On the next load we drop everything up to that sequence number, so the file stays small and
-- nothing is sent twice.
local ADDON = ...
local SCHEMA = 1
local MAX_EVENTS = 5000

local db
local me, myName
local lastMoney

local function newId()
  return string.format("%08x%08x", time(), math.random(0, 0x7fffffff))
end

-- Realmed clients use Name-Realm. Forever has no realm, and only the pair of given name and surname is unique.
local function realmName(value)
  if type(value) ~= "string" or (_G.issecretvalue and _G.issecretvalue(value)) then return nil end
  local name = value:gsub("[%s%-]", "")
  return name ~= "" and name or nil
end
local function character()
  local getName = UnitNameUnmodified or UnitName
  local name, surname = getName("player")
  if RegionalUniqueNamesEnabled and RegionalUniqueNamesEnabled() then
    if type(surname) == "string" and not (_G.issecretvalue and issecretvalue(surname)) and surname ~= "" then
      local full = name .. " " .. surname
      return full, full, name
    end
    local full = GetUnitName and GetUnitName("player", false)
    if type(full) == "string" and not (_G.issecretvalue and issecretvalue(full)) and full:find(" ", 1, true) then
      return full, full, name
    end
    return name -- retain the event's given name until its owner can be identified for holdings
  end
  local realm = realmName(GetNormalizedRealmName and GetNormalizedRealmName()) or realmName(GetRealmName())
  return realm and (name .. "-" .. realm) or name, name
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
  if unit == "target" and InCombatLockdown and not InCombatLockdown() then
    local distance = api("CheckInteractDistance")
    near = distance and plain(distance(unit, 3))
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
  -- The current list can be filtered, and uncached rows may have no link or item info yet.
  local items = previous and previous.items or {}
  local observedAt = time()
  for _, item in pairs(items) do
    item.t = item.t or previous.t -- older snapshots only dated the enclosing record
  end
  for i = 1, count() do
    local itemId = itemIdOf(link(i))
    local price, stack, available, extendedCost = merchantRow(i)
    if itemId and price then
      local limit = available
      local old = items[itemId]
      if type(available) == "number" and available >= 0 and old and type(old.limit) == "number" and old.limit > available then
        limit = old.limit
      end
      items[itemId] = { t = observedAt, price = price, stack = stack, limit = limit, available = available,
        extended = extendedCost or nil }
    end
  end
  local canRepair = api("CanMerchantRepair")
  if canRepair and canRepair() then catalog().npc[id].services.repair = true end
  catalog().vendor[id] = { t = observedAt, items = items }
end

local function nonEmpty(value)
  return type(value) == "string" and value ~= "" and value or nil
end

local function serviceKey(name, rank)
  return name .. "\031" .. (rank or "")
end

local function snapshotTrainer(id)
  local count = api("GetNumTrainerServices")
  local info = api("GetTrainerServiceInfo")
  if not id or not count or not info then return end
  local cost = api("GetTrainerServiceCost")
  local levelReq = api("GetTrainerServiceLevelReq")
  local skillReq = api("GetTrainerServiceSkillReq")
  local itemLink = api("GetTrainerServiceItemLink")
  local stepIndex = api("GetTrainerServiceStepIndex")
  local step = stepIndex and stepIndex()
  local previous = catalog().trainer[id]
  local services = previous and previous.services or {}
  local observedAt = time()
  local byKey = {}
  for _, service in ipairs(services) do
    service.t = service.t or previous.t
    byKey[serviceKey(service.name, service.rank)] = service
    -- Mainline highlights only the current viewer's next profession rank.
    if stepIndex then service.step = nil end
  end
  local header
  for i = 1, count() do
    -- Mainline returns name, status, icon, level, rank, category. Classic Era returns
    -- name, rank, status, expanded and interleaves headers with the services.
    local name, second, third, reqLevel, rank, category = info(i)
    if third == "header" then
      header = name
    elseif name then
      local isClassic = third == "available" or third == "unavailable" or third == "used"
      if isClassic then
        rank, category, reqLevel = second, header, nil
      end
      rank = nonEmpty(rank)
      local key = serviceKey(name, rank)
      local s = byKey[key]
      if not s then
        s = { name = name, rank = rank }
        byKey[key] = s
        services[#services + 1] = s
      end
      s.t = observedAt
      s.category = nonEmpty(category) or s.category
      s.step = (i == step) or nil
      if cost then s.cost = cost(i) or s.cost end
      if type(reqLevel) == "number" then
        s.level = reqLevel
      elseif levelReq then
        s.level = levelReq(i) or s.level
      end
      if skillReq then
        local skill, skillRank = skillReq(i)
        if skill then s.skill, s.skillRank = skill, skillRank end
      end
      if itemLink then s.item = itemIdOf(itemLink(i)) or s.item end
    end
  end
  -- Keep prior observations when the current viewer or their filters hide a service.
  catalog().trainer[id] = { t = observedAt, services = services, viewer = me }
end

-- One base spell per action supplies the local name shared by its ranks. The values are the
-- existing catalog keys, so observations from different ranks and client languages merge.
local LOOT_SPELLS = {
  [8613] = "Skinning", [2366] = "Herb Gathering", [2575] = "Mining",
  [921] = "Pick Pocket", [7620] = "Fishing", [3365] = "Opening",
}
local localizedActions, unresolvedSpells = {}, {}
for id, action in pairs(LOOT_SPELLS) do unresolvedSpells[id] = action end
local LOOT_SPELL_WINDOW = 2
local lastCast
local lootActionOf = {} -- guid -> last counted action, false for ordinary corpse or object loot
local unfinishedNodes = {} -- ores or herbs still in an observed gathering window
local openNodes = {}

local function spellName(spellId)
  local legacy = api("GetSpellInfo")
  if legacy then return plain((legacy(spellId))) end
  local modern = api("C_Spell.GetSpellInfo")
  local data = modern and modern(spellId)
  return type(data) == "table" and plain(data.name) or nil
end

local function lootSpellAction(spellId)
  if LOOT_SPELLS[spellId] then return LOOT_SPELLS[spellId] end
  local name = spellName(spellId)
  if not name then return nil end
  if not localizedActions[name] then
    for id, action in pairs(unresolvedSpells) do
      local localized = spellName(id)
      if localized then
        localizedActions[localized] = action
        unresolvedSpells[id] = nil
      end
    end
  end
  return localizedActions[name]
end

local function addLootSource(window, guid, slot, item, quantity)
  local kind, id = parseGuid(guid)
  if not kind then return end -- includes secret GUIDs, which cannot be used as table keys
  local source = window[guid]
  if not source then
    source = { kind = kind, id = id, items = {} }
    window[guid] = source
  end
  quantity = tonumber(plain(quantity)) or 1
  if kind == "object" and slot then
    source.slots = source.slots or {}
    source.slots[slot] = { item = item, quantity = quantity }
  end
  if item then
    local amounts = source.items[item] or { drops = 0, total = 0 }
    source.items[item] = amounts
    amounts.drops = amounts.drops + 1
    amounts.total = amounts.total + quantity
  end
end

local function newGatherYield(guid, source)
  local previous = unfinishedNodes[guid]
  if not previous then return true end
  -- A cast can reopen an incompletely looted vein. Another miner may also have taken the
  -- remainder since we closed it; a newly visible item or larger quantity proves a new roll.
  for id, amounts in pairs(source.items) do
    if not previous.items[id] or amounts.total > previous.items[id].total then return true end
  end
  return false
end

local function gatheredSlot(slot)
  for guid, node in pairs(openNodes) do
    local taken = node.slots[slot]
    if taken then
      node.slots[slot] = nil
      if taken.item then node.items[taken.item].total = node.items[taken.item].total - taken.quantity end
      if not next(node.slots) then
        unfinishedNodes[guid] = nil
        openNodes[guid] = nil
      end
    end
  end
end

local function stillAlive(guid, unit)
  return UnitGUID and plain(UnitGUID(unit)) == guid and UnitIsDead and plain(UnitIsDead(unit)) == false
end

-- Without slot sources (including a completely empty window), prefer the interact target. An
-- inventory bag, a bobber or a gathering node can all be opened with an unrelated corpse selected.
local function fallbackLootGuid(action, fishing)
  if not UnitGUID then return nil end
  local guid = UnitGUID("softinteract")
  if secret(guid) then return nil end
  local unit = guid and "softinteract" or "target"
  guid = guid or plain(UnitGUID(unit))
  local kind = parseGuid(guid)
  if kind == "object" then
    if fishing or action == "Mining" or action == "Herb Gathering" or action == "Opening" then return guid end
  elseif kind == "npc" and not fishing and UnitIsDead and npcIdOf(unit) then
    local dead = plain(UnitIsDead(unit))
    if action == "Pick Pocket" and dead == false then return guid end
    if dead and (not action or action == "Skinning") then return guid end
  end
end

local function recordLoot(isFromItem)
  openNodes = {}
  local cast = lastCast
  lastCast = nil
  local count = api("GetNumLootItems")
  if not current or isFromItem or not count then return end
  local fishing = IsFishingLoot and plain(IsFishingLoot())
  local fresh
  if cast and (GetTime() - cast.at <= LOOT_SPELL_WINDOW or (fishing and cast.action == "Fishing")) then
    fresh = cast.action
    if fresh == "Fishing" and fishing == false then fresh = nil end
  end
  local slots = count()
  local slotLink = api("GetLootSlotLink")
  local slotInfo = api("GetLootSlotInfo")
  local sources = api("GetLootSourceInfo")
  local fallback
  if slots == 0 or not sources then fallback = fallbackLootGuid(fresh, fishing) end
  local window = {}
  if slots == 0 and fallback then addLootSource(window, fallback) end
  for slot = 1, slots do
    local item = slotLink and itemIdOf(slotLink(slot))
    if sources then
      local raw = { sources(slot) }
      for i = 1, #raw, 2 do
        addLootSource(window, raw[i], slot, item, raw[i + 1])
      end
    elseif fallback then
      addLootSource(window, fallback, slot, item, slotInfo and select(3, slotInfo(slot)))
    end
  end

  if not next(window) then return end
  local loot = catalog().loot
  for guid, source in pairs(window) do
    local previous = lootActionOf[guid]
    local action = fishing and "Fishing" or fresh or previous or false
    if not fresh and action == "Pick Pocket" and not stillAlive(guid, "target") and not stillAlive(guid, "mouseover") then
      action = false -- opening this mob's corpse after picking its pocket
    end
    local newTap = source.kind == "object" and fresh == "Fishing"
    if source.kind == "object" and (action == "Mining" or action == "Herb Gathering") and source.slots then
      newTap = fresh == action and newGatherYield(guid, source)
      unfinishedNodes[guid] = source
      openNodes[guid] = source
    end
    if action ~= previous or newTap then
      lootActionOf[guid] = action
      local key = source.kind .. ":" .. source.id .. (action and ("|" .. action) or "")
      local entry = loot[key] or { opens = 0, items = {} }
      loot[key] = entry
      entry.opens = entry.opens + 1
      for id, amounts in pairs(source.items) do
        local item = entry.items[id] or { drops = 0, total = 0 }
        entry.items[id] = item
        item.drops = item.drops + amounts.drops
        item.total = item.total + amounts.total
      end
    end
  end
end

-- Inventory: what each character carries, for the client's item database (SpanreedDB.inventory[character]).
-- Each place is a snapshot { t = time, items = { [itemID] = count } } that the next scan replaces. Bags and
-- equipped items can be read at any time. WoW Forever's bank is the mainline tabbed bank: its character tabs
-- and the account-wide warband bank (SpanreedDB.warband) can only be read while the bank is open.
-- SpanreedDB.items keeps each item's details from C_Item.GetItemInfo, loading uncached items on request.
local BAGS = { -1, 0, 1, 2, 3, 4, 5 } -- keyring, backpack, four bags, reagent bag; absent ones have 0 slots
local bankOpen
local itemRequests = {}
local itemsRead = {} -- refresh full details once per session, including after hotfixes or a language change

local function noteItem(id, slot)
  if not db or type(id) ~= "number" or itemsRead[id] then return end
  db.items = db.items or {}
  local known = db.items[id]
  local getInfo = api("C_Item.GetItemInfo")
  local name, quality, level, minLevel, kind, subKind, stack, equip, icon, price, classId, subclassId, bind
  if getInfo then
    local _
    name, _, quality, level, minLevel, kind, subKind, stack, equip, icon, price, classId, subclassId, bind = getInfo(id)
  end
  name = plain(name)
  if type(name) ~= "string" or name == "" then
    -- Not in the game's item cache yet: keep what the bag slot showed and ask the game to load the rest.
    if not known and slot then
      db.items[id] = { name = plain(slot.itemName), quality = plain(slot.quality), icon = plain(slot.iconFileID), t = time() }
    end
    local request = api("C_Item.RequestLoadItemDataByID")
    if request and not itemRequests[id] then
      itemRequests[id] = true
      request(id)
    end
    return
  end
  equip = plain(equip)
  itemsRead[id] = true
  db.items[id] = {
    name = name, quality = plain(quality), level = plain(level), minLevel = plain(minLevel), type = plain(kind),
    subtype = plain(subKind), stack = plain(stack), equip = equip ~= "" and equip or nil, icon = plain(icon),
    price = plain(price), class = plain(classId), subclass = plain(subclassId), bind = plain(bind),
    full = true, t = time(),
  }
end

local function addCount(counts, id, count)
  if type(id) ~= "number" then return end
  counts[id] = (counts[id] or 0) + (type(count) == "number" and count > 0 and count or 1)
end

local function countSlots(counts, bag, slots, slotInfo)
  for slot = 1, slots do
    local info = slotInfo(bag, slot)
    if type(info) == "table" then
      local id = plain(info.itemID)
      addCount(counts, id, plain(info.stackCount))
      noteItem(id, info)
    end
  end
end

local function containerCounts(bags)
  local counts = {}
  local numSlots, slotInfo = api("C_Container.GetContainerNumSlots"), api("C_Container.GetContainerItemInfo")
  if not numSlots or not slotInfo then return counts end
  for _, bag in ipairs(bags) do
    countSlots(counts, bag, plain(numSlots(bag)) or 0, slotInfo)
  end
  return counts
end

-- Worn gear, plus the bags themselves in their bag slots.
local function equippedCounts()
  local counts = {}
  local itemId = api("GetInventoryItemID")
  if not itemId then return counts end
  for slot = _G.INVSLOT_FIRST_EQUIPPED or 1, _G.INVSLOT_LAST_EQUIPPED or 19 do
    local id = plain(itemId("player", slot))
    addCount(counts, id, 1)
    noteItem(id)
  end
  local bagSlot = api("C_Container.ContainerIDToInventoryID")
  if bagSlot then
    for bag = 1, 5 do
      local ok, slot = pcall(bagSlot, bag)
      local id = ok and slot and plain(itemId("player", slot))
      addCount(counts, id, 1)
      noteItem(id)
    end
  end
  return counts
end

local function holdings()
  db.inventory = db.inventory or {}
  local mine = db.inventory[me] or {}
  db.inventory[me] = mine
  return mine
end

local function resolveCharacter()
  if myName then return true end
  local legacyName
  me, myName, legacyName = character()
  -- Preview builds stored holdings under the given name, sometimes with a synthetic realm suffix.
  -- Either alt could have contributed, so retire these exact keys and rescan under each full name.
  if legacyName and db.inventory then
    local prefix = legacyName .. "-"
    for key in pairs(db.inventory) do
      if key == legacyName or (type(key) == "string" and key:sub(1, #prefix) == prefix) then
        db.retiredInventory = db.retiredInventory or {}
        db.retiredInventory[key] = true
        db.inventory[key] = nil
      end
    end
  end
  return myName ~= nil
end

local function scanBags()
  if not db or not me or not resolveCharacter() then return end
  local mine = holdings()
  mine.bags = { t = time(), items = containerCounts(BAGS) }
  mine.equipped = { t = time(), items = equippedCounts() }
end

local function bankCounts(bankType, socketBag)
  local canView, tabs = api("C_Bank.CanViewBank"), api("C_Bank.FetchPurchasedBankTabData")
  if bankType == nil or not canView or not tabs or not canView(bankType) then return nil end
  local purchased = tabs(bankType)
  local numPurchased = api("C_Bank.FetchNumPurchasedBankTabs")
  if type(purchased) ~= "table" or #purchased == 0 or (numPurchased and #purchased ~= numPurchased(bankType)) then return nil end
  local numSlots, slotInfo = api("C_Container.GetContainerNumSlots"), api("C_Container.GetContainerItemInfo")
  if not numSlots or not slotInfo then return nil end
  local useBags = api("C_Bank.ShouldUsePlayerBagsInBank")
  local hasSockets = useBags and useBags()
  local counts = {}
  for slot, tab in ipairs(purchased) do
    local id = plain(tab.ID)
    if type(id) ~= "number" then return nil end
    local slots = plain(numSlots(id))
    if type(slots) ~= "number" then return nil end
    -- Tab 1 is the bank itself. On Forever, a purchased socket beyond it can legitimately have no bag.
    if hasSockets and slot > 1 then
      if not socketBag or not ItemLocation or not C_Item or not C_Item.DoesItemExist or not C_Item.GetItemID then return nil end
      local location = ItemLocation:CreateFromBagAndSlot(socketBag, slot)
      if C_Item.DoesItemExist(location) then
        local bagId = plain(C_Item.GetItemID(location))
        if not bagId or slots == 0 then return nil end -- the equipped bag or its contents haven't loaded
        addCount(counts, bagId, 1)
        noteItem(bagId)
      elseif slots > 0 then
        return nil -- the contents arrived before the socketed bag
      end
    elseif slots == 0 then
      return nil -- ordinary purchased tabs always have slots once loaded
    end
    countSlots(counts, id, slots, slotInfo)
  end
  return counts
end

local function scanBank()
  if not db or not me or not bankOpen or not resolveCharacter() then return end
  local types = _G.Enum and Enum.BankType
  if not types then return end
  local bags = Enum.BagIndex or {}
  local character = bankCounts(types.Character, bags.Characterbanktab)
  if character then holdings().bank = { t = time(), items = character } end
  local accountBankEnabled = api("C_PlayerInfo.IsAccountBankEnabled")
  if accountBankEnabled and not accountBankEnabled() then return end
  local warband = bankCounts(types.Account, bags.Accountbanktab)
  if warband then db.warband = { t = time(), by = me, items = warband } end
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

-- A reload ends the addon's session while the player stays logged in.
local pendingReload
local callingSync
local leavingWorld
local loggedIn

local function expectReload(sync)
  local request = { sync = sync }
  pendingReload = request
  -- Reload has no success result. If the old UI keeps running, discard this attempt.
  C_Timer.After(0, function()
    if pendingReload == request and not leavingWorld then pendingReload = nil end
  end)
end

local function onReload()
  if not callingSync then expectReload() end
end

if hooksecurefunc then
  if C_UI and C_UI.Reload then
    hooksecurefunc(C_UI, "Reload", onReload) -- Forever's global ReloadUI delegates here.
  else
    hooksecurefunc("ReloadUI", onReload)
  end
  if UIReload then hooksecurefunc("UIReload", onReload) end -- Called directly by the Settings panel.
end

local function pushLogin()
  loggedIn = true
  local _, class = UnitClass("player")
  push("login", { level = UnitLevel("player"), class = class, money = lastMoney, zone = zoneName(), map = mapId() })
end

function handlers.PLAYER_LOGIN()
  resolveCharacter()
  lastMoney = GetMoney()
  local reloaded = db.reloading
  db.reloading = nil
  if not reloaded then pushLogin() end
  if db.probed ~= probeKey() then probe() end
  scanBags()
end

function handlers.PLAYER_ENTERING_WORLD(isInitialLogin)
  leavingWorld = nil
  pendingReload = nil
  -- A fresh login is always recorded, even if a reload was written but never happened.
  if isInitialLogin and not loggedIn then pushLogin() end
end

function handlers.PLAYER_LEAVING_WORLD()
  leavingWorld = true
end

function handlers.PLAYER_LOGOUT()
  scanBags()
  if pendingReload then
    push("reload", { sync = pendingReload.sync, money = GetMoney(), zone = zoneName() })
    db.reloading = true
  else
    push("logout", { money = GetMoney(), zone = zoneName() })
    db.reloading = nil
  end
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

function handlers.CHAT_MSG_LOOT(text, playerName, ...)
  if not me or not plain(text) then return end
  local resolved = resolveCharacter()
  local sender = plain(select(10, ...)) -- CHAT_MSG_LOOT argument 12
  local player = sender and UnitGUID and plain(UnitGUID("player"))
  if sender and sender ~= "" and player then
    -- The GUID identifies this character even before the surname is known. The event then keeps the
    -- given name, like every other event, rather than losing loot that can't be read again later.
    if sender ~= player then return end
  else
    -- A given name alone could belong to an alt or a group member, so the name check needs the surname.
    if not resolved then return end
    local name = plain(playerName)
    -- Regional names already identify the player even if chat appends its synthetic realm.
    if name and RegionalUniqueNamesEnabled and RegionalUniqueNamesEnabled() then name = name:match("^[^-]+") end
    if name ~= me and name ~= myName then return end
  end
  local itemId = text:match("|Hitem:(%d+)")
  if not itemId then return end
  local name = text:match("|h%[(.-)%]|h")
  local count = tonumber(text:match("x(%d+)%.?$")) or 1
  push("loot", { item = tonumber(itemId), name = name, count = count })
  noteItem(tonumber(itemId))
end

function handlers.PLAYER_TARGET_CHANGED()
  noteNpc("target")
end

function handlers.MERCHANT_SHOW() snapshotVendor(true) end
function handlers.MERCHANT_UPDATE() snapshotVendor(false) end
local currentTrainer
function handlers.TRAINER_SHOW()
  currentTrainer = noteNpc("npc", "trainer", true)
  snapshotTrainer(currentTrainer)
end
function handlers.TRAINER_UPDATE() snapshotTrainer(currentTrainer) end
function handlers.TRAINER_SERVICE_INFO_NAME_UPDATE() snapshotTrainer(currentTrainer) end
function handlers.TRAINER_CLOSED() currentTrainer = nil end
function handlers.GOSSIP_SHOW() noteNpc("npc", "gossip", true) end
function handlers.TAXIMAP_OPENED() noteNpc("npc", "flight", true) end
function handlers.BANKFRAME_OPENED()
  noteNpc("npc", "banker", true)
  bankOpen = true
  scanBank()
end
function handlers.BANKFRAME_CLOSED()
  scanBank() -- last chance if the bank is still viewable; otherwise keep the latest complete scan
  bankOpen = nil
end
function handlers.PLAYERBANKSLOTS_CHANGED() scanBank() end
if api("C_Bank.FetchPurchasedBankTabData") then
  handlers.BANK_TABS_CHANGED = scanBank
  handlers.BAG_CONTAINER_UPDATE = scanBank
  handlers.PLAYER_ACCOUNT_BANK_TAB_SLOTS_CHANGED = scanBank
end
function handlers.BAG_UPDATE_DELAYED()
  scanBags()
  scanBank() -- bank tabs are bags too; this only reads them while the bank is open
end
function handlers.PLAYER_EQUIPMENT_CHANGED() scanBags() end
function handlers.GET_ITEM_INFO_RECEIVED(itemId, success)
  if not itemRequests[itemId] then return end
  itemRequests[itemId] = nil
  if success then noteItem(itemId) end
end
function handlers.AUCTION_HOUSE_SHOW() noteNpc("npc", "auctioneer", true) end
function handlers.LOOT_OPENED(_, isFromItem) recordLoot(isFromItem) end
function handlers.LOOT_SLOT_CLEARED(slot) gatheredSlot(slot) end
function handlers.LOOT_CLOSED() openNodes = {} end
function handlers.UNIT_SPELLCAST_SUCCEEDED(unit, _, spellId)
  spellId = plain(spellId)
  if plain(unit) ~= "player" or type(spellId) ~= "number" or not GetTime then return end
  local action = lootSpellAction(spellId)
  if action then lastCast = { action = action, at = GetTime() } end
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
    expectReload(true)
    callingSync = true
    local ok, err = pcall(ReloadUI)
    callingSync = nil
    if not ok then
      pendingReload = nil
      error(err, 0)
    end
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
