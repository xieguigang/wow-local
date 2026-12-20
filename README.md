# WOWForeverBot

VB.NET / .NET 10 port of the `src/modules/PlayerbotV2` bot module from
`D:\Games\WOW-Forever-Local\Karrz-playerbots-wow-forever`. It is a standalone
console service, not a replacement for the C++ `worldserver`: the network
protocol, combat and game world stay in ForeverCore, while this process
implements the bot-side persistence, scheduler, command contract and BotBridge
file protocol against the same MySQL databases.

## Layout

```
configs/WOWForeverBot.ini          MySQL tuple, database split, bridge/fleet/hire settings
src/WOWForeverBot/WOWForeverBot.vbproj   server console project (net10.0)
src/WOWForeverBot/{Core,Database,Bridge,Commands,Session,Persistence,Fleet,Hire,World}
test/test.vbproj                   separate console test project (DebugAudit report)
test/TestRunner.vb                 read-only DB checks + pure/server-service tests
```

## Build and run

```bash
cd D:\Games\WOW-Forever-Local\WOWForeverBot

dotnet build src/WOWForeverBot/WOWForeverBot.vbproj
dotnet build test/test.vbproj

dotnet run --project src/WOWForeverBot/WOWForeverBot.vbproj -- probe
dotnet run --project src/WOWForeverBot/WOWForeverBot.vbproj -- schema
dotnet run --project src/WOWForeverBot/WOWForeverBot.vbproj -- list 10
dotnet run --project src/WOWForeverBot/WOWForeverBot.vbproj -- once
dotnet run --project src/WOWForeverBot/WOWForeverBot.vbproj -- migration
dotnet run --project src/WOWForeverBot/WOWForeverBot.vbproj -- fleet
dotnet run --project src/WOWForeverBot/WOWForeverBot.vbproj -- texts hello
dotnet run --project src/WOWForeverBot/WOWForeverBot.vbproj -- hire
dotnet run --project src/WOWForeverBot/WOWForeverBot.vbproj -- emit <guid> stuck "detail"
dotnet run --project src/WOWForeverBot/WOWForeverBot.vbproj -- auth       # classic auth only (port 3724)
dotnet run --project src/WOWForeverBot/WOWForeverBot.vbproj -- bnetauth   # Battle.net TLS/protobuf probe (port 1119)
dotnet run --project src/WOWForeverBot/WOWForeverBot.vbproj -- authsmoke  # local challenge/proof smoke test
dotnet run --project src/WOWForeverBot/WOWForeverBot.vbproj -- serve      # auth + bot service; Ctrl+C = clean stop

dotnet run --project test/test.vbproj   # report: test/bin/Debug/net10.0/TestReport.json
```

Both projects resolve `configs/WOWForeverBot.ini` by walking up from their
output directory; `--config` and `--report` override the paths. If MSBuild uses
an inaccessible temp drive, set `TMP` and `TEMP` to the project's `.tmp` folder.

## Authentication note

The supplied C++ tree has no `authserver` sources; it only has a Battlenet
`bnetserver` whose protobuf definitions are absent. `Auth/AuthServer.vb` is
therefore a reconstructed **classic** logon service (SRP6 challenge/proof and
realm list) built from `LoginDatabase.cpp` statements and the auth database
schema. It does not implement the Battlenet TLS/protobuf login used by newer
clients, and the world protocol is still entirely in ForeverCore.

`Auth/BnetAuthServer.vb` uses the sciBASIC# Protobuf toolkit
(`G:\GCModeller\...\Data\BinaryData\Protobuf\Protobuf.vbproj`) for the
bgs.protocol header and LogonRequest/LogonResult messages. It listens on the
real client port from `bnetserver.conf` (1119), loads the repack's
`chain.pem` / `server.key`, and logs the RPC service hash, method id and
logon fields. It is a **protocol probe**: the full Battle.net handshake
(SRP6v2 / web credentials / realm join) is not implemented yet.

## Ported areas

- `Bot/BotTypes.h`, `BotActivityTier.*`, `BotPersonality.*`, `BotRegistry.h`:
  enums, splitmix64 personality, activity tiers, idle→hibernate ramp, bounded
  intent/loot rings.
- `Session/BotSessionMgr.h`: parallel headless session list, batch login/logout,
  per-tick driver, owner-account headless count.
- `Persistence/PlayerbotMigrationMgr.*`: per-target migration ledgers,
  `-- @target:` routing, `{SHARED}` substitution and an explicit
  `migration --apply` path (serve never writes schema).
- `Fleet/BotPopulationManager.h`: population curve buckets, faction split and
  reconcile plan; `Hire/HirePolicy.h` + `HireMgr.h`: grades, broker rules,
  prices and upkeep from `playerbot_v2_character`.
- `Bot/BotTextMgr.h`: weighted shared text pool with placeholders and chances.
- `Bot/BotBridgeFormat.*`, `Bot/BotBridge.*`, `Bot/BotCommandParser.*`: event
  and reply JSON lines, actions, safe orders, rate limits and command subset.

Game-dependent pieces (packet handling, combat rotations, pathfinding,
instances, NPC brokers) stay in ForeverCore; `BotSession` and `BotRegistry`
carry the snapshot inputs this service can read from MySQL.
