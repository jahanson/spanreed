
SpanreedDB = {
	["catalog"] = {
		["gen"] = 1,
		["gens"] = {
			{
				["loot"] = {
					["npc:299"] = {
						["items"] = {
							[2672] = {
								["drops"] = 1,
								["total"] = 2,
							},
							[7073] = {
								["drops"] = 1,
								["total"] = 1,
							},
						},
						["opens"] = 1,
					},
					["npc:299|Skinning"] = {
						["items"] = {
							[7286] = {
								["drops"] = 1,
								["total"] = 1,
							},
						},
						["opens"] = 1,
					},
					["npc:524"] = {
						["items"] = {
						},
						["opens"] = 1,
					},
				},
				["npc"] = {
					[1103] = {
						["class"] = "normal",
						["maxLevel"] = 12,
						["minLevel"] = 12,
						["name"] = "Eldrin",
						["reaction"] = 4,
						["seen"] = {
							["37:83:130"] = 1,
						},
						["services"] = {
							["trainer"] = true,
						},
						["t"] = 1764900012,
						["type"] = "Humanoid",
					},
					[1250] = {
						["class"] = "normal",
						["maxLevel"] = 10,
						["minLevel"] = 10,
						["name"] = "Drake Lindgren",
						["reaction"] = 4,
						["seen"] = {
							["37:83:130"] = 1,
						},
						["services"] = {
							["repair"] = true,
							["vendor"] = true,
						},
						["t"] = 1764900010,
						["type"] = "Humanoid",
					},
					[299] = {
						["class"] = "normal",
						["maxLevel"] = 2,
						["minLevel"] = 2,
						["name"] = "Diseased Young Wolf",
						["reaction"] = 2,
						["seen"] = {
							["37:83:130"] = 1,
						},
						["t"] = 1764900014,
						["type"] = "Beast",
					},
				},
				["t"] = 1764900002,
				["trainer"] = {
					[1103] = {
						["services"] = {
							{
								["cost"] = 500,
								["level"] = 10,
								["name"] = "Journeyman Tailoring",
								["skill"] = "Tailoring",
								["skillRank"] = 50,
								["step"] = true,
								["t"] = 1764900013,
							}, -- [1]
							{
								["category"] = "Pants",
								["cost"] = 50,
								["item"] = 4343,
								["level"] = 5,
								["name"] = "Brown Linen Pants",
								["skill"] = "Tailoring",
								["skillRank"] = 30,
								["t"] = 1764900013,
							}, -- [2]
							{
								["category"] = "Frost",
								["cost"] = 100,
								["level"] = 10,
								["name"] = "Frost Armor",
								["rank"] = "Rank 2",
								["t"] = 1764900013,
							}, -- [3]
						},
						["t"] = 1764900013,
						["viewer"] = "Veriwind-Horizon",
					},
				},
				["vendor"] = {
					[1250] = {
						["items"] = {
							[2320] = {
								["available"] = -1,
								["limit"] = -1,
								["price"] = 10,
								["stack"] = 1,
								["t"] = 1764900011,
							},
							[6270] = {
								["available"] = 0,
								["limit"] = 1,
								["price"] = 200,
								["stack"] = 1,
								["t"] = 1764900011,
							},
						},
						["t"] = 1764900011,
					},
				},
			}, -- [1]
		},
		["v"] = 1,
	},
	["events"] = {
		{
			["c"] = "Veriwind-Horizon",
			["class"] = "MAGE",
			["k"] = "login",
			["level"] = 42,
			["map"] = 37,
			["money"] = 123456,
			["seq"] = 1,
			["t"] = 1764900003,
			["zone"] = "Elwynn Forest",
		}, -- [1]
		{
			["apis"] = {
				["C_Container.GetContainerItemInfo"] = false,
				["C_Container.GetContainerNumSlots"] = false,
				["C_GossipInfo.GetOptions"] = false,
				["C_Item.GetItemInfo"] = false,
				["C_Map.GetBestMapForUnit"] = true,
				["C_Map.GetMapInfo"] = false,
				["C_Map.GetPlayerMapPosition"] = true,
				["C_MerchantFrame.GetItemInfo"] = true,
				["C_QuestLog.GetAllCompletedQuestIDs"] = false,
				["C_QuestLog.IsQuestFlaggedCompleted"] = false,
				["C_Reputation.GetFactionDataByIndex"] = false,
				["C_Spell.GetSpellInfo"] = true,
				["C_TaxiMap.GetAllTaxiNodes"] = false,
				["C_TradeSkillUI.GetAllRecipeIDs"] = false,
				["CanMerchantRepair"] = true,
				["CheckInteractDistance"] = true,
				["CombatLogGetCurrentEventInfo"] = false,
				["GetContainerItemInfo"] = false,
				["GetFactionInfo"] = false,
				["GetGossipOptions"] = false,
				["GetInboxNumItems"] = false,
				["GetInstanceInfo"] = false,
				["GetItemInfo"] = false,
				["GetLootSlotInfo"] = true,
				["GetLootSlotLink"] = true,
				["GetLootSourceInfo"] = true,
				["GetMerchantItemCostInfo"] = false,
				["GetMerchantItemInfo"] = false,
				["GetMerchantItemLink"] = true,
				["GetMerchantNumItems"] = true,
				["GetNumCrafts"] = false,
				["GetNumFactions"] = false,
				["GetNumLootItems"] = true,
				["GetNumSkillLines"] = false,
				["GetNumTradeSkills"] = false,
				["GetNumTrainerServices"] = true,
				["GetPlayerMapPosition"] = false,
				["GetQuestID"] = false,
				["GetQuestLogRewardInfo"] = false,
				["GetQuestsCompleted"] = false,
				["GetSkillLineInfo"] = false,
				["GetSpellInfo"] = false,
				["GetTradeSkillInfo"] = false,
				["GetTradeSkillItemLink"] = false,
				["GetTrainerServiceCost"] = true,
				["GetTrainerServiceInfo"] = true,
				["GetTrainerServiceItemLink"] = true,
				["GetTrainerServiceLevelReq"] = false,
				["GetTrainerServiceSkillReq"] = true,
				["NumTaxiNodes"] = false,
				["TaxiNodeName"] = false,
				["UnitClassification"] = true,
				["UnitCreatureType"] = true,
				["UnitGUID"] = true,
				["UnitIsDead"] = true,
				["UnitPlayerControlled"] = true,
				["UnitReaction"] = true,
			},
			["build"] = "71309",
			["c"] = "Veriwind-Horizon",
			["interface"] = 16001,
			["k"] = "probe",
			["probe"] = 1,
			["seq"] = 2,
			["t"] = 1764900004,
			["version"] = "1.60.1",
		}, -- [2]
		{
			["c"] = "Veriwind-Horizon",
			["delta"] = 500,
			["k"] = "money",
			["money"] = 123956,
			["seq"] = 3,
			["t"] = 1764900005,
		}, -- [3]
		{
			["c"] = "Veriwind-Horizon",
			["count"] = 2,
			["item"] = 2589,
			["k"] = "loot",
			["name"] = "Linen Cloth",
			["seq"] = 4,
			["t"] = 1764900006,
		}, -- [4]
		{
			["c"] = "Veriwind-Horizon",
			["k"] = "quest_accepted",
			["quest"] = 783,
			["seq"] = 5,
			["t"] = 1764900007,
			["title"] = "A Threat Within",
		}, -- [5]
		{
			["c"] = "Veriwind-Horizon",
			["k"] = "logout",
			["money"] = 123956,
			["seq"] = 6,
			["t"] = 1764900015,
			["zone"] = "Elwynn Forest",
		}, -- [6]
	},
	["id"] = "69323ca1ffffffff9474ba98",
	["nextSeq"] = 7,
	["probed"] = "1:71309",
	["savedAt"] = 1764900016,
	["schema"] = 1,
}
