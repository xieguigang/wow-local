Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.Text
Imports System.Text.Json

Namespace WOWForeverBot.Bridge

    ''' <summary>BotBridgeFormat.h: Act, plus the reply/event text rules that need no game state.</summary>
    Public Enum Act
        [None] = 0
        Follow
        Stay
        [Resume]
        Attack
        StopAttack
        Flee
        [GoTo]
        AcceptQuest
        TurnIn
        DropQuest
        ShareQuest
        Unstuck
        Sit
        Stand
        Mount
        Dismount
        Emote
        CastSpell
        OrderAct
        TradeAct
        StepAct
        SignCharter
    End Enum

    Public NotInheritable Class BridgeAction
        Public Property Act As Act = Act.None
        Public Property Target As String = ""
        Public Property Ref As UInteger
        Public Property Quest As UInteger
        Public Property Emote As String = ""
        Public Property Spell As String = ""
        Public Property HasPoint As Boolean
        Public Property HasZ As Boolean
        Public Property X As Single
        Public Property Y As Single
        Public Property Z As Single
        Public Property Place As String = ""
        Public Property Order As String = ""
        Public Property Items As String = ""
        Public Property Dir As String = ""
        Public Property Yards As Single = 5.0F
    End Class

    Public NotInheritable Class BridgeReply
        Public Property ReplyTo As ULong
        Public Property Bot As String = ""
        Public Property Say As String = ""
        Public Property Channel As String = ""
        Public Property Recipient As String = ""
        Public Property Ping As Boolean
        Public Property Action As BridgeAction = New BridgeAction()
        Public Property ActionError As String = ""
        Public Property DelayMs As Integer = -1
    End Class

    Public Module BridgeProtocol

        Public Function ActName(a As Act) As String
            Select Case a
                Case Act.Follow : Return "follow"
                Case Act.Stay : Return "stay"
                Case Act.Resume : Return "resume"
                Case Act.Attack : Return "attack"
                Case Act.StopAttack : Return "stop_attack"
                Case Act.Flee : Return "flee"
                Case Act.GoTo : Return "go_to"
                Case Act.AcceptQuest : Return "accept_quest"
                Case Act.TurnIn : Return "turn_in"
                Case Act.DropQuest : Return "drop_quest"
                Case Act.ShareQuest : Return "share_quest"
                Case Act.Unstuck : Return "unstuck"
                Case Act.Sit : Return "sit"
                Case Act.Stand : Return "stand"
                Case Act.Mount : Return "mount"
                Case Act.Dismount : Return "dismount"
                Case Act.Emote : Return "emote"
                Case Act.CastSpell : Return "cast"
                Case Act.OrderAct : Return "order"
                Case Act.TradeAct : Return "trade"
                Case Act.StepAct : Return "step"
                Case Act.SignCharter : Return "sign_charter"
                Case Else : Return ""
            End Select
        End Function

        Public Function ParseAct(word As String) As Act
            Select Case Lower(word)
                Case "follow" : Return Act.Follow
                Case "stay", "hold", "wait" : Return Act.Stay
                Case "resume" : Return Act.Resume
                Case "attack" : Return Act.Attack
                Case "stop_attack", "stop", "stopattack", "disengage" : Return Act.StopAttack
                Case "flee" : Return Act.Flee
                Case "go_to", "goto", "go", "move_to", "walk_to" : Return Act.GoTo
                Case "accept_quest", "accept", "acceptquest" : Return Act.AcceptQuest
                Case "turn_in", "turnin", "hand_in" : Return Act.TurnIn
                Case "drop_quest", "drop", "abandon_quest", "dropquest" : Return Act.DropQuest
                Case "share_quest", "share", "sharequest" : Return Act.ShareQuest
                Case "unstuck" : Return Act.Unstuck
                Case "sit" : Return Act.Sit
                Case "stand" : Return Act.Stand
                Case "mount" : Return Act.Mount
                Case "dismount" : Return Act.Dismount
                Case "emote" : Return Act.Emote
                Case "cast", "cast_spell", "spell", "castspell" : Return Act.CastSpell
                Case "order", "command" : Return Act.OrderAct
                Case "trade", "give", "give_items", "open_trade" : Return Act.TradeAct
                Case "step", "move", "sidestep", "step_aside", "back_up", "step_back" : Return Act.StepAct
                Case "sign_charter", "sign", "sign_petition", "signcharter", "sign_guild_charter" : Return Act.SignCharter
                Case Else : Return Act.None
            End Select
        End Function

        Public Function EmoteId(word As String) As UInteger
            Select Case Lower(word)
                Case "wave", "hello", "bye" : Return 3
                Case "bow", "thank" : Return 2
                Case "cheer" : Return 4
                Case "laugh" : Return 11
                Case "dance" : Return 10
                Case "salute" : Return 66
                Case "point" : Return 25
                Case "yes", "nod" : Return 273
                Case "no" : Return 274
                Case "cry" : Return 18
                Case "roar" : Return 15
                Case "flex" : Return 23
                Case "kneel" : Return 16
                Case "applaud" : Return 21
                Case "shy" : Return 24
                Case "talk" : Return 1
                Case "question" : Return 6
                Case "exclamation" : Return 5
                Case "rude" : Return 14
                Case "chicken" : Return 19
                Case "beg" : Return 20
                Case "shout" : Return 22
                Case "eat" : Return 7
                Case Else : Return 0
            End Select
        End Function

        Private Function Lower(s As String) As String
            Return If(s, "").ToLowerInvariant()
        End Function

        ''' <summary>Flat object: nested objects and arrays are skipped, not an error.</summary>
        Public Function ParseFlatObject(line As String, ByRef out As Dictionary(Of String, String), ByRef [error] As String) As Boolean
            out = New Dictionary(Of String, String)(StringComparer.Ordinal)
            [error] = ""
            Try
                Using doc As JsonDocument = JsonDocument.Parse(line)
                    If doc.RootElement.ValueKind <> JsonValueKind.Object Then
                        [error] = "not a JSON object"
                        Return False
                    End If
                    For Each prop As JsonProperty In doc.RootElement.EnumerateObject()
                        Select Case prop.Value.ValueKind
                            Case JsonValueKind.String
                                out(prop.Name) = If(prop.Value.GetString(), "")
                            Case JsonValueKind.Number, JsonValueKind.True, JsonValueKind.False, JsonValueKind.Null
                                out(prop.Name) = prop.Value.GetRawText()
                        End Select
                    Next
                End Using
                Return True
            Catch ex As JsonException
                [error] = ex.Message
                Return False
            End Try
        End Function

        Private Function ToU64(s As String) As ULong
            Dim v As ULong = 0
            If ULong.TryParse(Lower(s).Replace(",", ""), v) Then Return v
            Dim d As Double = 0
            If Double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, d) AndAlso d >= 0 AndAlso d <= ULong.MaxValue Then
                Return CULng(d)
            End If
            Return 0
        End Function

        Private Function TryFloat(o As Dictionary(Of String, String), key As String, ByRef result As Single) As Boolean
            Dim s As String = Nothing
            If Not o.TryGetValue(key, s) OrElse s.Length = 0 Then Return False
            Dim v As Double = 0
            If Not Double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, v) Then Return False
            If Double.IsNaN(v) OrElse Double.IsInfinity(v) OrElse Math.Abs(v) > 100000.0 Then Return False
            result = CSng(v)
            Return True
        End Function

        Private Sub ReadAction(o As Dictionary(Of String, String), word As String, ByRef a As BridgeAction, ByRef [error] As String)
            a = New BridgeAction()
            a.Act = ParseAct(word)
            If a.Act = Act.None Then
                [error] = "unknown action """ & Trunc(word, 40) & """"
                Return
            End If
            Dim v As String = Nothing
            If o.TryGetValue("target", v) Then a.Target = Lower(v)
            If o.TryGetValue("ref", v) Then a.Ref = CType(Math.Min(ToU64(v), UInteger.MaxValue), UInteger)
            If o.TryGetValue("quest", v) Then a.Quest = CType(Math.Min(ToU64(v), UInteger.MaxValue), UInteger)
            If o.TryGetValue("emote", v) Then a.Emote = Lower(v)
            If o.TryGetValue("spell", v) Then a.Spell = Trunc(v, 80)
            If o.TryGetValue("place", v) Then a.Place = Lower(Trunc(v, 80))
            If o.TryGetValue("order", v) Then a.Order = Trunc(v, 120)
            If o.TryGetValue("items", v) Then a.Items = Lower(Trunc(v, 120))
            If o.TryGetValue("dir", v) Then
                a.Dir = Lower(Trunc(v, 20))
            ElseIf word = "back_up" OrElse word = "step_back" Then
                a.Dir = "back"
            End If
            Dim yd As Single = 0
            If TryFloat(o, "yards", yd) Then a.Yards = Math.Max(1.0F, Math.Min(20.0F, yd))
            a.HasPoint = TryFloat(o, "x", a.X) AndAlso TryFloat(o, "y", a.Y)
            a.HasZ = a.HasPoint AndAlso TryFloat(o, "z", a.Z)

            Dim badWhy As String = ""
            Dim bad As Action(Of String) = Sub(why)
                                               badWhy = why
                                           End Sub

            Select Case a.Act
                Case Act.Follow, Act.Flee
                    If a.Target <> "" AndAlso a.Target <> "speaker" AndAlso a.Target <> "owner" Then
                        bad(ActName(a.Act) & ": ""target"" must be speaker or owner")
                    End If
                Case Act.Attack
                    If a.Ref = 0 AndAlso a.Target <> "" AndAlso a.Target <> "speaker_target" Then
                        bad("attack: give ""ref"" (a hostile from ""near"") or ""target"":""speaker_target""")
                    End If
                Case Act.GoTo
                    If a.Ref = 0 AndAlso Not a.HasPoint AndAlso a.Place = "" AndAlso a.Target <> "speaker" AndAlso a.Target <> "owner" Then
                        bad("go_to: give ""ref"", ""place"", ""x"" and ""y"", or ""target"":""speaker""")
                    End If
                Case Act.OrderAct
                    Dim norm As String = "", why As String = ""
                    If Not SafeOrder(a.Order, norm, why) Then
                        bad("order: " & why)
                    Else
                        a.Order = norm
                    End If
                Case Act.AcceptQuest, Act.DropQuest
                    If a.Quest = 0 Then bad(ActName(a.Act) & ": needs ""quest"" (the quest id)")
                Case Act.CastSpell
                    If SpellNameKey(a.Spell) = "" Then
                        bad("cast: needs ""spell"" (a name from ""spells"")")
                    ElseIf a.Target <> "" AndAlso a.Target <> "speaker" AndAlso a.Target <> "self" AndAlso
                           a.Target <> "owner" AndAlso a.Target <> "speaker_target" Then
                        bad("cast: ""target"" must be speaker, self, owner or speaker_target (or give ""ref"")")
                    End If
                Case Act.StepAct
                    Dim dir As String = a.Dir
                    a.Dir = ""
                    Select Case dir
                        Case "back", "backward", "backwards", "behind" : a.Dir = "back"
                        Case "forward", "forwards", "ahead", "front" : a.Dir = "forward"
                        Case "left" : a.Dir = "left"
                        Case "right" : a.Dir = "right"
                        Case "away", "out" : a.Dir = "away"
                        Case "closer", "close", "toward", "towards", "in", "me", "to me" : a.Dir = "closer"
                    End Select
                    If a.Dir = "" Then bad("step: ""dir"" must be back, forward, left, right, away or closer")
                Case Act.Emote
                    If EmoteId(a.Emote) = 0 Then bad("emote: unknown emote """ & Trunc(a.Emote, 20) & """")
            End Select
            If badWhy <> "" Then
                [error] = badWhy
                a.Act = Act.None
            End If
        End Sub

        Private Function Trunc(s As String, n As Integer) As String
            s = If(s, "")
            Return If(s.Length > n, s.Substring(0, n), s)
        End Function

        Public Function SpellNameKey(name As String) As String
            Dim sb As New StringBuilder()
            For Each c As Char In Lower(name)
                If Char.IsLetterOrDigit(c) OrElse AscW(c) >= 128 Then sb.Append(c)
            Next
            Return sb.ToString()
        End Function

        Public Function ParseReplyLine(line As String, ByRef out As BridgeReply, ByRef [error] As String) As Boolean
            out = New BridgeReply()
            Dim o As Dictionary(Of String, String) = Nothing
            If Not ParseFlatObject(line, o, [error]) Then Return False
            Dim v As String = Nothing
            If o.TryGetValue("ping", v) AndAlso v <> "0" AndAlso v <> "false" AndAlso v <> "null" Then
                out.Ping = True
                Return True
            End If
            If o.TryGetValue("reply_to", v) Then out.ReplyTo = ToU64(v)
            If o.TryGetValue("bot", v) Then out.Bot = v
            If o.TryGetValue("say", v) Then out.Say = v
            If o.TryGetValue("channel", v) Then out.Channel = Lower(v)
            If o.TryGetValue("to", v) Then out.Recipient = v
            If o.TryGetValue("do", v) Then ReadAction(o, Lower(v), out.Action, out.ActionError)
            If o.TryGetValue("delay_ms", v) Then out.DelayMs = CInt(Math.Min(ToU64(v), 10000UL))
            Dim hasDo As Boolean = out.Action.Act <> Act.None OrElse out.ActionError <> ""
            If out.Say = "" AndAlso Not hasDo Then
                [error] = "no ""say"" text and no ""do"""
                Return False
            End If
            If out.ReplyTo = 0 AndAlso out.Bot = "" Then
                [error] = "needs ""reply_to"" or ""bot"""
                Return False
            End If
            Dim channels As String() = {"", "say", "party", "raid", "whisper", "yell", "general", "trade"}
            If Array.IndexOf(channels, out.Channel) < 0 Then
                [error] = "unknown channel """ & out.Channel & """"
                Return False
            End If
            If out.Channel = "whisper" AndAlso out.ReplyTo = 0 AndAlso out.Recipient = "" Then
                [error] = "a whisper needs ""to"""
                Return False
            End If
            Return True
        End Function

        Public Function SafeOrder(raw As String, ByRef norm As String, ByRef why As String) As Boolean
            Dim sb As New StringBuilder()
            For Each c As Char In If(raw, "")
                If c = ControlChars.Tab OrElse c = ControlChars.Lf OrElse c = ControlChars.Cr Then
                    sb.Append(" "c)
                ElseIf AscW(c) < 32 OrElse c = "|"c Then
                    Continue For
                Else
                    sb.Append(Char.ToLowerInvariant(c))
                End If
            Next
            norm = sb.ToString()
            While norm.Contains("  ")
                norm = norm.Replace("  ", " ")
            End While
            norm = norm.Trim().TrimEnd("."c, "!"c, "?"c).TrimStart("."c, ";"c, "/"c)
            If norm = "" Then
                why = "empty"
                Return False
            End If

            Dim exact As String() = {
                "follow", "stay", "hold", "resume", "come", "disengage", "flee", "attack", "assist", "mount", "dismount",
                "sit", "stand", "release", "passive", "defensive", "aggressive", "accept", "accept all", "turn in", "turnin",
                "share", "quests", "quest list", "loot", "loot all", "sell grey", "sell junk", "repair", "equip upgrades",
                "upgrades", "use your best gear", "wear your best gear", "gear", "inventory", "stats", "who", "buff", "heal",
                "jump", "wave", "salute", "dance", "pull", "pull back", "pullback", "fall back", "fallback", "back",
                "rally here", "spread", "spread out", "spaced out", "stack", "tight", "close", "max dps", "save mana", "normal"
            }
            If Array.IndexOf(exact, norm) >= 0 Then Return True
            Dim prefixes As String() = {"use ", "drop quest ", "equip ", "craft ", "formation ", "spacing ", "distance ",
                                        "follow distance ", "tactics "}
            For Each p As String In prefixes
                If norm.StartsWith(p, StringComparison.Ordinal) AndAlso norm.Length > p.Length Then Return True
            Next
            why = """" & Trunc(norm, 40) & """ is not one of the orders a reply may give"
            Return False
        End Function

        ''' <summary>First line only, no '|' or control characters, word-boundary cut at max_bytes.</summary>
        Public Function CleanSayText(raw As String, maxBytes As Integer) As String
            Dim sb As New StringBuilder()
            For Each c As Char In If(raw, "")
                If c = ControlChars.Lf OrElse c = ControlChars.Cr Then Exit For
                If AscW(c) < 32 OrElse c = "|"c Then Continue For
                sb.Append(c)
            Next
            Dim text As String = sb.ToString().Trim()
            Dim utf8 As Encoding = New UTF8Encoding(False)
            If utf8.GetByteCount(text) <= maxBytes Then Return text
            Dim lastSpace As Integer = -1
            Dim bytes As Integer = 0
            Dim cut As Integer = 0
            For i As Integer = 0 To text.Length - 1
                Dim stepBytes As Integer = utf8.GetByteCount(text(i).ToString())
                If bytes + stepBytes > maxBytes Then Exit For
                bytes += stepBytes
                cut = i + 1
                If text(i) = " "c Then lastSpace = i
            Next
            If lastSpace > 0 Then cut = lastSpace
            Return text.Substring(0, cut).TrimEnd()
        End Function

    End Module

    ''' <summary>BotBridgeFormat.h: EventGate — per-bot/type cooldown and server-wide rate limit.</summary>
    Public NotInheritable Class EventGate

        Private NotInheritable Class LastState
            Public Property Ms As ULong
            Public Property Repeats As UInteger
        End Class

        Private ReadOnly _last As New Dictionary(Of String, LastState)()
        Private ReadOnly _second As New Queue(Of ULong)()
        Private _dropped As UInteger
        Private _totalRepeats As ULong

        Public Property PerBotTypeMs As UInteger = 300000
        Public Property PerSecond As UInteger = 30

        Public Function Allow(bot As ULong, type As String, nowMs As ULong, ByRef repeats As UInteger) As Boolean
            repeats = 0
            While _second.Count > 0 AndAlso nowMs - _second.Peek() >= 1000UL
                _second.Dequeue()
            End While
            If PerSecond > 0 AndAlso _second.Count >= PerSecond Then
                _dropped += 1UI
                Return False
            End If
            If bot <> 0 AndAlso PerBotTypeMs > 0 Then
                Dim key As String = bot.ToString(CultureInfo.InvariantCulture) & "/" & type
                Dim state As LastState = Nothing
                If _last.TryGetValue(key, state) AndAlso nowMs - state.Ms < PerBotTypeMs Then
                    state.Repeats += 1UI
                    _totalRepeats += 1UL
                    Return False
                End If
                If Not _last.TryGetValue(key, state) Then
                    state = New LastState()
                    _last(key) = state
                End If
                repeats = state.Repeats
                state.Ms = nowMs
                state.Repeats = 0
                If _last.Count > 20000 Then
                    Dim expired As New List(Of String)()
                    For Each kv As KeyValuePair(Of String, LastState) In _last
                        If nowMs - kv.Value.Ms >= PerBotTypeMs Then expired.Add(kv.Key)
                    Next
                    For Each k As String In expired
                        _last.Remove(k)
                    Next
                End If
            End If
            _second.Enqueue(nowMs)
            Return True
        End Function

        Public Function TakeDropped() As UInteger
            Dim d As UInteger = _dropped
            _dropped = 0
            Return d
        End Function

        Public ReadOnly Property TotalRepeats As ULong
            Get
                Return _totalRepeats
            End Get
        End Property

    End Class

    ''' <summary>BotBridgeFormat.h: RepeatCounter — hits of the same key in a time window.</summary>
    Public NotInheritable Class RepeatCounter

        Private ReadOnly _hits As New Dictionary(Of String, Queue(Of ULong))()

        Public Function Hit(key As String, nowMs As ULong, windowMs As ULong) As UInteger
            Dim q As Queue(Of ULong) = Nothing
            If Not _hits.TryGetValue(key, q) Then
                q = New Queue(Of ULong)()
                _hits(key) = q
            End If
            q.Enqueue(nowMs)
            While q.Count > 0 AndAlso nowMs - q.Peek() > windowMs
                q.Dequeue()
            End While
            Return CType(q.Count, UInteger)
        End Function

        Public Sub Reset(key As String)
            _hits.Remove(key)
        End Sub

        Public ReadOnly Property Count As Integer
            Get
                Return _hits.Count
            End Get
        End Property

    End Class

End Namespace
