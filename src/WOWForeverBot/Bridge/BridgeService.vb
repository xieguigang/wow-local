Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Text
Imports System.Text.Encodings.Web
Imports System.Text.Json
Imports System.Threading
Imports WOWForeverBot.Core
Imports WOWForeverBot.Database

Namespace WOWForeverBot.Bridge

    ''' <summary>
    ''' Server-side half of BotBridge: writes the hourly events-*.jsonl files,
    ''' tails replies.jsonl and updates status.json / running.flag.
    ''' </summary>
    Public NotInheritable Class BridgeService

        Public NotInheritable Class SpokenLine
            Public Property BotGuid As ULong
            Public Property Bot As String = ""
            Public Property Text As String = ""
            Public Property Channel As String = ""
            Public Property Recipient As String = ""
            Public Property ReplyTo As ULong
            Public Property Action As BridgeAction = New BridgeAction()
            Public Property ActionError As String = ""
        End Class

        Private ReadOnly _cfg As AppConfig
        Private ReadOnly _registry As BotRegistry
        Private ReadOnly _gate As New EventGate()
        Private ReadOnly _repeats As New RepeatCounter()
        Private ReadOnly _spoken As New Queue(Of SpokenLine)()
        Private ReadOnly _sync As New Object()
        Private ReadOnly _utf8 As New UTF8Encoding(False)
        Private ReadOnly _jsonOptions As New JsonSerializerOptions() With {.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping}
        Private _folder As String
        Private _currentEventFile As String = Nothing
        Private _replyOffset As Long
        Private _replyCarry As String = ""
        Private _lastEventId As ULong
        Private _startedAt As DateTime = DateTime.UtcNow
        Private _lastClientWrite As DateTime = DateTime.MinValue
        Private _lastStatusWrite As DateTime = DateTime.MinValue
        Private _eventCount As Integer

        Public Property LastError As String = ""

        Public Sub New(cfg As AppConfig, registry As BotRegistry)
            _cfg = cfg
            _registry = registry
            _gate.PerBotTypeMs = CType(Math.Max(1, cfg.EventCooldownSec) * 1000, UInteger)
            _gate.PerSecond = cfg.MaxEventsPerSec
        End Sub

        Public ReadOnly Property ClientAlive As Boolean
            Get
                Return (DateTime.UtcNow - _lastClientWrite).TotalSeconds <= _cfg.ClientTimeoutSec
            End Get
        End Property

        Public ReadOnly Property LastEventId As ULong
            Get
                Return _lastEventId
            End Get
        End Property

        Public Sub Start()
            _folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, _cfg.BridgeFolder))
            Directory.CreateDirectory(_folder)
            Dim replies As String = Path.Combine(_folder, "replies.jsonl")
            If File.Exists(replies) Then _replyOffset = New FileInfo(replies).Length
            File.WriteAllText(Path.Combine(_folder, "running.flag"), DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture))
            _startedAt = DateTime.UtcNow
        End Sub

        Public Sub [Stop](Optional detail As String = "clean shutdown")
            Dim fields As New Dictionary(Of String, Object)()
            fields("detail") = detail
            Publish("stop", Nothing, fields)
            Dim flag As String = Path.Combine(_folder, "running.flag")
            If File.Exists(flag) Then File.Delete(flag)
            WriteStatus()
        End Sub

        Private Function NextId() As ULong
            Dim now As ULong = CULng(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            Dim current As ULong = Interlocked.Read(_lastEventId)
            Do
                Dim candidateId As ULong = Math.Max(now, current + 1UL)
                Dim observed As ULong = Interlocked.CompareExchange(_lastEventId, candidateId, current)
                If observed = current Then Return candidateId
                current = observed
            Loop
        End Function

        ''' <summary>
        ''' Applies EventGate (with repeats) and appends one JSON line. `bot`
        ''' may be Nothing for server events (start / stop / dropped).
        ''' </summary>
        Public Function Publish(type As String, bot As BotRecord, fields As Dictionary(Of String, Object)) As Boolean
            If Not _cfg.BridgeEnable Then Return False
            Dim guid As ULong = If(bot Is Nothing, 0UL, bot.Guid)
            Dim now As ULong = CULng(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            Dim repeats As UInteger = 0
            SyncLock _sync
                If Not _gate.Allow(guid, type, now, repeats) Then
                    Dim dropped As UInteger = _gate.TakeDropped()
                    If dropped > 0 Then
                        Dim d As New Dictionary(Of String, Object)() From {{"count", dropped}}
                        WriteEventLine("dropped", Nothing, d, 0, now)
                    End If
                    Return False
                End If
                Dim doc As New Dictionary(Of String, Object)(fields, StringComparer.Ordinal)
                If repeats > 0 Then doc("repeats") = repeats
                WriteEventLine(type, bot, doc, repeats, now)
                _eventCount += 1
                Return True
            End SyncLock
        End Function

        Private Sub WriteEventLine(type As String, bot As BotRecord, fields As Dictionary(Of String, Object),
                                   repeats As UInteger, now As ULong)
            Dim id As ULong = NextId()
            Dim d As New Dictionary(Of String, Object)(StringComparer.Ordinal) From {
                {"id", id},
                {"t", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)},
                {"type", type},
                {"bot", If(bot Is Nothing, "", bot.Name)},
                {"guid", If(bot Is Nothing, 0UL, bot.Guid)}
            }
            If bot IsNot Nothing Then
                d("class") = bot.ClassName
                d("race") = bot.RaceName
                d("level") = CType(bot.Level, UInteger)
                If bot.Zone <> 0 Then d("zone") = bot.Zone.ToString(CultureInfo.InvariantCulture)
                d("map") = CType(bot.Map, UInteger)
                d("pos") = New Single() {bot.X, bot.Y, bot.Z}
            End If
            For Each kv As KeyValuePair(Of String, Object) In fields
                d(kv.Key) = kv.Value
            Next
            Dim line As String = JsonSerializer.Serialize(d, _jsonOptions)
            AppendEvent(line)
        End Sub

        Private Sub AppendEvent(line As String)
            Dim filePath As String = CurrentEventPath()
            Dim info As New FileInfo(filePath)
            If info.Exists AndAlso info.Length > CLng(_cfg.RotateMB) * 1024L * 1024L Then
                Dim baseName As String = "events-" & DateTime.UtcNow.ToString("yyyyMMdd-HH00", CultureInfo.InvariantCulture)
                Dim suffix As Integer = 1
                Dim candidate As String = Path.Combine(_folder, baseName & "-" & suffix.ToString(CultureInfo.InvariantCulture) & ".jsonl")
                While File.Exists(candidate)
                    suffix += 1
                    candidate = Path.Combine(_folder, baseName & "-" & suffix.ToString(CultureInfo.InvariantCulture) & ".jsonl")
                End While
                _currentEventFile = candidate
                filePath = CurrentEventPath()
            End If
            Using fs As New FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)
                Dim bytes As Byte() = _utf8.GetBytes(line & vbLf)
                fs.Write(bytes, 0, bytes.Length)
            End Using
        End Sub

        Private Function CurrentEventPath() As String
            If _currentEventFile Is Nothing Then
                _currentEventFile = Path.Combine(_folder,
                    "events-" & DateTime.UtcNow.ToString("yyyyMMdd-HH00", CultureInfo.InvariantCulture) & ".jsonl")
            End If
            Return _currentEventFile
        End Function

        Public Sub Pump()
            If Not _cfg.BridgeEnable Then Return
            If (DateTime.UtcNow - _lastStatusWrite).TotalSeconds >= 10 Then WriteStatus()
            Dim filePath As String = Path.Combine(_folder, "replies.jsonl")
            If Not File.Exists(filePath) Then Return
            Dim data As Byte() = Nothing
            Try
                Using fs As New FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite Or FileShare.Delete)
                    If fs.Length < _replyOffset Then
                        _replyOffset = 0
                        _replyCarry = ""
                    End If
                    If fs.Length <= _replyOffset Then Return
                    fs.Position = _replyOffset
                    Dim count As Integer = CInt(fs.Length - _replyOffset)
                    data = New Byte(count - 1) {}
                    Dim read As Integer = 0
                    While read < count
                        Dim n As Integer = fs.Read(data, read, count - read)
                        If n <= 0 Then Exit While
                        read += n
                    End While
                    _replyOffset += read
                    If read < count Then Array.Resize(data, read)
                End Using
            Catch ex As IOException
                LastError = ex.Message
                Return
            End Try
            If data.Length = 0 Then Return
            _lastClientWrite = DateTime.UtcNow

            Dim chunk As String = _utf8.GetString(data)
            Dim combined As String = _replyCarry & chunk
            Dim start As Integer = 0
            For i As Integer = 0 To combined.Length - 1
                If combined(i) <> ControlChars.Lf Then Continue For
                Dim line As String = combined.Substring(start, i - start).TrimEnd(ControlChars.Cr)
                start = i + 1
                If line.Length > 0 Then HandleReply(line)
            Next
            _replyCarry = combined.Substring(start)
            If _replyCarry.Length > 65536 Then _replyCarry = ""
        End Sub

        Private Sub HandleReply(line As String)
            Dim reply As BridgeReply = Nothing
            Dim why As String = ""
            If Not BridgeProtocol.ParseReplyLine(line, reply, why) Then
                LastError = why
                Return
            End If
            If reply.Ping Then Return

            Dim bot As BotRecord = Nothing
            If reply.ReplyTo <> 0 Then
                bot = FindBotByGuid(reply.ReplyTo)
                If bot Is Nothing AndAlso reply.Bot <> "" Then bot = FindBotByName(reply.Bot)
            ElseIf reply.Bot <> "" Then
                bot = FindBotByName(reply.Bot)
            End If
            If bot Is Nothing Then
                LastError = "reply names no registered bot"
                Return
            End If

            Dim text As String = BridgeProtocol.CleanSayText(reply.Say, _cfg.MaxLineBytes)
            SyncLock _sync
                _spoken.Enqueue(New SpokenLine() With {
                    .BotGuid = bot.Guid, .Bot = bot.Name, .Text = text,
                    .Channel = If(reply.Channel, "say"), .Recipient = reply.Recipient, .ReplyTo = reply.ReplyTo,
                    .Action = reply.Action, .ActionError = reply.ActionError
                })
            End SyncLock
        End Sub

        Private Function FindBotByName(name As String) As BotRecord
            For Each e As BotRegistry.Entry In _registry.All()
                If String.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase) Then
                    Return New BotRecord() With {.Guid = e.Id, .Name = e.Name, .Level = 1}
                End If
            Next
            Return Nothing
        End Function

        Private Function FindBotByGuid(id As ULong) As BotRecord
            Dim e As BotRegistry.Entry = _registry.Find(id)
            Return If(e Is Nothing, Nothing, New BotRecord() With {.Guid = e.Id, .Name = e.Name})
        End Function

        Public Function DrainSpoken() As SpokenLine()
            SyncLock _sync
                Dim result As SpokenLine() = _spoken.ToArray()
                _spoken.Clear()
                Return result
            End SyncLock
        End Function

        Private Sub WriteStatus()
            _lastStatusWrite = DateTime.UtcNow
            Dim d As New Dictionary(Of String, Object)() From {
                {"t", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)},
                {"uptime_s", CType((DateTime.UtcNow - _startedAt).TotalSeconds, Long)},
                {"bots", _registry.Count},
                {"last_event_id", _lastEventId},
                {"events", _eventCount},
                {"client_running", ClientAlive},
                {"skipped_repeats", _gate.TotalRepeats}
            }
            Dim filePath As String = Path.Combine(_folder, "status.json")
            File.WriteAllText(filePath, JsonSerializer.Serialize(d, _jsonOptions), _utf8)
        End Sub

    End Class

End Namespace
