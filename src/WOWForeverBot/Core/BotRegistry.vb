Imports System
Imports System.Collections.Concurrent
Imports System.Collections.Generic

Namespace WOWForeverBot.Core

    ''' <summary>
    ''' Port of Bot/BotRegistry.h: owns the per-bot instances, the bounded
    ''' intent-execution ring and the bounded pending-loot queue. Lifecycle
    ''' decisions stay in BotServer/BotSession, as in the C++ module.
    ''' </summary>
    Public NotInheritable Class BotRegistry

        Public Const IntentHistoryCap As Integer = 32
        Public Const PendingLootMax As Integer = 64

        Public NotInheritable Class Entry
            Public Property Id As ULong
            Public Property Name As String = ""
            Public Property Personality As BotPersonality = BotPersonality.DefaultPersonality()
            Public Property RngSeed As ULong
            Public Property Level As Byte
            Public Property Race As Byte
            Public Property State As BotState = BotState.LoggingIn
            Public Property Tier As ActivityTier = ActivityTier.Idle
            Public Property SpawnState As SpawnState = SpawnState.Warm
            Public Property OwnerAccountId As UInteger
            Public Property OwnerPlayerGuid As ULong
            Public Property FormationType As Byte
            Public Property FormationSlot As Byte
            Public Property FollowDistanceYd As Single = 5.0F
            Public Property LastActive As DateTime = DateTime.UtcNow
            Public Property PausedUntilMs As UInteger
            Public Property NextIntentId As ULong
            Public ReadOnly History As New List(Of IntentHistoryEntry)()
            Public ReadOnly PendingLoot As New Queue(Of ULong)()
        End Class

        Private ReadOnly _entries As New ConcurrentDictionary(Of ULong, Entry)()

        Public ReadOnly Property Count As Integer
            Get
                Return _entries.Count
            End Get
        End Property

        Public Function Register(id As ULong, name As String, personality As BotPersonality, seed As ULong) As Entry
            Dim e As New Entry() With {
                .Id = id,
                .Name = If(name, id.ToString()),
                .Personality = If(personality, BotPersonality.DefaultPersonality()),
                .RngSeed = seed
            }
            _entries.AddOrUpdate(id, e, Function(k, old) e)
            Return e
        End Function

        Public Function Unregister(id As ULong) As Boolean
            Dim removed As Entry = Nothing
            Return _entries.TryRemove(id, removed)
        End Function

        Public Function Has(id As ULong) As Boolean
            Return _entries.ContainsKey(id)
        End Function

        Public Function Find(id As ULong) As Entry
            Dim e As Entry = Nothing
            Return If(_entries.TryGetValue(id, e), e, Nothing)
        End Function

        Public Function All() As IEnumerable(Of Entry)
            Return _entries.Values
        End Function

        Public Sub RecordIntentHistory(id As ULong, nowMs As UInteger, kind As UInteger, result As Byte,
                                       Optional x As Single = 0.0F, Optional y As Single = 0.0F, Optional z As Single = 0.0F)
            Dim e As Entry = Find(id)
            If e Is Nothing Then Return
            SyncLock e
                Dim rec As New IntentHistoryEntry() With {
                    .TimestampMs = nowMs, .IntentKind = kind, .Result = result,
                    .X = x, .Y = y, .Z = z
                }
                If e.History.Count = IntentHistoryCap Then e.History.RemoveAt(0)
                e.History.Add(rec)
            End SyncLock
        End Sub

        Public Function ReadIntentHistory(id As ULong) As IntentHistoryEntry()
            Dim e As Entry = Find(id)
            If e Is Nothing Then Return New IntentHistoryEntry() {}
            SyncLock e
                Return e.History.ToArray()
            End SyncLock
        End Function

        Public Sub PushLoot(id As ULong, corpseGuid As ULong)
            Dim e As Entry = Find(id)
            If e Is Nothing Then Return
            SyncLock e
                If e.PendingLoot.Count < PendingLootMax Then e.PendingLoot.Enqueue(corpseGuid)
            End SyncLock
        End Sub

        Public Function TryPopLoot(id As ULong, ByRef corpseGuid As ULong) As Boolean
            Dim e As Entry = Find(id)
            If e Is Nothing Then Return False
            SyncLock e
                If e.PendingLoot.Count = 0 Then Return False
                corpseGuid = e.PendingLoot.Dequeue()
                Return True
            End SyncLock
        End Function

        Public Function PeekLootSize(id As ULong) As Integer
            Dim e As Entry = Find(id)
            If e Is Nothing Then Return 0
            SyncLock e
                Return e.PendingLoot.Count
            End SyncLock
        End Function

        Public Sub Pause(id As ULong, untilMs As UInteger)
            Dim e As Entry = Find(id)
            If e Is Nothing Then Return
            SyncLock e
                e.PausedUntilMs = untilMs
            End SyncLock
        End Sub

        Public Function IsPaused(id As ULong, nowMs As UInteger) As Boolean
            Dim e As Entry = Find(id)
            If e Is Nothing Then Return False
            SyncLock e
                Return e.PausedUntilMs > nowMs
            End SyncLock
        End Function

    End Class

End Namespace
