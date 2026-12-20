# WOWForeverBot

VB.NET / .NET 10 port of the `src/modules/PlayerbotV2` bot module from
`D:\Games\WOW-Forever-Local\Karrz-playerbots-wow-forever`. It is a standalone
console service, not a replacement for the C++ `worldserver`: the network
protocol, combat and game world stay in ForeverCore, while this process
implements the bot-side persistence, scheduler, command contract and BotBridge
file protocol against the same MySQL databases.

## Build and run

```bash
cd D:\Games\WOW-Forever-Local\WOWForeverBot
dotnet build
dotnet run -- probe          # connection, databases, migration version, bot count
dotnet run -- schema         # DESCRIBE the main playerbot tables
dotnet run -- list 10        # list bot characters from characters.playerbot_v2_character
dotnet run -- emit <guid> stuck "detail"   # write one BotBridge event
dotnet run -- once           # load bots, one scheduler + replies pass
dotnet run -- serve          # long-running service (Ctrl+C shuts down cleanly)
dotnet run -- selftest       # DebugAudit report -> bin/Debug/net10.0/TestReport.json
```

If MSBuild uses an inaccessible temp drive, set `TMP` and `TEMP` to a writable
folder inside this project before running `dotnet build`.

## Configuration

`WOWForeverBot.ini` holds the supplied MySQL tuple
(`127.0.0.1:3307`, user `trinity`), plus the database split used by the C++
module: realm-scoped `playerbot_v2_*` tables in `characters`, static content
in `playerbot`. `Playerbot.Bridge.*` settings from `playerbot.conf.dist` map
to the `[Bridge]` section; `ActionsEnable` is off by default, as in C++.

## Ported areas

- `Bot/BotTypes.h`, `BotActivityTier.*`, `BotPersonality.*`, `BotRegistry.h`
  (enums, splitmix64 personality, activity tiers, idle→hibernate ramp,
  bounded intent/loot rings).
- `Persistence` / `sql/playerbot_v2` schema: account, character, personality,
  owner/squad, hire and population tables; character attributes are still
  read from the standard `characters` table.
- `Bot/BotBridgeFormat.*` and `Bot/BotBridge.*`: event/reply JSON lines,
  action parsing and validation, safe orders, rate limits, hourly rotation,
  `status.json` and `running.flag`.
- `Bot/BotCommandParser.*` command subset (follow/stay/attack/quests/gear,
  formation and distance) mapped to the per-bot intent history.

Game-dependent pieces (packet handling, combat rotations, pathfinding,
instances) are intentionally outside this port; their inputs are represented
by the `BotSession` snapshot fields.
