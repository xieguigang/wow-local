Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.Threading
Imports WOWForeverBot.Bridge
Imports WOWForeverBot.Commands
Imports WOWForeverBot.Database
Imports WOWForeverBot.Fleet
Imports WOWForeverBot.Hire
Imports WOWForeverBot.Persistence
Imports WOWForeverBot.Session
Imports WOWForeverBot.World

Namespace WOWForeverBot.Core

    ''' <summary>
    ''' Composition root: mirrors PlayerbotV2::Module::Init / Shutdown and the
    ''' Services accessors. Game-dependent snapshots are stubbed with the
    ''' values the VB.NET port can read from the database; the scheduler and
    ''' bridge are the translated C++ logic.
    ''' </summary>
    Public NotInheritable Class BotServer

        Private ReadOnly _cfg As AppConfig
        Private ReadOnly _db As MySqlGateway
        Private ReadOnly _repo As BotRepository
        Private ReadOnly _registry As New BotRegistry()
        Private ReadOnly _accounts As BotAccountMgr
        Private ReadOnly _bridge As BridgeService
        Private ReadOnly _sessionMgr As BotSessionMgr
        Private ReadOnly _population As BotPopulationManager
        Private ReadOnly _hire As HireManager
        Private ReadOnly _texts As BotTextPool
        Private ReadOnly _migrations As MigrationManager
        Private ReadOnly _records As New Dictionary(Of ULong, BotRecord)()
        Private _running As Boolean

        Public Sub New(cfg As AppConfig)
            _cfg = cfg
            _db = New MySqlGateway(cfg)
            _repo = New BotRepository(_db, cfg)
            _accounts = New BotAccountMgr(_db, cfg)
            _bridge = New BridgeService(cfg, _registry)
            _sessionMgr = New BotSessionMgr()
            _population = New BotPopulationManager(_db, cfg)
            _hire = New HireManager(_db, cfg)
            _texts = New BotTextPool(_db, cfg)
            _migrations = New MigrationManager(_db, cfg)
        End Sub

        Public ReadOnly Property Registry As BotRegistry
            Get
                Return _registry
            End Get
        End Property

        Public ReadOnly Property Sessions As Dictionary(Of ULong, BotSession)
            Get
                Return _sessionMgr.Snapshot()
            End Get
        End Property

        Public ReadOnly Property Repository As BotRepository
            Get
                Return _repo
            End Get
        End Property

        Public ReadOnly Property Accounts As BotAccountMgr
            Get
                Return _accounts
            End Get
        End Property

        Public ReadOnly Property Bridge As BridgeService
            Get
                Return _bridge
            End Get
        End Property

        Public ReadOnly Property SessionMgr As BotSessionMgr
            Get
                Return _sessionMgr
            End Get
        End Property

        Public ReadOnly Property Population As BotPopulationManager
            Get
                Return _population
            End Get
        End Property

        Public ReadOnly Property Hire As HireManager
            Get
                Return _hire
            End Get
        End Property

        Public ReadOnly Property Texts As BotTextPool
            Get
                Return _texts
            End Get
        End Property

        Public ReadOnly Property Migrations As MigrationManager
            Get
                Return _migrations
            End Get
        End Property

        Public Sub Load(Optional limit As Integer = 500)
            _accounts.Load(_repo)
            For Each bot As BotRecord In _repo.LoadBots(limit)
                _records(bot.Guid) = bot
                _registry.Register(bot.Guid, bot.Name, bot.Personality, bot.RngSeed)
                Dim e As BotRegistry.Entry = _registry.Find(bot.Guid)
                e.SpawnState = bot.SpawnState
                e.OwnerAccountId = bot.OwnerAccountId
                e.OwnerPlayerGuid = bot.OwnerPlayerGuid
                e.FormationType = bot.FormationType
                e.FormationSlot = bot.FormationSlot
                e.FollowDistanceYd = bot.FollowDistanceYd
                e.Level = bot.Level
                e.Race = bot.Race
            Next
            _sessionMgr.LoadFrom(_registry, _repo)
            _hire.LoadFromDb()
            _texts.Load()
            _population.LoadTargets()
        End Sub

        Public Function Record(guid As ULong) As BotRecord
            Dim b As BotRecord = Nothing
            Return If(_records.TryGetValue(guid, b), b, Nothing)
        End Function

        Public Sub Start()
            _bridge.Start()
            _running = True
            Dim fields As New Dictionary(Of String, Object)() From {
                {"unclean_stop", 0}, {"bots", _registry.Count}
            }
            _bridge.Publish("start", Nothing, fields)
        End Sub

        Public Sub [Stop]()
            If Not _running Then Return
            _running = False
            _bridge.Stop()
        End Sub

        ''' <summary>One scheduler/replies pass. Returns the number of bots whose tick was due.</summary>
        Public Function [Step](nowMs As UInteger) As Integer
            Dim due As Integer = _sessionMgr.Update(nowMs)
            _population.OnWorldTick(nowMs, _registry)
            _bridge.Pump()
            For Each line As BridgeService.SpokenLine In _bridge.DrainSpoken()
                Console.WriteLine($"[{line.Channel}] {line.Bot}: {line.Text}")
                If _cfg.ActionsEnable AndAlso line.Action.Act <> Act.None Then
                    Dim e As BotRegistry.Entry = _registry.Find(line.BotGuid)
                    If e IsNot Nothing Then
                        Dim r As CommandResult = CommandParser.ApplyAction(e, line.Action)
                        _registry.RecordIntentHistory(e.Id, nowMs, CType(r.Intent, UInteger), If(r.Handled, CByte(0), CByte(1)))
                        Dim fields As New Dictionary(Of String, Object)() From {
                            {"act", BridgeProtocol.ActName(line.Action.Act)},
                            {"ok", If(r.Handled, 1, 0)},
                            {"reply_to", line.ReplyTo}
                        }
                        If Not r.Handled Then fields("why") = r.Message
                        _bridge.Publish("action_result", Record(e.Id), fields)
                    End If
                End If
            Next
            Return due
        End Function

        Public Function Emit(guid As ULong, type As String, detail As String) As Boolean
            Dim bot As BotRecord = Record(guid)
            If bot Is Nothing Then Return False
            Dim fields As New Dictionary(Of String, Object)() From {{"detail", detail}}
            Return _bridge.Publish(type, bot, fields)
        End Function

        Public Shared Function Run(cfg As AppConfig) As Integer
            Dim server As New BotServer(cfg)
            server.Load()
            Console.WriteLine($"Loaded {server.Registry.Count} bots; accounts={server.Accounts.AccountCount}")
            server.Start()
            Dim cancel As New ManualResetEventSlim(False)
            AddHandler Console.CancelKeyPress, Sub(sender As Object, e As ConsoleCancelEventArgs)
                                                   e.Cancel = True
                                                   cancel.Set()
                                               End Sub
            Try
                Dim lastLog As DateTime = DateTime.UtcNow
                Do While Not cancel.IsSet
                    Dim now As UInteger = CType(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() And &HFFFFFFFF, UInteger)
                    server.[Step](now)
                    If (DateTime.UtcNow - lastLog).TotalSeconds >= 10 Then
                        lastLog = DateTime.UtcNow
                        Console.WriteLine($"bots={server.Registry.Count} sessions={server.SessionMgr.ActiveCount} " &
                                          $"hired={server.Hire.RecordCount} lines={server.Texts.Count} " &
                                          $"client={server.Bridge.ClientAlive} last_event={server.Bridge.LastEventId} " &
                                          $"bridge_error={server.Bridge.LastError}")
                    End If
                    Thread.Sleep(Math.Max(10, cfg.TickMs))
                Loop
            Finally
                server.Stop()
                cancel.Dispose()
            End Try
            Return 0
        End Function

    End Class

End Namespace
