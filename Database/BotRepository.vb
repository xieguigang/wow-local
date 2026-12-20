Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports WOWForeverBot.Core

Namespace WOWForeverBot.Database

    ''' <summary>
    ''' One row of playerbot_v2_character joined with the TrinityCore
    ''' characters table — the C++ module never mirrors character attributes.
    ''' </summary>
    Public NotInheritable Class BotRecord
        Public Property Guid As ULong
        Public Property Name As String = ""
        Public Property Account As UInteger
        Public Property Race As Byte
        Public Property ClassId As Byte
        Public Property Level As Byte
        Public Property Money As ULong
        Public Property X As Single
        Public Property Y As Single
        Public Property Z As Single
        Public Property Map As UShort
        Public Property Zone As UShort
        Public Property SpawnState As SpawnState
        Public Property RngSeed As ULong
        Public Property OwnerAccountId As UInteger
        Public Property OwnerPlayerGuid As ULong
        Public Property FormationType As Byte
        Public Property FormationSlot As Byte
        Public Property FollowDistanceYd As Single
        Public Property HireGrade As Byte
        Public Property HirePrice As ULong
        Public Property HirePaidUntil As ULong
        Public Property Personality As BotPersonality = BotPersonality.DefaultPersonality()

        Public ReadOnly Property ClassName As String
            Get
                Return BotRepository.ClassName(ClassId)
            End Get
        End Property

        Public ReadOnly Property RaceName As String
            Get
                Return BotRepository.RaceName(Race)
            End Get
        End Property
    End Class

    ''' <summary>
    ''' Read/write access to the playerbot_v2_* tables. Character attributes
    ''' stay in the standard `characters` table, exactly as v2/SCHEMA.md requires.
    ''' </summary>
    Public NotInheritable Class BotRepository

        Private ReadOnly _db As MySqlGateway
        Private ReadOnly _cfg As AppConfig

        Public Sub New(db As MySqlGateway, cfg As AppConfig)
            If db Is Nothing Then Throw New ArgumentNullException(NameOf(db))
            If cfg Is Nothing Then Throw New ArgumentNullException(NameOf(cfg))
            _db = db
            _cfg = cfg
        End Sub

        Public Function CountBots() As Integer
            Dim rows As List(Of String()) = _db.Query("SELECT COUNT(*) FROM playerbot_v2_character", _cfg.CharactersDatabase)
            Return If(rows.Count > 0, Integer.Parse(rows(0)(0), CultureInfo.InvariantCulture), 0)
        End Function

        Public Function LoadAccounts(Optional limit As Integer = 100) As List(Of UInteger)
            Dim result As New List(Of UInteger)()
            Dim rows As List(Of String()) = _db.Query(
                "SELECT account_id FROM playerbot_v2_account ORDER BY account_id LIMIT " & limit.ToString(CultureInfo.InvariantCulture),
                _cfg.CharactersDatabase)
            For Each row As String() In rows
                Dim id As UInteger = 0
                If row.Length > 0 AndAlso UInteger.TryParse(row(0), id) Then result.Add(id)
            Next
            Return result
        End Function

        Private Const BotSelect As String =
            "SELECT c.character_guid_low, ch.name, ch.account, ch.race, ch.class, ch.level, ch.money, " &
            "ch.position_x, ch.position_y, ch.position_z, ch.map, ch.zone, c.spawn_state, c.rng_seed, " &
            "c.owner_account_id, c.owner_player_guid, c.formation_type, c.formation_slot, c.follow_distance_yd, " &
            "c.hire_grade, c.hire_price, c.hire_paid_until, " &
            "p.skill_tier, p.verbosity, p.aggression, p.risk_tolerance, p.politeness, p.loyalty, " &
            "p.activity_pref, p.response_delay_ms, p.response_jitter_ms, p.mistake_rate " &
            "FROM playerbot_v2_character c " &
            "LEFT JOIN characters ch ON ch.guid = c.character_guid_low " &
            "LEFT JOIN playerbot_v2_personality p ON p.character_guid_low = c.character_guid_low "

        Public Function LoadBots(Optional limit As Integer = 500, Optional minSpawnState As Integer = 0) As List(Of BotRecord)
            Dim result As New List(Of BotRecord)()
            Dim sql As String = BotSelect &
                "WHERE c.spawn_state >= " & minSpawnState.ToString(CultureInfo.InvariantCulture) &
                " ORDER BY c.character_guid_low LIMIT " & limit.ToString(CultureInfo.InvariantCulture)
            For Each row As String() In _db.Query(sql, _cfg.CharactersDatabase)
                result.Add(ParseBot(row))
            Next
            Return result
        End Function

        Public Function LoadBot(guid As ULong) As BotRecord
            Dim rows As List(Of String()) = _db.Query(BotSelect & "WHERE c.character_guid_low = " & guid.ToString(CultureInfo.InvariantCulture), _cfg.CharactersDatabase)
            Return If(rows.Count > 0, ParseBot(rows(0)), Nothing)
        End Function

        Private Shared Function ParseBot(row As String()) As BotRecord
            Dim rec As New BotRecord()
            rec.Guid = U(row, 0)
            rec.Name = S(row, 1)
            rec.Account = U32(row, 2)
            rec.Race = B(row, 3)
            rec.ClassId = B(row, 4)
            rec.Level = B(row, 5)
            rec.Money = U(row, 6)
            rec.X = F(row, 7)
            rec.Y = F(row, 8)
            rec.Z = F(row, 9)
            rec.Map = US(row, 10)
            rec.Zone = US(row, 11)
            rec.SpawnState = CType(B(row, 12), SpawnState)
            rec.RngSeed = U(row, 13)
            rec.OwnerAccountId = U32(row, 14)
            rec.OwnerPlayerGuid = U(row, 15)
            rec.FormationType = B(row, 16)
            rec.FormationSlot = B(row, 17)
            rec.FollowDistanceYd = F(row, 18)
            rec.HireGrade = B(row, 19)
            rec.HirePrice = U(row, 20)
            rec.HirePaidUntil = U(row, 21)
            rec.Personality = New BotPersonality() With {
                .SkillTier = CType(B(row, 22), SkillTier),
                .Verbosity = CType(B(row, 23), Verbosity),
                .Aggression = CType(B(row, 24), Aggression),
                .RiskTolerance = CType(B(row, 25), RiskTolerance),
                .Politeness = CType(B(row, 26), Politeness),
                .Loyalty = CType(B(row, 27), Loyalty),
                .ActivityPref = B(row, 28),
                .ResponseDelayMs = US(row, 29),
                .ResponseJitterMs = US(row, 30),
                .MistakeRate = B(row, 31)
            }
            If String.IsNullOrEmpty(rec.Name) Then rec.Name = "Bot" & rec.Guid.ToString(CultureInfo.InvariantCulture)
            Return rec
        End Function

        Public Function LoadPersonality(guid As ULong, seed As ULong) As BotPersonality
            Dim rows As List(Of String()) = _db.Query(
                "SELECT skill_tier, verbosity, aggression, risk_tolerance, politeness, loyalty, activity_pref, " &
                "response_delay_ms, response_jitter_ms, mistake_rate FROM playerbot_v2_personality WHERE character_guid_low=" &
                guid.ToString(CultureInfo.InvariantCulture), _cfg.CharactersDatabase)
            If rows.Count = 0 Then Return BotPersonality.RandomPersonality(seed)
            Dim row As String() = rows(0)
            Return New BotPersonality() With {
                .SkillTier = CType(B(row, 0), SkillTier),
                .Verbosity = CType(B(row, 1), Verbosity),
                .Aggression = CType(B(row, 2), Aggression),
                .RiskTolerance = CType(B(row, 3), RiskTolerance),
                .Politeness = CType(B(row, 4), Politeness),
                .Loyalty = CType(B(row, 5), Loyalty),
                .ActivityPref = B(row, 6),
                .ResponseDelayMs = US(row, 7),
                .ResponseJitterMs = US(row, 8),
                .MistakeRate = B(row, 9)
            }
        End Function

        Public Function LoadOwnerLanguage(accountId As UInteger) As Byte
            Dim rows As List(Of String()) = _db.Query(
                "SELECT language FROM playerbot_v2_owner_language WHERE owner_account_id=" & accountId.ToString(CultureInfo.InvariantCulture),
                _cfg.CharactersDatabase)
            Return If(rows.Count > 0, B(rows(0), 0), CType(0, Byte))
        End Function

        Public Function LoadOwnerTactics(accountId As UInteger) As Dictionary(Of UInteger, String)
            Dim result As New Dictionary(Of UInteger, String)()
            Dim rows As List(Of String()) = _db.Query(
                "SELECT boss_entry, tactics FROM playerbot_v2_owner_tactics WHERE owner_account_id=" & accountId.ToString(CultureInfo.InvariantCulture),
                _cfg.CharactersDatabase)
            For Each row As String() In rows
                If row.Length >= 2 Then result(U32(row, 0)) = row(1)
            Next
            Return result
        End Function

        Public Function LoadPopulationTargets(Optional limit As Integer = 20) As List(Of String())
            Return _db.Query("SELECT target_id, realm_id, effective_at, total_target, floor, ceiling, horde_pct, payload_json " &
                             "FROM playerbot_v2_population_target ORDER BY effective_at DESC LIMIT " & limit.ToString(CultureInfo.InvariantCulture),
                             _cfg.CharactersDatabase)
        End Function

        Public Function LoadBotTexts(Optional limit As Integer = 20) As List(Of String())
            Return _db.Query("SELECT * FROM playerbot_v2_bot_text LIMIT " & limit.ToString(CultureInfo.InvariantCulture), _cfg.SharedDatabase)
        End Function

        ''' <summary>Marks a bot active; mirrors the C++ playerbot_v2_character.last_active_at write.</summary>
        Public Sub TouchBot(guid As ULong)
            _db.Execute("UPDATE playerbot_v2_character SET last_active_at=NOW() WHERE character_guid_low=" &
                        guid.ToString(CultureInfo.InvariantCulture), _cfg.CharactersDatabase)
        End Sub

        Public Shared Function ClassName(id As Byte) As String
            Select Case id
                Case 1 : Return "warrior"
                Case 2 : Return "paladin"
                Case 3 : Return "hunter"
                Case 4 : Return "rogue"
                Case 5 : Return "priest"
                Case 6 : Return "deathknight"
                Case 7 : Return "shaman"
                Case 8 : Return "mage"
                Case 9 : Return "warlock"
                Case 10 : Return "monk"
                Case 11 : Return "druid"
                Case 12 : Return "demonhunter"
                Case 13 : Return "evoker"
                Case Else : Return "unknown"
            End Select
        End Function

        Public Shared Function RaceName(id As Byte) As String
            Select Case id
                Case 1 : Return "human"
                Case 2 : Return "orc"
                Case 3 : Return "dwarf"
                Case 4 : Return "nightelf"
                Case 5 : Return "undead"
                Case 6 : Return "tauren"
                Case 7 : Return "gnome"
                Case 8 : Return "troll"
                Case 9 : Return "goblin"
                Case 10 : Return "bloodelf"
                Case 11 : Return "draenei"
                Case 12 : Return "darkirondwarf"
                Case 13 : Return "worgen"
                Case 14 : Return "pandaren"
                Case Else : Return "unknown"
            End Select
        End Function

        Private Shared Function S(row As String(), i As Integer) As String
            Return If(i < row.Length, row(i), "")
        End Function

        Private Shared Function U(row As String(), i As Integer) As ULong
            Dim v As ULong = 0
            ULong.TryParse(S(row, i), v)
            Return v
        End Function

        Private Shared Function U32(row As String(), i As Integer) As UInteger
            Dim v As UInteger = 0
            UInteger.TryParse(S(row, i), v)
            Return v
        End Function

        Private Shared Function B(row As String(), i As Integer) As Byte
            Dim v As Byte = 0
            Byte.TryParse(S(row, i), v)
            Return v
        End Function

        Private Shared Function US(row As String(), i As Integer) As UShort
            Dim v As UShort = 0
            UShort.TryParse(S(row, i), v)
            Return v
        End Function

        Private Shared Function F(row As String(), i As Integer) As Single
            Dim v As Single = 0
            Single.TryParse(S(row, i), NumberStyles.Float, CultureInfo.InvariantCulture, v)
            Return v
        End Function

    End Class

End Namespace
