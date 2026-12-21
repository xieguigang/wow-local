Imports System.Collections.Generic
Imports System.IO
Imports System.Text
Imports System.Text.Encodings.Web
Imports System.Text.Json
Imports System.Threading

Public Class BotNearQuest
    Public Property Id As Integer
    Public Property Name As String = ""
End Class

Public Class BotNearItem
    Public Property Ref As Integer
    Public Property Kind As String = ""
    Public Property Name As String = ""
    Public Property Level As Integer
    Public Property Dist As Double
    Public Property Count As Integer = 1
    Public Property Quests As New List(Of BotNearQuest)()
End Class

Public Class BotSpellItem
    Public Property Name As String = ""
    Public Property Kind As String = ""
End Class

''' <summary>
''' BotBridge 事件（events-*.jsonl 中的一行）。
''' 服务器协议见 src/modules/PlayerbotV2/BOT_BRIDGE.md 与 BotBridgeFormat.h。
''' </summary>
Public Class BotEvent

    Public ReadOnly Root As JsonElement
    Public Property Id As ULong
    Public Property EventType As String = ""
    Public Property Bot As String = ""
    Public Property From As String = ""
    Public Property Channel As String = ""
    Public Property Text As String = ""
    Public Property Prompt As String = ""
    Public Property Zone As String = ""
    Public Property Area As String = ""
    Public Property Doing As String = ""
    Public Property Weather As String = ""
    Public Property TimeOfDay As String = ""
    Public Property Locale As String = ""
    Public Property Scene As String = ""
    Public Property Talk As String = ""
    Public Property What As String = ""
    Public Property Detail As String = ""
    Public Property Example As String = ""
    Public Property Recipient As String = ""
    Public Property Keep As String = ""
    Public Property Level As Integer = 0
    Public Property Race As String = ""
    Public Property ClassName As String = ""
    Public Property Swearing As Boolean
    Public Property FromIsBot As Boolean
    Public Property FromIsOwner As Boolean
    Public Property ToIsOwner As Boolean
    Public Property Owned As Boolean
    Public Property WaitMs As Integer = 0
    Public Property Spell As String = ""
    Public Property Killer As String = ""
    Public Property MapId As Integer = 0
    Public Property HasPos As Boolean
    Public Property PosX As Double = 0
    Public Property PosY As Double = 0
    Public Property PosZ As Double = 0

    ' 动作上下文（Playerbot.Bridge.Actions.Enable = 1 时由服务端下发）
    Public Property CanPresent As Boolean
    Public Property Can As New List(Of String)()
    Public Property Near As New List(Of BotNearItem)()
    Public Property Spells As New List(Of BotSpellItem)()
    Public Property SpeakerTarget As String = ""
    Public Property SpeakerTargetKind As String = ""
    Public Property GroupOrder As Integer = 0
    Public Property Group As New List(Of String)()

    ' action_result 事件字段
    Public Property ActionAct As String = ""
    Public Property ActionOk As Boolean
    Public Property ActionWhy As String = ""
    Public Property ActionReplyTo As ULong = 0

    Private Sub New(root As JsonElement)
        Me.Root = root
        Id = GetULong("id")
        EventType = GetString("type")
        Bot = GetString("bot")
        From = GetString("from")
        Channel = GetString("channel")
        Text = GetString("text")
        Prompt = GetString("prompt")
        Zone = GetString("zone")
        Area = GetString("area")
        Doing = GetString("doing")
        Weather = GetString("weather")
        TimeOfDay = GetString("time_of_day")
        Locale = GetString("locale")
        Scene = GetString("scene")
        Talk = GetString("talk")
        What = GetString("what")
        Detail = GetString("detail")
        Example = GetString("example")
        Recipient = GetString("to")
        Keep = GetString("keep")
        Level = GetInt("level")
        Race = GetString("race")
        ClassName = GetString("class", GetString("cls"))
        Swearing = GetFlag("swearing")
        FromIsBot = GetFlag("from_is_bot")
        FromIsOwner = GetFlag("from_is_owner")
        ToIsOwner = GetFlag("to_is_owner")
        Owned = GetFlag("owned")
        WaitMs = GetInt("wait_ms")
        Spell = GetString("spell")
        Killer = GetString("killer")
        MapId = GetInt("map")
        Dim pv As JsonElement
        If root.TryGetProperty("pos", pv) AndAlso pv.ValueKind = JsonValueKind.Array AndAlso pv.GetArrayLength() >= 3 Then
            Dim x As Double, y As Double, z As Double
            If pv(0).ValueKind = JsonValueKind.Number AndAlso pv(0).TryGetDouble(x) AndAlso
               pv(1).ValueKind = JsonValueKind.Number AndAlso pv(1).TryGetDouble(y) AndAlso
               pv(2).ValueKind = JsonValueKind.Number AndAlso pv(2).TryGetDouble(z) Then
                PosX = x
                PosY = y
                PosZ = z
                HasPos = True
            End If
        End If
        ParseActionContext(root)
    End Sub

    Public Shared Function TryParse(line As String, ByRef result As BotEvent) As Boolean
        Try
            Using doc As JsonDocument = JsonDocument.Parse(line)
                result = New BotEvent(doc.RootElement.Clone())
                Return True
            End Using
        Catch
            result = Nothing
            Return False
        End Try
    End Function

    Public Function GetString(name As String, Optional def As String = "") As String
        Dim v As JsonElement
        If root.TryGetProperty(name, v) Then
            Select Case v.ValueKind
                Case JsonValueKind.String
                    Dim s As String = v.GetString()
                    Return If(s Is Nothing, def, s)
                Case JsonValueKind.Number, JsonValueKind.True, JsonValueKind.False
                    Return v.GetRawText()
            End Select
        End If
        Return def
    End Function

    Public Function GetRaw(name As String) As String
        Dim v As JsonElement
        If root.TryGetProperty(name, v) Then Return v.GetRawText()
        Return ""
    End Function

    Public Function GetULong(name As String) As ULong
        Dim v As JsonElement
        If root.TryGetProperty(name, v) Then
            Dim u As ULong
            If v.ValueKind = JsonValueKind.Number AndAlso v.TryGetUInt64(u) Then Return u
            If v.ValueKind = JsonValueKind.String Then
                Dim s As String = v.GetString()
                If ULong.TryParse(s, u) Then Return u
            End If
        End If
        Return 0UL
    End Function

    Public Function GetInt(name As String) As Integer
        Dim v As JsonElement
        If root.TryGetProperty(name, v) Then
            Dim i As Integer
            If v.ValueKind = JsonValueKind.Number AndAlso v.TryGetInt32(i) Then Return i
            If v.ValueKind = JsonValueKind.String Then
                Dim s As String = v.GetString()
                If Integer.TryParse(s, i) Then Return i
            End If
        End If
        Return 0
    End Function

    Public Function GetFlag(name As String) As Boolean
        Dim v As JsonElement
        If root.TryGetProperty(name, v) Then
            Select Case v.ValueKind
                Case JsonValueKind.True : Return True
                Case JsonValueKind.False : Return False
                Case JsonValueKind.Number
                    Dim l As Long
                    If v.TryGetInt64(l) Then Return l <> 0
                Case JsonValueKind.String
                    Dim s As String = If(v.GetString(), "").Trim().ToLowerInvariant()
                    Return s = "1" OrElse s = "true"
            End Select
        End If
        Return False
    End Function

    Private Sub ParseActionContext(root As JsonElement)
        Dim v As JsonElement

        If root.TryGetProperty("can", v) AndAlso v.ValueKind = JsonValueKind.Array Then
            CanPresent = True
            For Each item As JsonElement In v.EnumerateArray()
                If item.ValueKind = JsonValueKind.String Then
                    Dim s As String = If(item.GetString(), "").Trim().ToLowerInvariant()
                    If s <> "" AndAlso Not Can.Contains(s) Then Can.Add(s)
                End If
            Next
        End If

        If root.TryGetProperty("near", v) AndAlso v.ValueKind = JsonValueKind.Array Then
            For Each item As JsonElement In v.EnumerateArray()
                If item.ValueKind <> JsonValueKind.Object Then Continue For
                Dim n As New BotNearItem With {
                    .Ref = FieldInt(item, "ref"),
                    .Kind = FieldString(item, "kind").Trim().ToLowerInvariant(),
                    .Name = FieldString(item, "name"),
                    .Level = FieldInt(item, "level"),
                    .Dist = FieldDouble(item, "dist"),
                    .Count = Math.Max(1, FieldInt(item, "count"))
                }
                Dim qs As JsonElement
                If item.TryGetProperty("quests", qs) AndAlso qs.ValueKind = JsonValueKind.Array Then
                    For Each q As JsonElement In qs.EnumerateArray()
                        If q.ValueKind <> JsonValueKind.Object Then Continue For
                        n.Quests.Add(New BotNearQuest With {
                            .Id = FieldInt(q, "id"),
                            .Name = FieldString(q, "name")
                        })
                    Next
                End If
                Near.Add(n)
            Next
        End If

        If root.TryGetProperty("spells", v) AndAlso v.ValueKind = JsonValueKind.Array Then
            For Each item As JsonElement In v.EnumerateArray()
                If item.ValueKind <> JsonValueKind.Object Then Continue For
                Dim s As String = FieldString(item, "name")
                If s = "" Then Continue For
                Spells.Add(New BotSpellItem With {
                    .Name = s,
                    .Kind = FieldString(item, "kind").Trim().ToLowerInvariant()
                })
            Next
        End If

        SpeakerTarget = GetString("speaker_target")
        SpeakerTargetKind = GetString("speaker_target_kind").Trim().ToLowerInvariant()
        GroupOrder = GetInt("group_order")

        If root.TryGetProperty("group", v) AndAlso v.ValueKind = JsonValueKind.Array Then
            For Each item As JsonElement In v.EnumerateArray()
                If item.ValueKind = JsonValueKind.String Then
                    Dim s As String = If(item.GetString(), "").Trim()
                    If s <> "" Then Group.Add(s)
                End If
            Next
        End If

        ActionAct = GetString("act")
        ActionOk = GetFlag("ok")
        ActionWhy = GetString("why")
        ActionReplyTo = GetULong("reply_to")
    End Sub

    Private Shared Function FieldString(el As JsonElement, name As String, Optional def As String = "") As String
        Dim v As JsonElement
        If el.TryGetProperty(name, v) Then
            Select Case v.ValueKind
                Case JsonValueKind.String
                    Return If(v.GetString(), def)
                Case JsonValueKind.Number, JsonValueKind.True, JsonValueKind.False
                    Return v.GetRawText()
            End Select
        End If
        Return def
    End Function

    Private Shared Function FieldInt(el As JsonElement, name As String) As Integer
        Dim v As JsonElement
        If el.TryGetProperty(name, v) Then
            Dim i As Integer
            If v.ValueKind = JsonValueKind.Number AndAlso v.TryGetInt32(i) Then Return i
            If v.ValueKind = JsonValueKind.String AndAlso Integer.TryParse(v.GetString(), i) Then Return i
        End If
        Return 0
    End Function

    Private Shared Function FieldDouble(el As JsonElement, name As String) As Double
        Dim v As JsonElement
        If el.TryGetProperty(name, v) Then
            Dim d As Double
            If v.ValueKind = JsonValueKind.Number AndAlso v.TryGetDouble(d) Then Return d
            If v.ValueKind = JsonValueKind.String AndAlso Double.TryParse(v.GetString(), d) Then Return d
        End If
        Return 0
    End Function

End Class

''' <summary>
''' 跟随读取 BotBridge 目录中最新的 events-*.jsonl，只解析以换行结尾的完整行，
''' 支持按小时轮转与半行拼接（与仓库里的 bot_bridge_example.py 行为一致）。
''' </summary>
Public Class EventTail

    Private ReadOnly _folder As String
    Private _current As String
    Private _offset As Long
    Private _carry As New List(Of Byte)()
    Private _lastScan As DateTime = DateTime.MinValue
    Private _firstFile As Boolean = True

    Public Property LastFileName As String = Nothing

    Public Sub New(folder As String)
        _folder = folder
    End Sub

    Public Sub ForceScan()
        _lastScan = DateTime.MinValue
    End Sub

    Public Function Poll() As List(Of BotEvent)
        Dim result As New List(Of BotEvent)()
        If Not Directory.Exists(_folder) Then Return result

        If _current Is Nothing OrElse (DateTime.UtcNow - _lastScan).TotalSeconds >= 2.0 Then
            _lastScan = DateTime.UtcNow
            Dim newest As String = Nothing
            Dim newestTime As DateTime = DateTime.MinValue
            Try
                For Each f As String In Directory.EnumerateFiles(_folder, "events-*.jsonl")
                    Try
                        Dim t As DateTime = File.GetLastWriteTimeUtc(f)
                        If newest Is Nothing OrElse t > newestTime Then
                            newest = f
                            newestTime = t
                        End If
                    Catch
                    End Try
                Next
            Catch
            End Try
            If newest <> _current Then
                Dim wasFirst As Boolean = _firstFile
                _current = newest
                _offset = 0
                _carry.Clear()
                LastFileName = If(_current Is Nothing, Nothing, Path.GetFileName(_current))
                If _current IsNot Nothing Then
                    If wasFirst Then
                        ' 启动时跳过当前小时文件里已有的历史事件，避免重启后重放旧事件、重复调用 LLM 和重复回复
                        Try
                            _offset = New FileInfo(_current).Length
                        Catch
                            _offset = 0
                        End Try
                        _firstFile = False
                        Log.Info($"已切换到事件文件: {LastFileName}（跳过启动前已有内容 {_offset} 字节，只处理新事件）")
                    Else
                        Log.Info($"已切换到事件文件: {LastFileName}")
                    End If
                End If
            End If
        End If

        If _current Is Nothing Then Return result

        Dim chunk As Byte() = Nothing
        Dim read As Integer = 0
        Try
            Using fs As New FileStream(_current, FileMode.Open, FileAccess.Read, FileShare.ReadWrite Or FileShare.Delete)
                If fs.Length < _offset Then
                    _offset = 0
                    _carry.Clear()
                End If
                fs.Position = _offset
                Dim remaining As Integer = CInt(fs.Length - _offset)
                If remaining <= 0 Then Return result
                chunk = New Byte(remaining - 1) {}
                While read < remaining
                    Dim n As Integer = fs.Read(chunk, read, remaining - read)
                    If n <= 0 Then Exit While
                    read += n
                End While
                _offset += read
            End Using
        Catch ex As IOException
            Return result
        Catch ex As Exception
            Log.Info($"读取事件文件失败: {ex.Message}")
            Return result
        End Try

        If read <= 0 Then Return result
        If read < chunk.Length Then Array.Resize(chunk, read)
        _carry.AddRange(chunk)

        Dim start As Integer = 0
        For i As Integer = 0 To _carry.Count - 1
            If _carry(i) = 10 Then
                Dim len As Integer = i - start
                If len > 0 Then
                    Dim line As String = Encoding.UTF8.GetString(_carry.GetRange(start, len).ToArray()).TrimEnd(ChrW(13))
                    If line.Trim() <> "" Then
                        Dim ev As BotEvent = Nothing
                        If BotEvent.TryParse(line, ev) Then
                            result.Add(ev)
                        Else
                            Log.Info("忽略无法解析的事件行")
                        End If
                    End If
                End If
                start = i + 1
            End If
        Next
        If start > 0 Then _carry.RemoveRange(0, start)

        Return result
    End Function

End Class

''' <summary>
''' replies.jsonl 中的动作字段（与 BotBridgeFormat.h 的 Reply::action 对应）。
''' </summary>
Public Class BotReplyAction
    Public Property Action As String = ""
    Public Property Target As String = ""
    Public Property Ref As Integer? = Nothing
    Public Property Quest As Integer? = Nothing
    Public Property Emote As String = ""
    Public Property Spell As String = ""
    Public Property Place As String = ""
    Public Property Order As String = ""
    Public Property Items As String = ""
    Public Property Dir As String = ""
    Public Property Yards As Integer? = Nothing
    Public Property X As Double? = Nothing
    Public Property Y As Double? = Nothing
    Public Property Z As Double? = Nothing

    Public Function ToDictionary() As Dictionary(Of String, Object)
        Dim d As New Dictionary(Of String, Object)()
        If String.IsNullOrWhiteSpace(Action) Then Return d
        d("do") = Action.Trim().ToLowerInvariant()
        If Not String.IsNullOrEmpty(Target) Then d("target") = Target
        If Ref.HasValue Then d("ref") = Ref.Value
        If Quest.HasValue Then d("quest") = Quest.Value
        If Not String.IsNullOrEmpty(Emote) Then d("emote") = Emote
        If Not String.IsNullOrEmpty(Spell) Then d("spell") = Spell
        If Not String.IsNullOrEmpty(Place) Then d("place") = Place
        If Not String.IsNullOrEmpty(Order) Then d("order") = Order
        If Not String.IsNullOrEmpty(Items) Then d("items") = Items
        If Not String.IsNullOrEmpty(Dir) Then d("dir") = Dir
        If Yards.HasValue Then d("yards") = Yards.Value
        If X.HasValue Then d("x") = X.Value
        If Y.HasValue Then d("y") = Y.Value
        If Z.HasValue Then d("z") = Z.Value
        Return d
    End Function

    Public Function Describe() As String
        If String.IsNullOrWhiteSpace(Action) Then Return ""
        Dim parts As New List(Of String) From {Action.Trim().ToLowerInvariant()}
        If Not String.IsNullOrEmpty(Target) Then parts.Add("target=" & Target)
        If Ref.HasValue Then parts.Add("ref=" & Ref.Value)
        If Quest.HasValue Then parts.Add("quest=" & Quest.Value)
        If Not String.IsNullOrEmpty(Emote) Then parts.Add("emote=" & Emote)
        If Not String.IsNullOrEmpty(Spell) Then parts.Add("spell=" & Spell)
        If Not String.IsNullOrEmpty(Place) Then parts.Add("place=" & Place)
        If Not String.IsNullOrEmpty(Order) Then parts.Add("order=" & Order)
        If Not String.IsNullOrEmpty(Items) Then parts.Add("items=" & Items)
        If Not String.IsNullOrEmpty(Dir) Then parts.Add("dir=" & Dir)
        If Yards.HasValue Then parts.Add("yards=" & Yards.Value)
        If X.HasValue AndAlso Y.HasValue Then parts.Add($"x={X.Value},y={Y.Value}")
        If Z.HasValue Then parts.Add("z=" & Z.Value)
        Return String.Join(" ", parts.ToArray())
    End Function
End Class

Public Class BotReply
    Public Property ReplyTo As ULong = 0
    Public Property Bot As String = ""
    Public Property Say As String = ""
    Public Property Channel As String = ""
    Public Property DelayMs As Integer = -1
    Public Property Action As BotReplyAction = Nothing

    Public ReadOnly Property HasAction As Boolean
        Get
            Return Action IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(Action.Action)
        End Get
    End Property
End Class

''' <summary>
''' 向 BotBridge/replies.jsonl 追加回复行与心跳（touch）。
''' 每次 open-append-close，UTF-8 无 BOM，以 \n 结尾，中文不转义。
''' </summary>
Public Class ReplyFile

    Private ReadOnly _folder As String
    Private ReadOnly _lock As New Object()
    Private ReadOnly _utf8 As New UTF8Encoding(False)
    Private Shared ReadOnly _jsonOptions As New JsonSerializerOptions With {
        .Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    }

    Public Sub New(folder As String)
        _folder = folder
    End Sub

    Public Function RepliesPath() As String
        Return Path.Combine(_folder, "replies.jsonl")
    End Function

    Private Sub EnsureFolder()
        If Not Directory.Exists(_folder) Then Directory.CreateDirectory(_folder)
    End Sub

    Public Sub Ping()
        SyncLock _lock
            Try
                EnsureFolder()
                Dim p As String = RepliesPath()
                If Not File.Exists(p) Then
                    Using fs As New FileStream(p, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite)
                    End Using
                Else
                    File.SetLastWriteTimeUtc(p, DateTime.UtcNow)
                End If
            Catch ex As Exception
                Log.Info($"更新心跳失败: {ex.Message}")
            End Try
        End SyncLock
    End Sub

    Public Sub WriteReply(replyTo As ULong, say As String, Optional channel As String = Nothing, Optional delayMs As Integer = -1)
        WriteReply(New BotReply With {
            .ReplyTo = replyTo,
            .Say = say,
            .Channel = If(channel, ""),
            .DelayMs = delayMs
        })
    End Sub

    ''' <summary>
    ''' 写一条带可选动作的回复：允许 say + do、do only（say 为空）和纯 say。
    ''' 一个事件最终只写一行，动作字段紧跟在普通回复字段之后。
    ''' </summary>
    Public Sub WriteReply(reply As BotReply)
        If reply Is Nothing Then Return

        Dim say As String = If(reply.Say, "")
        If say <> "" Then say = say.Replace("|", " ").Replace("｜", " ").Trim()
        Dim hasAction As Boolean = reply.HasAction
        If say = "" AndAlso Not hasAction Then Return

        Dim d As New Dictionary(Of String, Object)()
        If reply.ReplyTo > 0 Then d("reply_to") = reply.ReplyTo
        If Not String.IsNullOrWhiteSpace(reply.Bot) Then d("bot") = reply.Bot.Trim()
        If say <> "" Then d("say") = say
        If Not String.IsNullOrEmpty(reply.Channel) Then d("channel") = reply.Channel
        If reply.DelayMs >= 0 Then d("delay_ms") = Math.Min(10000, reply.DelayMs)
        If hasAction Then
            For Each kv As KeyValuePair(Of String, Object) In reply.Action.ToDictionary()
                d(kv.Key) = kv.Value
            Next
        End If
        AppendLine(d)
    End Sub

    ''' <summary>
    ''' 写入一条不依赖事件 reply_to 的机器人主动发言：
    ''' 服务端只要求 bot 为在线机器人名，channel 支持 say/yell/party/raid（general/trade 不允许主动发言）。
    ''' </summary>
    Public Sub WriteBotLine(botName As String, say As String, channel As String, Optional delayMs As Integer = 0)
        If String.IsNullOrWhiteSpace(botName) OrElse String.IsNullOrWhiteSpace(say) Then Return
        say = say.Replace("|", " ").Replace("｜", " ").Trim()
        If say = "" Then Return
        Dim d As New Dictionary(Of String, Object) From {
            {"bot", botName.Trim()},
            {"say", say}
        }
        If Not String.IsNullOrEmpty(channel) Then d("channel") = channel
        If delayMs >= 0 Then d("delay_ms") = Math.Min(10000, delayMs)
        AppendLine(d)
    End Sub

    Private Sub AppendLine(d As Dictionary(Of String, Object))
        Dim line As String = JsonSerializer.Serialize(Of Dictionary(Of String, Object))(d, _jsonOptions) & vbLf
        Dim bytes As Byte() = _utf8.GetBytes(line)
        SyncLock _lock
            Try
                EnsureFolder()
                Using fs As New FileStream(RepliesPath(), FileMode.Append, FileAccess.Write, FileShare.ReadWrite)
                    fs.Write(bytes, 0, bytes.Length)
                    fs.Flush()
                End Using
            Catch ex As Exception
                Log.Info($"写入 replies.jsonl 失败: {ex.Message}")
            End Try
        End SyncLock
    End Sub

End Class
