namespace QuestScript.Quests;

/// <summary>What a parameter holds, for the editor.</summary>
public enum ParamKind
{
    /// <summary>A number (or a name standing for one).</summary>
    Number,
    /// <summary>A string literal.</summary>
    Text,
    /// <summary>A constant name from define.sct (a dropdown) or a number.</summary>
    Constant,
    /// <summary>The quest's id variable (QUESTID): not edited.</summary>
    QuestId,
    /// <summary>The number of rows of a group: derived from the rows.</summary>
    Count,
    /// <summary>Rows of values (the count is another parameter).</summary>
    Group,
}

/// <summary>What a text parameter names (the editor offers the reference data's code names).</summary>
public enum RefKind { None, Npc, Monster, Item, Quest, Text, MenuKey, Function, Theme, HandlerKey }

public sealed record ParamSpec(string Key, string Label, ParamKind Kind)
{
    public RefKind Ref { get; init; }
    /// <summary>The define.sct prefix of the constants offered (MISSION_TYPE_, QSC_ ...).</summary>
    public string? ConstantPrefix { get; init; }
    /// <summary>Extra names offered besides the constants (QM_CONVERSATION is set by the scripts).</summary>
    public string[] Suggestions { get; init; } = [];
    /// <summary>For a Count: the key of the group it counts.</summary>
    public string? CountOf { get; init; }
    /// <summary>For a Group: the columns of a row.</summary>
    public ParamSpec[] Columns { get; init; } = [];
    public string? Tip { get; init; }
    /// <summary>The value of a new command (Lua source of an expression).</summary>
    public string Default { get; init; } = "0";

    public static ParamSpec Num(string key, string label, string? tip = null, string def = "0") =>
        new(key, label, ParamKind.Number) { Tip = tip, Default = def };

    public static ParamSpec Str(string key, string label, RefKind r = RefKind.None, string? tip = null, string def = "\"\"") =>
        new(key, label, ParamKind.Text) { Ref = r, Tip = tip, Default = def };

    public static ParamSpec Const(string key, string label, string prefix, string def, string? tip = null, params string[] suggestions) =>
        new(key, label, ParamKind.Constant) { ConstantPrefix = prefix, Default = def, Tip = tip, Suggestions = suggestions };

    public static ParamSpec Id() => new("questId", "Quest id", ParamKind.QuestId) { Default = "QUESTID" };

    public static ParamSpec CountOfGroup(string group) => new("#" + group, "Count", ParamKind.Count) { CountOf = group };

    public static ParamSpec Rows(string key, string label, params ParamSpec[] columns) =>
        new(key, label, ParamKind.Group) { Columns = columns };
}

/// <summary>Where a command shows in the quest form.</summary>
public enum CommandCategory { Identity, Conditions, Npcs, Missions, Menus, Rewards, Handlers, Other }

/// <summary>A script function of the game server with the meaning of its arguments.</summary>
public sealed record CommandSpec(string Function, string Title, CommandCategory Category, int Order, ParamSpec[] Params)
{
    public string Help { get; init; } = "";
}

/// <summary>
/// The script functions a quest's set-up function calls (registered by the game server's quest
/// manager, QuestBase.cpp), with their arguments as the server reads them. The order numbers
/// follow the order the original quests call them in; new commands are put in that order.
/// </summary>
public static class CommandCatalog
{
    private static readonly string[] MenuKeys =
    [
        "BASIC_MENUSTRING_GREETING", "BASIC_MENUSTRING_REQUEST_ACCEPT_QUEST", "BASIC_MENUSTRING_AT_ACCEPT",
        "BASIC_MENUSTRING_AT_DENY", "BASIC_MENUSTRING_NOT_ACHIEVED", "BASIC_MENUSTRING_INVENTORY_FULL",
        "BASIC_MENUSTRING_ACHIEVED", "BASIC_MENUSTRING_ACHIEVED_NOW", "BASIC_MENUSTRING_NOT_ACHIEVED2",
        "BASIC_MENUSTRING_CONTENT_STRING", "BASIC_MENUSTRING_ABORT_BY_LEVELUP", "BASIC_MENUSTRING_COUNT_LIMIT",
        "BASIC_MENUSTRING_TIME_LIMIT_AUTO_ABORT", "BASIC_MENUSTRING_MIDDLE_ACHIEVED",
        "BASIC_MENUSTRING_ACCEPT_AFTER_ONE_CLEAR", "BASIC_MENUSTRING_NOT_PARTY",
    ];

    /// <summary>The menu text keys InsertQuestMenuStringList knows (the server ignores others).</summary>
    public static IReadOnlyList<string> MenuStringKeys => MenuKeys;

    public static readonly string[] HandlerKeys = ["CONVERSATION_SINGLE", "ABORTQUEST", "ENDQUEST", "RESTARTQUEST", "STARTQUEST", "UNIQUE_DEAD"];

    private static ParamSpec MissionIndex() => ParamSpec.Num("mission", "Mission index", "0 for the first mission of the quest, 1 for the second ...");

    private static ParamSpec MissionType(string def) =>
        ParamSpec.Const("type", "Mission type", "MISSION_TYPE_", def, "The kind the server files the mission under.");

    private static ParamSpec Contents() =>
        ParamSpec.Str("contents", "Mission text", RefKind.Text, "The text key of the mission description (SN_CON_...).", "\"SN_CON_\"");

    private static readonly CommandSpec[] Specs =
    [
        // ---- identity and start conditions
        new("LuaSetStartCodition", "Start condition", CommandCategory.Conditions, 10,
        [
            ParamSpec.CountOfGroup("flags"),
            ParamSpec.Rows("flags", "Condition flags", ParamSpec.Const("flag", "Flag", "QSC_", "QSC_LEVEL")),
            ParamSpec.Num("upperLevel", "Upper level", "m_dwPartyLevel: the level the quest is meant up to (a party member needs it).", "100"),
            ParamSpec.Num("minLevel", "Minimum level", "With QSC_LEVEL the player needs at least this level.", "1"),
        ]) { Help = "Starts the quest's set-up: the condition flags (QSC_LEVEL, QSC_QUEST ...) and the level range." },
        new("LuaSetRaceStartCodition", "Race condition", CommandCategory.Conditions, 12,
        [
            ParamSpec.Const("flags", "Flag", "QSC_", "QSC_RACE"),
            ParamSpec.Const("country", "Race", "COUNTRY_", "COUNTRY_CHINA"),
        ]) { Help = "Only players of the race may take the quest." },
        new("LuaSetJobTypeStartCondition", "Job condition", CommandCategory.Conditions, 13,
        [
            ParamSpec.Num("unused", "(unused)", "Read by the server but not used.", "1"),
            ParamSpec.Const("job", "Job", "OBJ_JOBSTATE_", "OBJ_JOBSTATE_TRADER"),
            ParamSpec.Num("equal", "Must be the job", "1: the player must be in the job; 0: must not be.", "1"),
        ]),
        new("LuaSetHwanLevel", "Berserk (hwan) level", CommandCategory.Conditions, 14, [ParamSpec.Num("level", "Hwan level")]),
        new("LuaSetLimitTimeStartCondition", "Time limit", CommandCategory.Conditions, 15,
            [ParamSpec.Num("time", "Time limit", "Sets the time-limit flag (0x8) and the limit.", "60")]),
        new("LuaSetDayOrNight", "Day or night", CommandCategory.Conditions, 16, [ParamSpec.Num("kind", "Time kind", def: "1")]),
        new("LuaStartDayLimit", "Daily limit", CommandCategory.Conditions, 17, [ParamSpec.Num("count", "Repeats a day", def: "1")]),
        new("LuaSetRealTime", "Real-time quest", CommandCategory.Conditions, 18, []) { Help = "Flag 0x100000: the quest's time runs in real time." },
        new("LuaSetOtherStartCondition", "Other condition", CommandCategory.Conditions, 19,
        [
            ParamSpec.Num("value", "Value"),
            ParamSpec.Const("country", "Race", "COUNTRY_", "COUNTRY_CHINA"),
        ]),
        new("LuaSetDisableQuest", "Disable quest", CommandCategory.Conditions, 20, [ParamSpec.Num("value", "Disabled", def: "1")]),
        new("LuaInsertDependancyQuests", "Required quests (all)", CommandCategory.Conditions, 21,
        [
            ParamSpec.CountOfGroup("quests"),
            ParamSpec.Rows("quests", "Quests", ParamSpec.Str("quest", "Quest", RefKind.Quest, def: "\"QNO_\"")),
        ]) { Help = "The player must have completed every one of these quests." },
        new("LuaInsertDependancyQuestsOneClear", "Required quests (one of)", CommandCategory.Conditions, 22,
        [
            ParamSpec.CountOfGroup("quests"),
            ParamSpec.Rows("quests", "Quests", ParamSpec.Str("quest", "Quest", RefKind.Quest, def: "\"QNO_\"")),
        ]) { Help = "The player must have completed at least one of these quests." },
        new("LuaSetDependencyQuestCount", "Dependency counts", CommandCategory.Conditions, 23,
        [
            ParamSpec.CountOfGroup("counts"),
            ParamSpec.Rows("counts", "Counts", ParamSpec.Num("count", "Count")),
        ]),

        // ---- NPCs
        new("LuaSetStartMethod", "Start NPCs", CommandCategory.Npcs, 30,
        [
            ParamSpec.Const("method", "Start method", "QM_", "QM_CONVERSATION", "QM_CONVERSATION: started by talking to an NPC (the script sets QM_CONVERSATION = 1 before).", "QM_CONVERSATION"),
            ParamSpec.CountOfGroup("npcs"),
            ParamSpec.Rows("npcs", "NPCs", ParamSpec.Str("npc", "NPC", RefKind.Npc, def: "\"NPC_\"")),
        ]) { Help = "The NPCs that give the quest." },
        new("LuaInsertMissionOrCompleteNpc", "Completion NPC", CommandCategory.Npcs, 31,
            [ParamSpec.Str("npc", "NPC", RefKind.Npc, def: "\"NPC_\"")]) { Help = "An NPC of the missions or the one the quest is completed at." },
        new("LuaInsertMissionNPC", "Mission NPC", CommandCategory.Npcs, 32, [ParamSpec.Str("npc", "NPC", RefKind.Npc, def: "\"NPC_\"")]),
        new("LuaInsertQuestNeedItem", "Needed item", CommandCategory.Npcs, 33, [ParamSpec.Str("item", "Item", RefKind.Item, def: "\"ITEM_\"")]),
        new("LuaQuestInsertNpc", "Menu NPCs", CommandCategory.Npcs, 34,
        [
            ParamSpec.CountOfGroup("npcs"),
            ParamSpec.Rows("npcs", "NPCs", ParamSpec.Str("npc", "NPC", RefKind.Npc, def: "\"NPC_\"")),
        ]) { Help = "The NPCs whose menus show the quest; each gets one menu text list below, in this order." },
        new("LuaSetAchievementLimit", "Repeat limit", CommandCategory.Conditions, 35,
            [ParamSpec.Num("limit", "Times", "How often the quest can be done (m_byAchievementLimit).", "1")]),
        new("LuaSetDivideType", "Reward division", CommandCategory.Rewards, 36, [ParamSpec.Num("type", "Divide type", def: "0")]),
        new("LuaSetDifferentString", "Different string", CommandCategory.Menus, 37, [ParamSpec.Num("value", "Value", def: "1")]),

        // ---- missions
        new("LuaSetMissionDataSize", "Mission count", CommandCategory.Missions, 40,
        [
            ParamSpec.Id(),
            ParamSpec.Num("count", "Missions", "The number of missions below (kept up to date when missions are added or removed).", "1"),
        ]),
        new("LuaSetMissionData_EX", "Kill monsters", CommandCategory.Missions, 41,
        [
            ParamSpec.Id(), MissionIndex(), MissionType("MISSION_TYPE_KILL_MONSTER"), Contents(),
            ParamSpec.CountOfGroup("monsters"),
            ParamSpec.Rows("monsters", "Monsters", ParamSpec.Str("monster", "Monster", RefKind.Monster, def: "\"MOB_\"")),
            ParamSpec.CountOfGroup("classes"),
            ParamSpec.Rows("classes", "Monster classes", ParamSpec.Const("class", "Class", "MONSTER_CLASS_", "MONSTER_CLASS_NORMAL")),
            ParamSpec.Num("count", "Kill count", "How many to kill.", "10"),
            ParamSpec.Num("option1", "Option 1", "Server field +0x1780 of the mission.", "1"),
            ParamSpec.Num("option2", "Option 2", "Server field +0x1F90 of the mission.", "1"),
        ]) { Help = "Kill monsters (the extended form: several monsters and classes)." },
        new("LuaSetMissionData", "Kill a monster", CommandCategory.Missions, 41,
        [
            ParamSpec.Id(), MissionIndex(), MissionType("MISSION_TYPE_KILL_MONSTER"), Contents(),
            ParamSpec.Num("monsterCount", "Monster count", def: "1"),
            ParamSpec.Str("monster", "Monster", RefKind.Monster, def: "\"MOB_\""),
            ParamSpec.Num("value1780", "Option", "Server field +0x1780.", "0"),
            ParamSpec.Const("class", "Monster class", "MONSTER_CLASS_", "MONSTER_CLASS_NORMAL"),
            ParamSpec.Num("count", "Kill count", def: "10"),
            ParamSpec.Num("value17C0", "Option 2", "Server field +0x17C0.", "0"),
        ]) { Help = "Kill one kind of monster." },
        new("LuaSetCollectionItemMissionData", "Collect items from monsters", CommandCategory.Missions, 41,
        [
            ParamSpec.Id(), MissionIndex(), MissionType("MISSION_TYPE_GATHER_ITEM_FROM_MONSTER"), Contents(),
            ParamSpec.CountOfGroup("drops"),
            ParamSpec.Str("npc", "NPC", RefKind.Npc, def: "\"NPC_\""),
            ParamSpec.Num("unused", "(unused)", "Read by the server but not used.", "1"),
            ParamSpec.Num("need", "Items needed", def: "10"),
            ParamSpec.Str("item", "Quest item", RefKind.Item, def: "\"ITEM_QNO_\""),
            ParamSpec.Rows("drops", "Dropped by", ParamSpec.Str("monster", "Monster", RefKind.Monster, def: "\"MOB_\""), ParamSpec.Num("ratio", "Drop %", def: "20")),
        ]) { Help = "Collect a quest item that monsters drop." },
        new("LuaSetCollectionItemMissionData_EX", "Collect items (extended)", CommandCategory.Missions, 41,
        [
            ParamSpec.Id(), MissionIndex(), MissionType("MISSION_TYPE_GATHER_ITEM_FROM_MONSTER"), Contents(),
            ParamSpec.CountOfGroup("drops"),
            ParamSpec.Str("npc", "NPC", RefKind.Npc, def: "\"NPC_\""),
            ParamSpec.Num("value1EE4", "Option", "Server field +0x1EE4.", "1"),
            ParamSpec.Num("need", "Items needed", def: "10"),
            ParamSpec.Str("item", "Quest item", RefKind.Item, def: "\"ITEM_QNO_\""),
            ParamSpec.Rows("drops", "Dropped by", ParamSpec.Str("monster", "Monster", RefKind.Monster, def: "\"MOB_\""), ParamSpec.Num("ratio", "Drop %", def: "20")),
            ParamSpec.Num("value1CD4", "Option 2", "Server field +0x1CD4.", "1"),
            ParamSpec.Num("payKind", "Pay kind", def: "0"),
            ParamSpec.Num("value1780", "Option 3", "Server field +0x1780.", "0"),
            ParamSpec.CountOfGroup("values"),
            ParamSpec.Rows("values", "Values", ParamSpec.Num("value", "Value")),
            ParamSpec.Num("goldPerItem", "Gold per item"),
            ParamSpec.Num("expPerItem", "EXP per item"),
            ParamSpec.Num("spPerItem", "SP EXP per item"),
        ]),
        new("LuaSetDeliverMissionData", "Deliver items", CommandCategory.Missions, 41,
        [
            ParamSpec.Id(), MissionIndex(), MissionType("MISSION_TYPE_DELIVER_ITEM"), Contents(),
            ParamSpec.Str("npc", "Deliver to", RefKind.Npc, def: "\"NPC_\""),
            ParamSpec.CountOfGroup("items"),
            ParamSpec.Rows("items", "Items", ParamSpec.Num("count", "Count", def: "1"), ParamSpec.Str("item", "Item", RefKind.Item, def: "\"ITEM_QNO_\"")),
            ParamSpec.CountOfGroup("talks"),
            ParamSpec.Rows("talks", "Talks", ParamSpec.Str("talk", "Text", RefKind.Text, def: "\"SN_TALK_\"")),
        ]) { Help = "Bring items to an NPC." },
        new("LuaSetDeliverMissionData_EX", "Deliver items (extended)", CommandCategory.Missions, 41,
        [
            ParamSpec.Id(), MissionIndex(), MissionType("MISSION_TYPE_DELIVER_ITEM"), Contents(),
            ParamSpec.Str("npc", "Deliver to", RefKind.Npc, def: "\"NPC_\""),
            ParamSpec.CountOfGroup("items"),
            ParamSpec.Rows("items", "Items", ParamSpec.Num("count", "Count", def: "1"), ParamSpec.Str("item", "Item", RefKind.Item, def: "\"ITEM_QNO_\"")),
            ParamSpec.CountOfGroup("talks"),
            ParamSpec.Rows("talks", "Talks", ParamSpec.Str("talk", "Text", RefKind.Text, def: "\"SN_TALK_\"")),
            ParamSpec.CountOfGroup("items2"),
            ParamSpec.Rows("items2", "Second items (max 10)", ParamSpec.Num("count", "Count", def: "1"), ParamSpec.Str("item", "Item", RefKind.Item, def: "\"ITEM_QNO_\"")),
            ParamSpec.CountOfGroup("deliverTalks"),
            ParamSpec.Rows("deliverTalks", "Deliver talks (max 8)", ParamSpec.Str("talk", "Text", RefKind.Text, def: "\"SN_TALK_\"")),
            ParamSpec.Str("text1CB4", "Text", RefKind.Text),
            ParamSpec.Num("value1CD4", "Option 1", def: "1"),
            ParamSpec.Num("value1CF4", "Option 2", def: "0"),
            ParamSpec.Num("value1CFC", "Option 3", def: "1"),
            ParamSpec.Num("goldPerItem", "Gold per item"),
            ParamSpec.Num("expPerItem", "EXP per item"),
            ParamSpec.Num("spPerItem", "SP EXP per item"),
        ]),
        new("LuaSetDialLogMissionData", "Talk to NPC", CommandCategory.Missions, 41,
        [
            ParamSpec.Id(), MissionIndex(), MissionType("MISSION_TYPE_DIALOG"), Contents(),
            ParamSpec.CountOfGroup("talks"),
            ParamSpec.Rows("talks", "Talks", ParamSpec.Str("talk", "Text", RefKind.Text, def: "\"SN_TALK_\"")),
        ]) { Help = "A dialog mission: talk to the NPC." },
        new("LuaSetKillPlayerMissionData", "Kill players", CommandCategory.Missions, 41,
        [
            ParamSpec.Id(), MissionIndex(), MissionType("MISSION_TYPE_KILL_PLAYER"), Contents(),
            ParamSpec.Num("unused", "(unused)", "Read by the server but not used.", "1"),
            ParamSpec.Str("npc", "NPC", RefKind.Npc, def: "\"NPC_\""),
            ParamSpec.Num("count", "Kill count", def: "20"),
            ParamSpec.CountOfGroup("conditions"),
            ParamSpec.Rows("conditions", "Conditions", ParamSpec.Const("flag", "Condition", "MKP_", "MKP_LEVEL")),
            ParamSpec.Num("set", "Condition set", "A WORD (the original quests use -32752)."),
            ParamSpec.Num("value820", "Value", "Server field +0x820 (the original quests use 105)."),
            ParamSpec.CountOfGroup("jobs"),
            ParamSpec.Rows("jobs", "Jobs", ParamSpec.Const("job", "Job", "OBJ_JOBSTATE_", "OBJ_JOBSTATE_ROBBER")),
        ]),
        new("LuaSetTalismanMissionData", "Talisman collection", CommandCategory.Missions, 41,
        [
            ParamSpec.Id(), MissionIndex(), MissionType("MISSION_TYPE_TALISMANCOLLECTION"), Contents(),
            ParamSpec.Str("npc", "NPC", RefKind.Npc, def: "\"NPC_\""),
            ParamSpec.Str("theme", "Theme", RefKind.Theme, def: "\"THEME_\""),
            ParamSpec.Num("value", "Value", def: "1"),
        ]),
        new("LuaSetMissionDifferentQuestData", "Clear another quest", CommandCategory.Missions, 41,
        [
            ParamSpec.Id(), MissionIndex(), MissionType("MISSION_TYPE_DIFFERENT_QUEST_CLEAR"), Contents(),
            ParamSpec.Num("quest", "Quest id"),
            ParamSpec.Str("questName", "Quest", RefKind.Quest, def: "\"QNO_\""),
        ]),

        // ---- menus
        new("InsertQuestMenuStringList", "NPC menu texts", CommandCategory.Menus, 50,
        [
            ParamSpec.Str("npc", "NPC", RefKind.Npc, "The NPC these texts are for (the next NPC of the menu NPCs; the server stores up to five).", "\"NPC_\""),
            ParamSpec.CountOfGroup("texts"),
            ParamSpec.Rows("texts", "Texts",
                new ParamSpec("key", "When", ParamKind.Text) { Ref = RefKind.MenuKey, Default = "\"BASIC_MENUSTRING_GREETING\"" },
                ParamSpec.Str("text", "Text", RefKind.Text, def: "\"SN_TALK_\"")),
        ]) { Help = "The texts the NPC says at each step of the quest." },
        new("LuaInsertQuestFunctionStringList", "Script handlers", CommandCategory.Handlers, 55,
        [
            ParamSpec.CountOfGroup("handlers"),
            ParamSpec.Rows("handlers", "Handlers",
                new ParamSpec("key", "Event", ParamKind.Text) { Ref = RefKind.HandlerKey, Default = "\"CONVERSATION_SINGLE\"" },
                ParamSpec.Str("function", "Function", RefKind.Function, def: "\"\"")),
        ]) { Help = "Lua functions of this file the server calls on quest events (conversation, start, end ...)." },

        // ---- rewards
        new("LuaSetMissionCompleteNum", "Reward index count", CommandCategory.Rewards, 60,
            [ParamSpec.Num("count", "Count", "m_nRewardIndexCount: the reward rows loaded from the reference data.", "0")]),
        new("LuaSetAchievedItem", "Reward", CommandCategory.Rewards, 61,
        [
            ParamSpec.CountOfGroup("items"),
            ParamSpec.Num("exp", "EXP", "Shown as the reward (block +0x11C)."),
            ParamSpec.Num("sp", "SP EXP", "Block +0x120."),
            ParamSpec.Num("gold", "Gold", "Block +0x118."),
            ParamSpec.Rows("items", "Items", ParamSpec.Num("kind", "Kind", def: "1"), ParamSpec.Str("item", "Item", RefKind.Item, def: "\"ITEM_\""), ParamSpec.Num("count", "Count", def: "1")),
        ]) { Help = "The reward the quest window shows: EXP, SP EXP, gold and items." },
        new("LuaSetAchievedPoint", "Reward points", CommandCategory.Rewards, 62,
            [ParamSpec.Num("points", "Points", def: "100"), ParamSpec.Str("name", "Point kind")]),
        new("LuaSetAchievedSkillPont", "Skill points", CommandCategory.Rewards, 63, [ParamSpec.Num("points", "Skill points")]),
    ];

    private static readonly Dictionary<string, CommandSpec> s_byName = Specs.ToDictionary(s => s.Function, StringComparer.Ordinal);

    public static IReadOnlyList<CommandSpec> All => Specs;

    public static CommandSpec? Find(string function) => s_byName.GetValueOrDefault(function);

    /// <summary>The order of a statement no spec covers (QUESTID first, the QM_ / PAY_ assignments before their users).</summary>
    public const int IdentityOrder = 0, OtherOrder = 70;
}
