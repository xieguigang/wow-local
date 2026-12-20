Imports System
Imports System.IO
Imports System.Linq
Imports WOWForeverBot.Core
Imports WOWForeverBot.Database

Namespace WOWForeverBot

    Module Program

        Function Main(args As String()) As Integer
            Dim configPath As String = Path.Combine(AppContext.BaseDirectory, "WOWForeverBot.ini")
            For i As Integer = 0 To args.Length - 1
                If args(i).Equals("--config", StringComparison.OrdinalIgnoreCase) AndAlso i + 1 < args.Length Then
                    configPath = args(i + 1)
                End If
            Next

            Dim cfg As AppConfig = AppConfig.Load(configPath)
            Dim mode As String = If(args.Length > 0 AndAlso Not args(0).StartsWith("--"), args(0), "probe")

            Try
                Select Case mode.ToLowerInvariant()
                    Case "probe", "check"
                        Return Probe(cfg)
                    Case "schema"
                        Return DumpSchema(cfg)
                    Case "selftest", "test"
                        Return TestRunner.Run(cfg, Path.Combine(AppContext.BaseDirectory, "TestReport.json"))
                    Case "serve"
                        Return BotServer.Run(cfg)
                    Case "list"
                        Return ListBots(cfg, If(args.Length > 1, ParseInt(args(1), 20), 20))
                    Case "emit"
                        If args.Length < 4 Then
                            Console.Error.WriteLine("Usage: WOWForeverBot emit <guid> <type> <detail>")
                            Return 2
                        End If
                        Return If(Emit(cfg, CULng(ParseInt(args(1), 0)), args(2), args(3)), 0, 1)
                    Case "once"
                        Return Once(cfg)
                    Case Else
                        Console.Error.WriteLine("Usage: WOWForeverBot [probe|schema|list|emit|once|selftest|serve] [--config path]")
                        Return 2
                End Select
            Catch ex As Exception
                Console.Error.WriteLine(ex.ToString())
                Return 1
            End Try
        End Function

        Private Function Probe(cfg As AppConfig) As Integer
            Dim db As New MySqlGateway(cfg)
            Console.WriteLine($"MySQL {db.ServerVersion()} @ {cfg.Hostname}:{cfg.Port}")

            Dim databases As List(Of String) = db.ListDatabases()
            Console.WriteLine("Databases: " & String.Join(", ", databases))

            For Each name As String In {cfg.CharactersDatabase, cfg.SharedDatabase}
                If Not databases.Contains(name, StringComparer.OrdinalIgnoreCase) Then
                    Console.WriteLine($"[{name}] not present")
                    Continue For
                End If
                Dim tables As List(Of String) = db.ListTables(name)
                Dim botTables As List(Of String) = tables.Where(Function(t) t.StartsWith("playerbot_v2", StringComparison.OrdinalIgnoreCase)).ToList()
                Console.WriteLine($"[{name}] tables={tables.Count}, playerbot_v2={botTables.Count}")
                If botTables.Count > 0 Then Console.WriteLine("  " & String.Join(", ", botTables.Take(12)))
            Next

            If databases.Contains(cfg.CharactersDatabase, StringComparer.OrdinalIgnoreCase) Then
                Dim version As List(Of String()) = db.Query("SELECT MAX(version) FROM playerbot_v2_schema_version", cfg.CharactersDatabase)
                If version.Count > 0 Then Console.WriteLine("Character-side migration version: " & version(0)(0))
                Dim bots As List(Of String()) = db.Query("SELECT COUNT(*) FROM playerbot_v2_character", cfg.CharactersDatabase)
                If bots.Count > 0 Then Console.WriteLine("Bot characters: " & bots(0)(0))
            End If
            Return 0
        End Function

        Private Function DumpSchema(cfg As AppConfig) As Integer
            Dim db As New MySqlGateway(cfg)
            Dim tables As String() = {
                "playerbot_v2_character", "playerbot_v2_personality", "playerbot_v2_account",
                "playerbot_v2_hire_pref", "playerbot_v2_owner_language", "playerbot_v2_owner_tactics",
                "characters"
            }
            For Each table As String In tables
                Console.WriteLine("=== " & table & " ===")
                For Each row As String() In db.Query("DESCRIBE " & table, cfg.CharactersDatabase)
                    Console.WriteLine("  " & String.Join(" | ", row))
                Next
                Dim sample As List(Of String()) = db.Query("SELECT * FROM " & table & " LIMIT 1", cfg.CharactersDatabase)
                If sample.Count > 0 Then Console.WriteLine("  SAMPLE: " & String.Join(" | ", sample(0)))
            Next
            Return 0
        End Function

        Private Function ParseInt(text As String, fallback As Integer) As Integer
            Dim n As Integer = 0
            Return If(Integer.TryParse(text, n), n, fallback)
        End Function

        Private Function ListBots(cfg As AppConfig, limit As Integer) As Integer
            Dim server As New BotServer(cfg)
            server.Load(limit)
            For Each bot As BotRecord In server.Repository.LoadBots(limit)
                Console.WriteLine($"{bot.Guid,10}  {bot.Name,-16}  {bot.ClassName,-10}  lvl={bot.Level,2}  " &
                                  $"owner={bot.OwnerAccountId}  seed={bot.RngSeed}  state={bot.SpawnState}")
            Next
            Return 0
        End Function

        Private Function Emit(cfg As AppConfig, guid As ULong, type As String, detail As String) As Boolean
            Dim server As New BotServer(cfg)
            server.Load()
            server.Start()
            Try
                Dim ok As Boolean = server.Emit(guid, type, detail)
                Console.WriteLine($"event {type} for {guid}: {ok}; bridge error={server.Bridge.LastError}")
                Return ok
            Finally
                server.Stop()
            End Try
        End Function

        Private Function Once(cfg As AppConfig) As Integer
            Dim server As New BotServer(cfg)
            server.Load()
            server.Start()
            Try
                Dim due As Integer = server.[Step](CType(CULng(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) And &HFFFFFFFFUL, UInteger))
                Console.WriteLine($"bots={server.Registry.Count} due_ticks={due} client={server.Bridge.ClientAlive} " &
                                  $"last_event={server.Bridge.LastEventId}")
                Return 0
            Finally
                server.Stop()
            End Try
        End Function

    End Module

End Namespace
