Imports System.IO
Imports System.Text
Imports System.Text.Json
Imports Microsoft.VisualBasic.ApplicationServices.Debugging
Imports Microsoft.VisualBasic.Data.IO.Protobuf
Imports WOWForeverBot
Imports WOWForeverBot.Auth
Imports WOWForeverBot.Bridge
Imports WOWForeverBot.Commands
Imports WOWForeverBot.Core
Imports WOWForeverBot.Database
Imports WOWForeverBot.Fleet
Imports WOWForeverBot.Hire
Imports WOWForeverBot.Persistence
Imports WOWForeverBot.Session
Imports WOWForeverBot.World

Namespace WOWForeverBot

    ''' <summary>
    ''' Console self-test. Uses DebugAudit.Check/ArealEqual/SaveReport to record
    ''' results and write the JSON report; database checks are read-only.
    ''' </summary>
    Public NotInheritable Class TestRunner

        Public Shared Function Run(cfg As AppConfig, reportPath As String) As Integer
            DebugAudit.Reset()
            DebugAudit.Mark("WOWForeverBot self-test", "net10.0 VB.NET PlayerbotV2 port")

            Dim db As New MySqlGateway(cfg)
            Dim repo As New BotRepository(db, cfg)
            Dim dbOk As Boolean = False
            Try
                DebugAudit.Check(db.ServerVersion().Length > 0, "MySQL connection and version")
                dbOk = True
            Catch ex As Exception
                DebugAudit.Check(False, "MySQL connection: " & ex.Message)
            End Try

            If dbOk Then
                Dim databases As List(Of String) = db.ListDatabases()
                DebugAudit.Check(databases.Contains(cfg.CharactersDatabase, StringComparer.OrdinalIgnoreCase),
                                 $"characters database '{cfg.CharactersDatabase}' exists")
                DebugAudit.Check(databases.Contains(cfg.SharedDatabase, StringComparer.OrdinalIgnoreCase),
                                 $"shared database '{cfg.SharedDatabase}' exists")

                Dim version As String = db.Scalar("SELECT MAX(version) FROM playerbot_v2_schema_version", cfg.CharactersDatabase)
                Dim versionNo As Integer = 0
                Integer.TryParse(version, versionNo)
                DebugAudit.Test(versionNo > 0, "playerbot_v2 schema migrations applied", "version=" & version)
                DebugAudit.Capture("migration_version", versionNo)

                Dim count As Integer = repo.CountBots()
                DebugAudit.Test(count > 0, "playerbot_v2_character has bot rows", "count=" & count)
                DebugAudit.Capture("bot_rows", count)

                Dim bots As List(Of BotRecord) = repo.LoadBots(20)
                DebugAudit.Check(bots.Count > 0, "LoadBots returns rows")
                DebugAudit.Check(bots.All(Function(b) b.Name.Length > 0), "all loaded bots have names")
                DebugAudit.Check(bots.All(Function(b) b.Level <= 60), "classic level range")
                DebugAudit.Check(bots.Any(Function(b) b.ClassName <> "unknown"), "class id mapping")
                If bots.Count > 0 Then
                    Dim one As BotRecord = repo.LoadBot(bots(0).Guid)
                    DebugAudit.AreEqual(bots(0).Guid, If(one Is Nothing, 0UL, one.Guid), "LoadBot by guid")
                    Dim owners As Dictionary(Of UInteger, String) = repo.LoadOwnerTactics(bots(0).OwnerAccountId)
                    DebugAudit.Check(owners IsNot Nothing, "LoadOwnerTactics")
                End If

                Dim accounts As List(Of UInteger) = repo.LoadAccounts(10)
                DebugAudit.Check(accounts.Count > 0, "bot accounts present")
                DebugAudit.Check(repo.LoadPopulationTargets(1) IsNot Nothing, "population targets readable")
                DebugAudit.Check(repo.LoadBotTexts(1) IsNot Nothing, "shared bot texts readable")
            End If

            ' Personality determinism (BotPersonality.cpp splitmix64).
            Dim p1 As BotPersonality = BotPersonality.RandomPersonality(123456789UL)
            Dim p2 As BotPersonality = BotPersonality.RandomPersonality(123456789UL)
            DebugAudit.AreEqual(p1.Aggression, p2.Aggression, "deterministic aggression")
            DebugAudit.AreEqual(p1.Verbosity, p2.Verbosity, "deterministic verbosity")
            DebugAudit.AreEqual(p1.SkillTier, p2.SkillTier, "deterministic skill tier")

            ' BotBridgeFormat contracts.
            Dim norm As String = "", why As String = ""
            DebugAudit.Test(BridgeProtocol.SafeOrder("  Follow! ", norm, why), "SafeOrder accepts follow", norm)
            DebugAudit.AreEqual("follow", norm, "SafeOrder normalization")
            DebugAudit.Check(Not BridgeProtocol.SafeOrder("teleport to stormwind", norm, why), "SafeOrder rejects teleport")
            DebugAudit.AreEqual(Act.GoTo, BridgeProtocol.ParseAct("goto"), "ParseAct alias goto")
            DebugAudit.AreEqual(Act.StopAttack, BridgeProtocol.ParseAct("disengage"), "ParseAct alias disengage")
            DebugAudit.AreEqual(3UI, BridgeProtocol.EmoteId("wave"), "emote id wave")

            Dim reply As BridgeReply = Nothing, errorText As String = ""
            DebugAudit.Check(BridgeProtocol.ParseReplyLine("{""ping"":1}", reply, errorText), "reply ping")
            DebugAudit.Check(reply.Ping, "ping flag")
            DebugAudit.Check(BridgeProtocol.ParseReplyLine("{""bot"":""Brannor"",""say"":""hi""}", reply, errorText), "reply with bot+say")
            DebugAudit.Check(Not BridgeProtocol.ParseReplyLine("{""say"":""hi""}", reply, errorText), "reply without bot/reply_to rejected")
            DebugAudit.Check(Not BridgeProtocol.ParseReplyLine("not json", reply, errorText), "non-json reply rejected")

            Dim clean As String = BridgeProtocol.CleanSayText("one|two" & vbLf & "three", 255)
            DebugAudit.AreEqual("onetwo", clean, "CleanSayText strips pipe and later lines")
            Dim utf8 As String = BridgeProtocol.CleanSayText(New String("中"c, 200), 20)
            DebugAudit.Check(Encoding.UTF8.GetByteCount(utf8) <= 20, "CleanSayText byte limit")

            ' EventGate and RepeatCounter.
            Dim gate As New EventGate() With {.PerBotTypeMs = 1000, .PerSecond = 2}
            Dim repeats As UInteger = 0
            DebugAudit.Check(gate.Allow(1UL, "stuck", 1000UL, repeats), "gate first event")
            DebugAudit.Check(Not gate.Allow(1UL, "stuck", 1100UL, repeats), "gate cooldown repeat")
            DebugAudit.Check(gate.Allow(1UL, "stuck", 2100UL, repeats), "gate after cooldown")
            DebugAudit.AreEqual(1UI, repeats, "gate repeats count")
            Dim counter As New RepeatCounter()
            DebugAudit.AreEqual(1UI, counter.Hit("k", 1000UL, 5000UL), "repeat counter first hit")
            DebugAudit.AreEqual(2UI, counter.Hit("k", 2000UL, 5000UL), "repeat counter window")

            ' Registry / session.
            Dim registry As New BotRegistry()
            registry.Register(42UL, "Tester", BotPersonality.DefaultPersonality(), 7UL)
            DebugAudit.Check(registry.Has(42UL), "registry registration")
            For i As Integer = 0 To 40
                registry.RecordIntentHistory(42UL, CType(i, UInteger), CType(i, UInteger), 0)
            Next
            DebugAudit.AreEqual(BotRegistry.IntentHistoryCap, registry.ReadIntentHistory(42UL).Length, "intent history ring cap")
            For i As Integer = 0 To 70
                registry.PushLoot(42UL, CULng(i))
            Next
            DebugAudit.AreEqual(BotRegistry.PendingLootMax, registry.PeekLootSize(42UL), "loot queue cap")
            registry.Pause(42UL, 5000UI)
            DebugAudit.Check(registry.IsPaused(42UL, 4000UI), "pause window")
            DebugAudit.Check(Not registry.IsPaused(42UL, 5001UI), "pause expiry")

            Dim session As New BotSession(42UL)
            DebugAudit.AreEqual(ActivityTier.Idle, session.ClassifyTier(), "idle classification")
            For i As Integer = 1 To 5
                session.SetTier(session.ClassifyTier(), CType(i * 500, UInteger))
            Next
            DebugAudit.AreEqual(ActivityTier.Hibernate, session.Tier, "idle ramp to hibernate")
            session.InCombat = True
            session.SetTier(session.ClassifyTier(), 4000UI)
            DebugAudit.AreEqual(ActivityTier.Combat, session.Tier, "combat wakes parked bot")
            DebugAudit.AreEqual(0, session.IdleStreak, "idle streak reset")

            Dim cmd As CommandResult = CommandParser.Dispatch(registry.Find(42UL), "Karrz", 0UI, "follow")
            DebugAudit.Check(cmd.Handled, "command parser follows")
            DebugAudit.AreEqual(IntentKind.Follow, cmd.Intent, "follow intent")

            ' Bridge round-trip against a temporary folder (no game server needed).
            Dim testCfg As AppConfig = cfg.Clone()
            Dim folder As String = Path.Combine(AppContext.BaseDirectory, ".tmp", "TestBridge-" & Guid.NewGuid().ToString("N"))
            testCfg.BridgeFolder = folder
            testCfg.RotateMB = 1
            Directory.CreateDirectory(folder)
            Dim bridge As New BridgeService(testCfg, registry)
            bridge.Start()
            Try
                bridge.Publish("start", Nothing, New Dictionary(Of String, Object)())
                bridge.Publish("start", Nothing, New Dictionary(Of String, Object)())
                Dim eventFile As String = Directory.GetFiles(folder, "events-*.jsonl").FirstOrDefault()
                If eventFile IsNot Nothing Then
                    Dim ids As List(Of ULong) = New List(Of ULong)()
                    For Each line As String In File.ReadAllLines(eventFile)
                        Using doc As JsonDocument = JsonDocument.Parse(line)
                            Dim idElement As JsonElement = Nothing
                            If doc.RootElement.TryGetProperty("id", idElement) Then ids.Add(idElement.GetUInt64())
                        End Using
                    Next
                    DebugAudit.Check(ids.Count >= 2, "two events written")
                    If ids.Count >= 2 Then DebugAudit.Check(ids(0) <> ids(1), "event ids are unique")
                End If
                File.WriteAllText(Path.Combine(folder, "replies.jsonl"),
                                  "{""bot"":""Tester"",""say"":""hello from test""}" & vbLf, New UTF8Encoding(False))
                bridge.Pump()
                Dim spoken As BridgeService.SpokenLine() = bridge.DrainSpoken()
                DebugAudit.AreEqual(1, spoken.Length, "bridge delivered one reply")
                If spoken.Length > 0 Then
                    DebugAudit.AreEqual("hello from test", spoken(0).Text, "bridge reply text")
                    DebugAudit.AreEqual(42UL, spoken(0).BotGuid, "bridge reply bot")
                End If
                DebugAudit.Check(File.Exists(Path.Combine(folder, "status.json")), "status.json written")
            Finally
                bridge.Stop()
            End Try

            ' --- server-side services added in the reorganized layout ---
            DebugAudit.Check(File.Exists(AppConfig.FindConfigPath(AppContext.BaseDirectory)),
                             "configs/WOWForeverBot.ini discovered")
            DebugAudit.Check(AuthServer.VerifySrp6SelfTest(), "SRP6 client/server round-trip")
            Dim rpcHeader As New RpcHeader() With {
                .ServiceId = &HFEUI, .MethodId = 1UI, .Token = 42UI,
                .Size = 3UI, .ServiceHash = BnetAuthServer.AuthenticationServiceHash,
                .Ciid = "test", .IsResponse = True
            }
            Dim headerBytes As Byte() = ProtoSerializer.Serialize(rpcHeader)
            Dim headerCopy As RpcHeader = ProtoSerializer.Deserialize(Of RpcHeader)(headerBytes)
            DebugAudit.AreEqual(rpcHeader.ServiceHash, headerCopy.ServiceHash, "protobuf header service hash round-trip")
            DebugAudit.AreEqual(rpcHeader.Token, headerCopy.Token, "protobuf header token round-trip")
            DebugAudit.AreEqual(rpcHeader.Ciid, headerCopy.Ciid, "protobuf header ciid round-trip")

            If dbOk Then
                Dim migrations As New MigrationManager(db, cfg)
                Dim status As Dictionary(Of MigrationTarget, HashSet(Of Integer)) = migrations.Status()
                DebugAudit.Check(status(MigrationTarget.Characters).Count > 0, "character migration ledger")
                DebugAudit.Check(status(MigrationTarget.Shared).Count > 0, "shared migration ledger")
                Dim parsedTarget As MigrationTarget = MigrationTarget.Characters
                DebugAudit.Check(MigrationManager.ParseTarget("-- @target: shared", parsedTarget) AndAlso
                                 parsedTarget = MigrationTarget.Shared, "migration @target directive")
                Dim plan As List(Of MigrationPlanItem) = migrations.Plan(cfg.MigrationSqlDirectory)
                DebugAudit.Check(plan.Count > 0, "migration plan parsed")
                DebugAudit.Check(plan.Any(Function(p) p.Target = MigrationTarget.Shared), "shared migration detected")

                Dim mgr As New BotSessionMgr()
                Dim login As BotSessionMgr.LoginResult = mgr.LoginBot(777UL)
                DebugAudit.Check(login.Ok, "headless bot login")
                DebugAudit.Check(mgr.IsHeadless(777UL), "session is headless")
                DebugAudit.Check(mgr.LogoutBot(777UL), "headless bot logout")
                DebugAudit.Check(Not mgr.IsHeadless(777UL), "headless flag cleared")

                Dim pop As New BotPopulationManager(db, cfg)
                pop.LoadTargets()
                Dim popRegistry As New BotRegistry()
                popRegistry.Register(1UL, "A", BotPersonality.DefaultPersonality(), 1UL)
                popRegistry.Find(1UL).Level = 10
                popRegistry.Find(1UL).Race = 1
                popRegistry.Find(1UL).SpawnState = SpawnState.Active
                Dim snap As PopulationSnapshot = pop.Snapshot(popRegistry)
                DebugAudit.Check(snap.Buckets.Count = 6, "population buckets")
                DebugAudit.Check(snap.Buckets(0).AllianceActual = 1UI, "population bucket actual count")
                DebugAudit.Check(pop.ForceReconcile(1000UI, popRegistry).Contains("target="), "population reconcile plan")

                DebugAudit.AreEqual(2500UL, HireManager.PriceFor(HireGrade.Sellsword, 60, 60, 4), "sellsword party price")
                DebugAudit.Check(HireManager.BrokerSells(Broker.Capital, HireGrade.Veteran), "capital sells veterans")
                DebugAudit.Check(Not HireManager.BrokerSells(Broker.Inn, HireGrade.Legend), "inn does not sell legends")
                DebugAudit.Check(HireManager.GradeForLevel(HireGrade.Sellsword, 1, 60), "sellsword available at level 1")
                DebugAudit.Check(Not HireManager.GradeForLevel(HireGrade.Legend, 30, 60), "legend is level-cap only")

                Dim texts As New BotTextPool(db, cfg)
                texts.Load()
                DebugAudit.Check(texts.Count > 0, "shared bot text pool loaded")
                DebugAudit.Check(texts.HasKey("hello"), "hello text key present")
                DebugAudit.Check(texts.Get("hello").Length > 0, "hello line is not empty")
                DebugAudit.AreEqual("hi Bob", BotTextPool.Fill("hi %name", New Dictionary(Of String, String) From {{"%name", "Bob"}}),
                                    "placeholder fill")
            End If

            Dim reportDir As String = Path.GetDirectoryName(reportPath)
            If Not String.IsNullOrEmpty(reportDir) Then Directory.CreateDirectory(reportDir)
            DebugAudit.SaveReport(reportPath)
            Console.WriteLine(DebugAudit.Dump(False))
            Console.WriteLine($"Report: {reportPath}")
            Return If(DebugAudit.FailureCount = 0, 0, 1)
        End Function

    End Class

End Namespace
