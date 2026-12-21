Imports System.IO
Imports System.Text

''' <summary>
''' LLMBot 运行配置（简单 ini：桥接目录、llm.ini 路径、并发数、日志等）。
''' 只读取 key=value 行，忽略 [section] 与注释，方便手工编辑。
''' </summary>
Public Class AppConfig

    Public Property BridgeFolder As String = "Z:\BotBridge"
    Public Property LlmIni As String = "C:\Users\Administrator\AppData\Local\AthenaDesktop\llm.ini"
    Public Property Workers As Integer = 4
    Public Property MaxLineBytes As Integer = 150
    Public Property TypingDelay As Boolean = True
    Public Property ChatEnabled As Boolean = True
    Public Property TalkEnabled As Boolean = True
    Public Property MomentsEnabled As Boolean = True
    Public Property RaidLineEnabled As Boolean = False
    Public Property MaxAgeSec As Integer = 45
    Public Property RequestTimeoutSec As Integer = 30
    Public Property TalkTimeoutSec As Integer = 18
    Public Property PollMs As Integer = 200
    Public Property MinReplyIntervalMs As Integer = 2000
    Public Property PlayerFaction As String = ""
    Public Property DiscussionEnabled As Boolean = True
    Public Property DiscussionIntervalMs As Integer = 2000
    Public Property ActionsEnabled As Boolean = False
    Public Property ActionMaxAgeSec As Integer = 25
    Public Property ActionToolMaxRounds As Integer = 4
    Public Property LogFile As String = "llmbot.log"

    Public Shared Function Load(configPath As String) As AppConfig
        Dim c As New AppConfig()
        Dim rawLog As String = Nothing

        If File.Exists(configPath) Then
            For Each raw As String In File.ReadAllLines(configPath, Encoding.UTF8)
                Dim line As String = raw.Trim()
                If line = "" OrElse line.StartsWith("#"c) OrElse line.StartsWith(";"c) OrElse line.StartsWith("["c) Then Continue For
                Dim i As Integer = line.IndexOf("="c)
                If i <= 0 Then Continue For
                Dim k As String = line.Substring(0, i).Trim().ToLowerInvariant()
                Dim v As String = line.Substring(i + 1).Trim().Trim(""""c)
                Select Case k
                    Case "bridgefolder" : c.BridgeFolder = Environment.ExpandEnvironmentVariables(v)
                    Case "llmini" : c.LlmIni = Environment.ExpandEnvironmentVariables(v)
                    Case "workers" : c.Workers = Math.Max(1, CInt(Val(v)))
                    Case "maxlinebytes" : c.MaxLineBytes = Math.Max(40, CInt(Val(v)))
                    Case "typingdelay" : c.TypingDelay = ParseBool(v)
                    Case "chatenabled" : c.ChatEnabled = ParseBool(v)
                    Case "talkenabled" : c.TalkEnabled = ParseBool(v)
                    Case "momentsenabled" : c.MomentsEnabled = ParseBool(v)
                    Case "raidlineenabled" : c.RaidLineEnabled = ParseBool(v)
                    Case "maxagesec" : c.MaxAgeSec = Math.Max(5, CInt(Val(v)))
                    Case "requesttimeoutsec" : c.RequestTimeoutSec = Math.Max(5, CInt(Val(v)))
                    Case "talktimeoutsec" : c.TalkTimeoutSec = Math.Max(5, CInt(Val(v)))
                    Case "pollms" : c.PollMs = Math.Max(50, CInt(Val(v)))
                    Case "minreplyintervalms" : c.MinReplyIntervalMs = Math.Max(0, Math.Min(60000, CInt(Val(v))))
                    Case "playerfaction" : c.PlayerFaction = v.Trim().ToLowerInvariant()
                    Case "discussionenabled" : c.DiscussionEnabled = ParseBool(v)
                    Case "discussionintervalms" : c.DiscussionIntervalMs = Math.Max(250, Math.Min(60000, CInt(Val(v))))
                    Case "actionsenabled" : c.ActionsEnabled = ParseBool(v)
                    Case "actionmaxagesec" : c.ActionMaxAgeSec = Math.Max(5, Math.Min(60, CInt(Val(v))))
                    Case "actiontoolmaxrounds" : c.ActionToolMaxRounds = Math.Max(4, Math.Min(12, CInt(Val(v))))
                    Case "logfile" : rawLog = Environment.ExpandEnvironmentVariables(v)
                End Select
            Next
        End If

        If String.IsNullOrWhiteSpace(rawLog) Then rawLog = c.LogFile
        If Not Path.IsPathRooted(rawLog) Then rawLog = Path.Combine(AppContext.BaseDirectory, rawLog)
        c.LogFile = rawLog

        Return c
    End Function

    Private Shared Function ParseBool(v As String) As Boolean
        Select Case v.Trim().ToLowerInvariant()
            Case "1", "true", "yes", "on" : Return True
            Case Else : Return False
        End Select
    End Function

End Class

''' <summary>
''' 极简控制台 + 文件日志，线程安全；不记录 API key。
''' </summary>
Public Module Log

    Private ReadOnly _lock As New Object()
    Private ReadOnly _utf8 As New UTF8Encoding(False)

    Public Property FilePath As String = ""
    Public Property ConsoleWriter As IO.TextWriter = Console.Out

    Public Sub Info(msg As String)
        Dim line As String = $"[{DateTime.Now:HH:mm:ss}] {msg}"
        SyncLock _lock
            Try
                ConsoleWriter.WriteLine(line)
            Catch
            End Try
            If Not String.IsNullOrWhiteSpace(FilePath) Then
                Try
                    Dim dir As String = Path.GetDirectoryName(FilePath)
                    If Not String.IsNullOrEmpty(dir) AndAlso Not Directory.Exists(dir) Then Directory.CreateDirectory(dir)
                    File.AppendAllText(FilePath, line & Environment.NewLine, _utf8)
                Catch
                End Try
            End If
        End SyncLock
    End Sub

End Module
