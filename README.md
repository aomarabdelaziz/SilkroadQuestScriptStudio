# Quest Script Studio

A desktop editor for the Silkroad game server's quest scripts, in the same Silkroad WPF theme as the
JmxVsro tools. It reads the scripts into a form, and writes them back.

**[Download the latest release](https://github.com/aomarabdelaziz/SilkroadQuestScriptStudio/releases/latest)**
(one `QuestScriptStudio.exe`; needs the .NET 10 Desktop Runtime).

![Quest Script Studio: the quest form](docs/screenshots/quest-form.png)

- **Reads** `Quest.sct`, `Event.sct`, `QuestList.sct` and the other `Script\VIETNAM\*.sct` files
  (Lua 5.1 bytecode as the server loads it), a `.lua` file, or a folder of `.lua` files.
- **Shows each quest as a form**: start conditions, NPCs, missions, NPC menu texts, rewards, script
  handlers. Dropdowns offer the `define.sct` constants, the menu keys and, with the reference data,
  the NPC / monster / item code names and text keys with their English names.
- **Lua tab**: the same quest as Lua source. Edit it and press Ctrl+Enter to apply; the form follows.
- **Bytecode tab**: the `luac -l` listing of what the server runs.
- **Writes** the `.sct` back. Quests you did not touch are written byte for byte as they were read;
  edited quests are compiled again. New quests are added to `QuestList.sct` too. A `.bak` of the
  previous file is kept next to it.

## Screenshots

The quest list shows each quest's name from the reference data. Missions are numbered and counted
by themselves; code names and text keys show their English names under the field.

![Missions: a drop-collection mission with its NPC, quest item and monsters](docs/screenshots/missions.png)

NPC menu texts: which text the NPC says at each step of the quest, with a preview of the text.

![NPC menu texts](docs/screenshots/menu-texts.png)

Rewards: EXP, SP, gold and items.

![Rewards](docs/screenshots/rewards.png)

The same quest as Lua source, decompiled from `Quest.sct` and checked to compile back to the same
code. Edit it and press Ctrl+Enter.

![Lua source tab](docs/screenshots/lua-source.png)

The bytecode the server runs, as `luac -l` lists it.

![Bytecode tab](docs/screenshots/bytecode.png)

A new quest from a template, with suggestions from the reference data as you type.

![New quest dialog with monster suggestions](docs/screenshots/new-quest.png)

## Using it

1. File → Open (Ctrl+O): choose `Quest.sct` from the server's `Script\VIETNAM` folder.
   `define.sct` and `QuestList.sct` next to it are read automatically.
2. Settings → Reference data folder: the folder with `CharacterData.txt`, `ItemData.txt` and
   `TextQuest_*.txt` (the client's `server_dep\silkroad\textdata`, or the service manager's
   `SR_GameRefData`). Optional: it adds suggestions and names.
3. Pick a quest on the left, edit it, Save (Ctrl+S).

| Keys | |
|---|---|
| Ctrl+O / Ctrl+S / Ctrl+Shift+S | open / save / save as |
| Ctrl+N / Ctrl+D | new quest / duplicate the selected quest |
| Ctrl+F | search the quest list |
| Ctrl+1 / 2 / 3 | form / Lua / bytecode |
| Ctrl+Enter | apply the Lua tab |

Things to know:

- The server loads `NAME.LUA` when it exists next to `NAME.sct`, and `NAME.sct` otherwise. The
  studio warns when it opens a `.sct` that has a `.LUA` next to it.
- A new quest also needs its entry in the quest reference data (refquest) and its text keys
  (`SN_<code>`, `SN_TALK_<code>_..`, `SN_CON_<code>_..`) in the client's text data.
- A quest's calls that the form does not know (or whose arguments don't fit) stay as Lua
  statements in the "Other Lua statements" section, unchanged.
- The server reads the scripts at start-up: restart the game server after saving.

## How it works

`src/QuestScript.Core` holds a Lua 5.1 tool chain written for this:

- `Lua/Bytecode`: reads and writes the 32-bit `luac` chunk format (byte exact), disassembler.
- `Lua/Syntax`: lexer, parser to a syntax tree, and a printer that can reproduce the original line
  layout.
- `Lua/Compiler`: a port of the Lua 5.1.5 code generator (`lcode.c` / `lparser.c`): it produces
  the same bytecode as `luac` for the game's scripts.
- `Lua/Decompiler`: bytecode back to Lua. Every decompiled chunk is compiled again and compared
  with the original; a chunk that does not match is kept as bytecode and shown read-only.
- `Quests`: the catalog of the server's quest functions with the meaning of their arguments
  (from `QuestBase.cpp`), and the quest model the form edits.
- `Scripts`: `.sct` files (luac-combined chunks), `QuestList.sct`, `define.sct`.

## Building

```
dotnet build QuestScriptStudio.slnx
dotnet run --project tests/QuestScript.Tests        # self-tests against Script\VIETNAM (read only)
dotnet publish src/QuestScriptStudio -p:PublishProfile=SingleFile
```

The publish profile writes one `publish\QuestScriptStudio.exe` (needs the .NET 10 Desktop Runtime).

The self-tests look for the scripts in `JmxVsro\Final\Script\VIETNAM` (or take a folder as the first
argument) and only read them. They check: every `.sct` reads and writes byte exact; all 538
functions decompile and compile back to the same code and line info; every quest goes through the
form model and compiles to the same code; saving a pack with one quest changed changes only that
chunk.
