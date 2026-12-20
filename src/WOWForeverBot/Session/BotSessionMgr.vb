Imports System
Imports System.Collections.Generic
Imports System.Linq
Imports WOWForeverBot.Core
Imports WOWForeverBot.Database

Namespace WOWForeverBot.Session

    ''' <summary>
    ''' Port of Session/BotSessionMgr.h. The C++ manager keeps headless bot
    ''' sessions in a parallel list instead of sWorld->AddSession() so a bot
    ''' cannot kick the GM sharing its account. Here "headless" means the
    ''' session is owned by this manager, not by a real client/self-bot.
    ''' </summary>
    Public NotInheritable Class BotSessionMgr

        Public NotInheritable Class LoginResult
            Public Property Ok As Boolean
            Public Property Reason As String = ""
        End Class

        Public NotInheritable Class BatchResult
            Public Property Attempted As UInteger
            Public Property Succeeded As UInteger
            Public Property SkippedAlreadyInWorld As UInteger
        End Class

        Private ReadOnly _sessions As New Dictionary(Of ULong, BotSession)()
        Private ReadOnly _headless As New HashSet(Of ULong)()
        Private ReadOnly _ownerAccounts As New Dictionary(Of ULong, UInteger)()

        Public ReadOnly Property ActiveCount As Integer
            Get
                SyncLock _sessions
                    Return _sessions.Count
                End SyncLock
            End Get
        End Property

        Public Sub LoadFrom(registry As BotRegistry, repository As BotRepository)
            For Each entry As BotRegistry.Entry In registry.All()
                _ownerAccounts(entry.Id) = entry.OwnerAccountId
                Dim bot As BotRecord = repository.LoadBot(entry.Id)
                Dim active As Boolean = bot IsNot Nothing AndAlso bot.SpawnState = SpawnState.Active
                _sessions(entry.Id) = New BotSession(entry.Id) With {
                    .State = If(active, BotState.Idle, BotState.LoggingIn),
                    .Tier = ActivityTier.Idle
                }
                If active Then _headless.Add(entry.Id)
            Next
        End Sub

        Public Function LoginBot(guid As ULong) As LoginResult
            SyncLock _sessions
                If _sessions.ContainsKey(guid) Then
                    Return New LoginResult() With {.Reason = "already logged in"}
                End If
                Dim session As New BotSession(guid) With {
                    .State = BotState.LoggingIn,
                    .Tier = ActivityTier.Idle
                }
                _sessions(guid) = session
                _headless.Add(guid)
                Return New LoginResult() With {.Ok = True}
            End SyncLock
        End Function

        Public Function LogoutBot(guid As ULong) As Boolean
            SyncLock _sessions
                Dim removed As Boolean = _sessions.Remove(guid)
                _headless.Remove(guid)
                Return removed
            End SyncLock
        End Function

        Public Function LoginAll(cap As UInteger) As BatchResult
            Dim result As New BatchResult()
            SyncLock _sessions
                For Each guid As ULong In _ownerAccounts.Keys.OrderBy(Function(g) g)
                    If cap > 0 AndAlso CUInt(_sessions.Count) >= cap Then Exit For
                    result.Attempted += 1UI
                    If _sessions.ContainsKey(guid) Then
                        result.SkippedAlreadyInWorld += 1UI
                    Else
                        _sessions(guid) = New BotSession(guid) With {.State = BotState.LoggingIn}
                        _headless.Add(guid)
                        result.Succeeded += 1UI
                    End If
                Next
            End SyncLock
            Return result
        End Function

        Public Function LogoutAll() As UInteger
            SyncLock _sessions
                Dim n As UInteger = CType(_sessions.Count, UInteger)
                _sessions.Clear()
                _headless.Clear()
                Return n
            End SyncLock
        End Function

        ''' <summary>Per-tick driver: tick each session's scheduler and reap finished logouts.</summary>
        Public Function Update(nowMs As UInteger) As Integer
            Dim due As Integer = 0
            SyncLock _sessions
                For Each session As BotSession In _sessions.Values.ToArray()
                    If session.State = BotState.LoggingOut Then
                        _sessions.Remove(session.Id)
                        _headless.Remove(session.Id)
                        Continue For
                    End If
                    session.SetTier(session.ClassifyTier(), nowMs)
                    If session.Tick(nowMs) Then due += 1
                Next
            End SyncLock
            Return due
        End Function

        Public Function IsHeadless(guid As ULong) As Boolean
            SyncLock _sessions
                Return _headless.Contains(guid)
            End SyncLock
        End Function

        Public Function HeadlessCountOnAccount(accountId As UInteger) As Integer
            SyncLock _sessions
                Return System.Linq.Enumerable.Count(_sessions.Keys, Function(g)
                                                                       Dim owner As UInteger = 0
                                                                       Return _ownerAccounts.TryGetValue(g, owner) AndAlso owner = accountId
                                                                   End Function)
            End SyncLock
        End Function

        Public Function Find(guid As ULong) As BotSession
            SyncLock _sessions
                Dim s As BotSession = Nothing
                Return If(_sessions.TryGetValue(guid, s), s, Nothing)
            End SyncLock
        End Function

        Public Function Snapshot() As Dictionary(Of ULong, BotSession)
            SyncLock _sessions
                Return New Dictionary(Of ULong, BotSession)(_sessions)
            End SyncLock
        End Function

    End Class

End Namespace
