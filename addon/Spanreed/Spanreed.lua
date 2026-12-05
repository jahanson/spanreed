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
  "UnitGUID", "UnitClassification", "UnitCreatureType", "UnitReaction", "CombatLogGetCurrentEventInfo",
  -- Vendors
  "GetMerchantNumItems", "GetMerchantItemInfo", "GetMerchantItemLink", "GetMerchantItemCostInfo",
  "C_MerchantFrame.GetItemInfo",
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
