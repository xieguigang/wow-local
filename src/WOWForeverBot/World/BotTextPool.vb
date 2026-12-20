Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.Linq
Imports System.Text
Imports WOWForeverBot.Database

Namespace WOWForeverBot.World

    ''' <summary>
    ''' Port of Bot/BotTextMgr.h's read-only line pool: weighted ike3 lines
    ''' from the shared playerbot_v2_bot_text / _chance tables.
    ''' </summary>
    Public NotInheritable Class BotTextPool

        Public NotInheritable Class Line
            Public Property Text As String = ""
            Public Property Yell As Boolean
        End Class

        Private NotInheritable Class TextRow
            Public Property Name As String = ""
            Public Property Text As String = ""
            Public Property SayType As Integer
            Public Property ReplyType As Integer
            Public Property Weight As UInteger = 1UI
        End Class

        Private ReadOnly _db As MySqlGateway
        Private ReadOnly _cfg As AppConfig
        Private ReadOnly _rows As New List(Of TextRow)()
        Private ReadOnly _chances As New Dictionary(Of String, Single)(StringComparer.OrdinalIgnoreCase)

        Public Sub New(db As MySqlGateway, cfg As AppConfig)
            _db = db
            _cfg = cfg
        End Sub

        Public ReadOnly Property Count As Integer
            Get
                Return _rows.Count
            End Get
        End Property

        Public Sub Load()
            _rows.Clear()
            _chances.Clear()
            Dim hasWeight As Boolean = _db.Query(
                "SHOW COLUMNS FROM playerbot_v2_bot_text LIKE 'weight'", _cfg.SharedDatabase).Count > 0
            Dim columns As String = "name, text, say_type, reply_type"
            If hasWeight Then columns &= ", weight"
            For Each row As String() In _db.Query("SELECT " & columns & " FROM playerbot_v2_bot_text", _cfg.SharedDatabase)
                If row.Length < 4 Then Continue For
                Dim weight As UInteger = 1UI
                If hasWeight AndAlso row.Length > 4 Then UInteger.TryParse(row(4), weight)
                _rows.Add(New TextRow() With {
                    .Name = row(0), .Text = row(1),
                    .SayType = ParseInt(row(2)), .ReplyType = ParseInt(row(3)),
                    .Weight = If(weight = 0UI, 1UI, weight)
                })
            Next
            For Each row As String() In _db.Query("SELECT name, chance FROM playerbot_v2_bot_text_chance", _cfg.SharedDatabase)
                If row.Length < 2 Then Continue For
                Dim chance As Single = 0F
                If Single.TryParse(row(1), NumberStyles.Float, CultureInfo.InvariantCulture, chance) Then
                    _chances(row(0)) = chance
                End If
            Next
        End Sub

        Public Function HasKey(key As String) As Boolean
            Return _rows.Any(Function(r) String.Equals(r.Name, key, StringComparison.OrdinalIgnoreCase))
        End Function

        Public Function Pick(key As String, Optional placeholders As Dictionary(Of String, String) = Nothing) As Line
            Return PickKeys(New String() {key}, placeholders)
        End Function

        Public Function [Get](key As String, Optional placeholders As Dictionary(Of String, String) = Nothing) As String
            Return Pick(key, placeholders).Text
        End Function

        Public Function PickKeys(keys As IEnumerable(Of String),
                                 Optional placeholders As Dictionary(Of String, String) = Nothing) As Line
            Dim wanted As New HashSet(Of String)(keys, StringComparer.OrdinalIgnoreCase)
            Dim candidates As List(Of TextRow) = _rows.Where(Function(r) wanted.Contains(r.Name)).ToList()
            If candidates.Count = 0 Then Return New Line()
            Dim total As ULong = CULng(candidates.Sum(Function(r) CULng(r.Weight)))
            Dim roll As ULong = CULng(New Random(StableSeed(String.Join("|", wanted.OrderBy(Function(s) s)))).NextDouble() * CDbl(total))
            Dim acc As ULong = 0UL
            For Each r As TextRow In candidates
                acc += r.Weight
                If roll < acc Then
                    Return New Line() With {.Text = Fill(r.Text, placeholders), .Yell = r.SayType = 1}
                End If
            Next
            Dim last As TextRow = candidates(candidates.Count - 1)
            Return New Line() With {.Text = Fill(last.Text, placeholders), .Yell = last.SayType = 1}
        End Function

        Public Function GetReply(replyType As Integer, otherName As String) As String
            Dim candidates As List(Of TextRow) = _rows.Where(
                Function(r) r.Name.Equals("reply", StringComparison.OrdinalIgnoreCase) AndAlso r.ReplyType = replyType).ToList()
            If candidates.Count = 0 Then Return ""
            Dim ph As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase) From {{"%s", otherName}}
            Dim pick As TextRow = candidates(New Random(StableSeed("reply" & replyType.ToString(CultureInfo.InvariantCulture))).Next(candidates.Count))
            Return Fill(pick.Text, ph)
        End Function

        Public Function RollChance(key As String) As Boolean
            Dim chance As Single = 0F
            If Not _chances.TryGetValue(key, chance) Then Return True
            Return New Random(StableSeed("chance" & key)).NextDouble() * 100.0 < chance * _cfg.ChatterChanceScale
        End Function

        Public Shared Function Fill(text As String, Optional placeholders As Dictionary(Of String, String) = Nothing) As String
            If placeholders Is Nothing OrElse String.IsNullOrEmpty(text) Then Return If(text, "")
            Dim result As String = text
            For Each kv As KeyValuePair(Of String, String) In placeholders
                result = result.Replace(kv.Key, kv.Value)
            Next
            Return result
        End Function

        Private Shared Function StableSeed(text As String) As Integer
            Dim hash As Integer = 17
            For Each c As Char In If(text, "")
                hash = hash * 31 + AscW(c)
            Next
            Return hash
        End Function

        Private Shared Function ParseInt(s As String) As Integer
            Dim v As Integer = 0
            Integer.TryParse(s, v)
            Return v
        End Function

    End Class

End Namespace
