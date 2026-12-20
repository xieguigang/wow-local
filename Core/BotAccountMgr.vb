Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.Text.Json
Imports WOWForeverBot.Database

Namespace WOWForeverBot.Core

    ''' <summary>
    ''' Port of the account/owner parts of V2::BotAccountMgr and OwnerRegistry:
    ''' bot accounts are marked in playerbot_v2_account, ownership is stored on
    ''' the character row (migration 0002).
    ''' </summary>
    Public NotInheritable Class BotAccountMgr

        Private ReadOnly _db As MySqlGateway
        Private ReadOnly _cfg As AppConfig
        Private ReadOnly _accounts As New HashSet(Of UInteger)()
        Private ReadOnly _owners As New Dictionary(Of ULong, UInteger)()
        Private ReadOnly _hireOnly As New HashSet(Of UInteger)()

        Public Sub New(db As MySqlGateway, cfg As AppConfig)
            _db = db
            _cfg = cfg
        End Sub

        Public ReadOnly Property AccountCount As Integer
            Get
                Return _accounts.Count
            End Get
        End Property

        Public Sub Load(repository As BotRepository)
            For Each id As UInteger In repository.LoadAccounts(10000)
                _accounts.Add(id)
            Next
            For Each bot As BotRecord In repository.LoadBots(10000)
                If bot.OwnerAccountId <> 0 Then _owners(bot.Guid) = bot.OwnerAccountId
            Next
            For Each row As String() In _db.Query("SELECT account_id FROM playerbot_v2_hire_pref WHERE hired_only<>0", _cfg.CharactersDatabase)
                Dim id As UInteger = 0
                If row.Length > 0 AndAlso UInteger.TryParse(row(0), id) Then _hireOnly.Add(id)
            Next
        End Sub

        Public Function IsBotAccount(accountId As UInteger) As Boolean
            Return _accounts.Contains(accountId)
        End Function

        Public Function OwnerOf(botGuid As ULong) As UInteger
            Dim owner As UInteger = 0
            Return If(_owners.TryGetValue(botGuid, owner), owner, 0UI)
        End Function

        Public Function IsHireOnly(accountId As UInteger) As Boolean
            Return _hireOnly.Contains(accountId)
        End Function

        Public Function GetSquadPreset(ownerAccountId As UInteger, name As String) As JsonDocument
            Dim rows As List(Of String()) = _db.Query(
                "SELECT payload_json FROM playerbot_v2_squad_preset WHERE owner_account_id=" &
                ownerAccountId.ToString(CultureInfo.InvariantCulture) & " AND preset_name='" &
                Escape(name) & "'", _cfg.CharactersDatabase)
            If rows.Count = 0 OrElse rows(0).Length = 0 Then Return Nothing
            Try
                Return JsonDocument.Parse(rows(0)(0))
            Catch
                Return Nothing
            End Try
        End Function

        Public Sub SaveSquadPreset(ownerAccountId As UInteger, name As String, payload As String)
            _db.Execute(
                "INSERT INTO playerbot_v2_squad_preset (owner_account_id, preset_name, payload_json) VALUES (" &
                ownerAccountId.ToString(CultureInfo.InvariantCulture) & ",'" & Escape(name) & "','" & Escape(payload) &
                "') ON DUPLICATE KEY UPDATE payload_json=VALUES(payload_json), saved_at=CURRENT_TIMESTAMP",
                _cfg.CharactersDatabase)
        End Sub

        Public Shared Function Escape(value As String) As String
            Return If(value, "").Replace("\", "\\").Replace("'", "\'")
        End Function

    End Class

End Namespace
