Imports System.Collections.Generic
Imports System.IO
Imports System.Text
Imports System.Text.Encodings.Web
Imports System.Text.Json
Imports System.Threading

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
        If String.IsNullOrWhiteSpace(say) Then Return
        say = say.Replace("|", " ").Replace("｜", " ").Trim()
        If say = "" Then Return
        Dim d As New Dictionary(Of String, Object) From {
            {"reply_to", replyTo},
            {"say", say}
        }
        If Not String.IsNullOrEmpty(channel) Then d("channel") = channel
        If delayMs >= 0 Then d("delay_ms") = Math.Min(10000, delayMs)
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
