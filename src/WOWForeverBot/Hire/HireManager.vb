Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.Linq
Imports WOWForeverBot.Database

Namespace WOWForeverBot.Hire

    Public Enum HireGrade As Byte
        None = 0
        Sellsword = 1
        Veteran = 2
        Legend = 3
        Loan = 9
    End Enum

    Public Enum Broker As Byte
        None = 0
        Inn = 1
        Capital = 2
        BlackMarket = 3
    End Enum

    Public NotInheritable Class HireRecord
        Public Property Grade As HireGrade = HireGrade.None
        Public Property Price As ULong
        Public Property PaidUntil As ULong
    End Class

    ''' <summary>
    ''' Port of Hire/HirePolicy.h and Hire/HireMgr.h DB-backed state. The
    ''' health/broker/NPC parts need the game world and stay in ForeverCore.
    ''' </summary>
    Public NotInheritable Class HireManager

        Public Const PartyPlaces As UInteger = 4
        Public Const RaidPlaces As UInteger = 39
        Public Const DaySeconds As ULong = 86400UL
        Public Const MinPriceCopper As ULong = 100UL
        Public Const LoanGradeDb As Byte = 9
        Public Const LoanGraceMs As UInteger = 120000UI

        Private ReadOnly _db As MySqlGateway
        Private ReadOnly _cfg As AppConfig
        Private ReadOnly _records As New Dictionary(Of ULong, HireRecord)()
        Private ReadOnly _optedIn As New HashSet(Of UInteger)()

        Public Sub New(db As MySqlGateway, cfg As AppConfig)
            _db = db
            _cfg = cfg
        End Sub

        Public Sub LoadFromDb()
            _records.Clear()
            _optedIn.Clear()
            For Each row As String() In _db.Query(
                "SELECT character_guid_low, hire_grade, hire_price, hire_paid_until FROM playerbot_v2_character WHERE hire_grade<>0",
                _cfg.CharactersDatabase)
                If row.Length < 4 Then Continue For
                Dim guid As ULong = 0
                If Not ULong.TryParse(row(0), guid) Then Continue For
                Dim grade As Byte = 0
                Byte.TryParse(row(1), grade)
                _records(guid) = New HireRecord() With {
                    .Grade = CType(grade, HireGrade),
                    .Price = ParseULong(row(2)),
                    .PaidUntil = ParseULong(row(3))
                }
            Next
            For Each row As String() In _db.Query("SELECT account_id FROM playerbot_v2_hire_pref WHERE hired_only<>0", _cfg.CharactersDatabase)
                If row.Length > 0 Then
                    Dim id As UInteger = 0
                    If UInteger.TryParse(row(0), id) Then _optedIn.Add(id)
                End If
            Next
        End Sub

        Public ReadOnly Property RecordCount As Integer
            Get
                Return _records.Count
            End Get
        End Property

        Public Function RecordOf(bot As ULong) As HireRecord
            Dim r As HireRecord = Nothing
            Return If(_records.TryGetValue(bot, r), r, New HireRecord())
        End Function

        Public Function OptedIn(accountId As UInteger) As Boolean
            Return _optedIn.Contains(accountId)
        End Function

        Public Function MustHireAccount(accountId As UInteger) As Boolean
            Return _cfg.HireMode = 2 OrElse (_cfg.HireMode = 1 AndAlso OptedIn(accountId))
        End Function

        Public Function CountGrade(grade As HireGrade) As Integer
            Return System.Linq.Enumerable.Count(_records.Values, Function(r) r.Grade = grade)
        End Function

        ''' <summary>Upkeep due for one day, in copper; 0 when nothing is owed.</summary>
        Public Function UpkeepDue(bot As ULong, nowSeconds As ULong) As ULong
            Dim r As HireRecord = RecordOf(bot)
            If r.Grade = HireGrade.None OrElse r.Grade = HireGrade.Loan OrElse r.Price = 0 Then Return 0UL
            If r.PaidUntil >= nowSeconds Then Return 0UL
            Return Math.Max(MinPriceCopper, (r.Price * CULng(_cfg.HireUpkeepPct)) \ 100UL)
        End Function

        Public Function IsLoanSettled(bot As ULong, nowMs As UInteger) As Boolean
            Dim r As HireRecord = RecordOf(bot)
            If r.Grade <> HireGrade.Loan Then Return False
            Return r.PaidUntil = 0UL OrElse nowMs - CType(r.PaidUntil, UInteger) >= LoanGraceMs
        End Function

        Public Shared Function BrokerSells(broker As Broker, grade As HireGrade) As Boolean
            Select Case broker
                Case Broker.Inn : Return grade = HireGrade.Sellsword
                Case Broker.Capital : Return grade = HireGrade.Sellsword OrElse grade = HireGrade.Veteran
                Case Broker.BlackMarket : Return grade = HireGrade.Legend
                Case Else : Return False
            End Select
        End Function

        Public Shared Function GradeForLevel(grade As HireGrade, level As Byte, cap As Byte) As Boolean
            If grade = HireGrade.Sellsword Then Return level >= 1
            Return (grade = HireGrade.Veteran OrElse grade = HireGrade.Legend) AndAlso level >= cap
        End Function

        ''' <summary>Hire/HirePolicy.h price at the cap for a party/raid package.</summary>
        Public Shared Function PriceFor(grade As HireGrade, level As Byte, cap As Byte, places As UInteger) As ULong
            Dim party As ULong = 0UL
            Dim raid As ULong = 0UL
            Select Case grade
                Case HireGrade.Sellsword
                    party = 10000UL : raid = 200000UL
                Case HireGrade.Veteran
                    party = 30000UL : raid = 600000UL
                Case HireGrade.Legend
                    party = 50000UL : raid = 1000000UL
                Case Else
                    Return 0UL
            End Select
            Dim package As ULong = If(places <= PartyPlaces, party, raid)
            Dim perBot As ULong = Math.Max(MinPriceCopper, package \ CULng(Math.Max(1UI, places)))
            If grade = HireGrade.Sellsword AndAlso level < cap AndAlso cap > 0 Then
                Dim ratio As Double = CDbl(level) / cap
                perBot = CULng(Math.Max(CDbl(MinPriceCopper), perBot * ratio * ratio))
            End If
            Return perBot
        End Function

        Private Shared Function ParseULong(s As String) As ULong
            Dim v As ULong = 0UL
            ULong.TryParse(If(s, ""), NumberStyles.None, CultureInfo.InvariantCulture, v)
            Return v
        End Function

    End Class

End Namespace
