Imports System
Imports System.IO
Imports System.Linq
Imports System.Net.Sockets
Imports System.Text
Imports System.Threading.Tasks
Imports WOWForeverBot.Auth
Imports WOWForeverBot.Core
Imports WOWForeverBot.Database
Imports WOWForeverBot.Fleet
Imports WOWForeverBot.Hire
Imports WOWForeverBot.Persistence

Namespace WOWForeverBot

    Module Program

        Function Main(args As String()) As Integer
            Dim configPath As String = AppConfig.FindConfigPath(AppContext.BaseDirectory)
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
                    Case "authdb"
                        Return DumpAuthSchema(cfg)
                    Case "auth"
                        Return AuthServer.Run(cfg)
                    Case "bnetauth"
                        Return BnetAuthServer.Run(cfg)
                    Case "authsmoke"
                        Return AuthSmoke(cfg)
                    Case "serve"
                        Return RunBoth(cfg)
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
                    Case "migration"
                        Return Migration(cfg, args.Contains("--apply"))
                    Case "fleet"
                        Return Fleet(cfg)
                    Case "texts"
                        Return Texts(cfg, If(args.Length > 1, args(1), "hello"))
                    Case "hire"
                        Return Hire(cfg)
                    Case Else
                        Console.Error.WriteLine("Usage: WOWForeverBot [probe|schema|list|emit|once|migration|fleet|texts|hire|serve] [--config path]")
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

        Private Function DumpAuthSchema(cfg As AppConfig) As Integer
            Dim db As New MySqlGateway(cfg)
            Console.WriteLine("Tables: " & String.Join(", ", db.ListTables(cfg.AuthDatabase)))
            For Each table As String In {"account", "battlenet_accounts", "realmlist"}
                Console.WriteLine("=== " & table & " ===")
                For Each row As String() In db.Query("DESCRIBE " & table, cfg.AuthDatabase)
                    Console.WriteLine("  " & String.Join(" | ", row))
                Next
                Dim sample As List(Of String()) = db.Query("SELECT * FROM " & table & " LIMIT 1", cfg.AuthDatabase)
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

        Private Function AuthSmoke(cfg As AppConfig) As Integer
            Dim db As New MySqlGateway(cfg)
            Dim accounts As List(Of String()) = db.Query("SELECT username FROM account LIMIT 1", cfg.AuthDatabase)
            If accounts.Count = 0 Then
                Console.Error.WriteLine("no account in auth database")
                Return 1
            End If
            Dim name As String = accounts(0)(0)
            Using client As New TcpClient("127.0.0.1", cfg.AuthPort)
                Dim stream As NetworkStream = client.GetStream()
                Dim user As Byte() = Encoding.UTF8.GetBytes(name.ToUpperInvariant())
                Dim body As New List(Of Byte) From {0UI, 0UI}
                ' big-endian length prefix, as the classic client sends it
                body.Add(CByte((user.Length + 1) >> 8))
                body.Add(CByte((user.Length + 1) And &HFF))
                body.AddRange(user)
                body.Add(0UI)
                stream.Write(body.ToArray(), 0, body.Count)

                Dim challenge(118) As Byte
                Dim read As Integer = 0
                Do While read < challenge.Length
                    Dim n As Integer = stream.Read(challenge, read, challenge.Length - read)
                    If n <= 0 Then Exit Do
                    read += n
                Loop
                Console.WriteLine($"challenge bytes={read} cmd={challenge(0)} result={challenge(2)} " &
                                  $"g_len={challenge(35)} n_len={challenge(37)}")

                Dim proof(74) As Byte
                proof(0) = 1UI
                stream.Write(proof, 0, proof.Length)
                Dim answer(29) As Byte
                read = stream.Read(answer, 0, answer.Length)
                Console.WriteLine($"proof response={BitConverter.ToString(answer.Take(Math.Max(4, read)).ToArray())}")
            End Using
            Return 0
        End Function

        Private Function RunBoth(cfg As AppConfig) As Integer
            Dim auth As AuthServer = Nothing
            Dim bnet As BnetAuthServer = Nothing
            If cfg.AuthEnable Then
                auth = New AuthServer(cfg)
                auth.Start()
            End If
            If cfg.BnetAuthEnable Then
                bnet = New BnetAuthServer(cfg)
                bnet.Start()
            End If
            Try
                Return BotServer.Run(cfg)
            Finally
                If bnet IsNot Nothing Then bnet.Stop()
                If auth IsNot Nothing Then auth.Stop()
            End Try
        End Function

        Private Function Migration(cfg As AppConfig, apply As Boolean) As Integer
            Dim db As New MySqlGateway(cfg)
            Dim manager As New MigrationManager(db, cfg)
            If apply Then
                For Each line As String In manager.ApplyMissing(cfg.MigrationSqlDirectory)
                    Console.WriteLine(line)
                Next
                Return 0
            End If
            For Each kv As KeyValuePair(Of MigrationTarget, HashSet(Of Integer)) In manager.Status()
                Console.WriteLine($"{kv.Key}: {String.Join(", ", kv.Value.OrderBy(Function(v) v))}")
            Next
            For Each item As MigrationPlanItem In manager.Plan(cfg.MigrationSqlDirectory)
                Console.WriteLine($"  {item.File} target={item.Target} statements={item.StatementCount} applied={item.Applied}")
            Next
            Return 0
        End Function

        Private Function Fleet(cfg As AppConfig) As Integer
            Dim server As New BotServer(cfg)
            server.Load(1000)
            Dim plan As String = server.Population.ForceReconcile(
                CType(CULng(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) And &HFFFFFFFFUL, UInteger), server.Registry)
            Console.WriteLine(plan)
            Dim snapshot = server.Population.Snapshot(server.Registry)
            For Each bucket As PopulationBucket In snapshot.Buckets
                Console.WriteLine($"  lvl {bucket.LevelLo}-{bucket.LevelHi}: alliance {bucket.AllianceActual}/{bucket.AllianceTarget}, " &
                                  $"horde {bucket.HordeActual}/{bucket.HordeTarget}")
            Next
            Return 0
        End Function

        Private Function Texts(cfg As AppConfig, key As String) As Integer
            Dim server As New BotServer(cfg)
            server.Load(1)
            Console.WriteLine($"text rows={server.Texts.Count}, has '{key}'={server.Texts.HasKey(key)}")
            Console.WriteLine("sample: " & server.Texts.Get(key))
            Return 0
        End Function

        Private Function Hire(cfg As AppConfig) As Integer
            Dim server As New BotServer(cfg)
            server.Load(1000)
            Console.WriteLine($"hire mode={cfg.HireMode} upkeep_pct={cfg.HireUpkeepPct} records={server.Hire.RecordCount}")
            For Each grade As HireGrade In {HireGrade.Sellsword, HireGrade.Veteran, HireGrade.Legend, HireGrade.Loan}
                Console.WriteLine($"  {grade}: {server.Hire.CountGrade(grade)}")
            Next
            Return 0
        End Function

    End Module

End Namespace
