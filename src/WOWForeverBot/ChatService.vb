Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.IO
Imports System.Text
Imports System.Threading
Imports System.Threading.Tasks

''' <summary>
''' 处理 BotBridge 事件：chat_in / moment / talk / action_result。
''' chat_in 在服务端下发 can 时使用 LLMClient 动作工具并写回单个 do；其它聊天事件保持纯文本。
''' </summary>
Public Class ChatService

    Private ReadOnly _cfg As AppConfig
    Private ReadOnly _replies As ReplyFile
    Private ReadOnly _invoker As ILlmInvoker
    Private ReadOnly _semaphore As SemaphoreSlim
    Private _pendingChat As Integer = 0
    Private _pendingTalk As Integer = 0

    Private ReadOnly _historyLock As New Object()
    Private ReadOnly _history As New Dictionary(Of String, Queue(Of String))()

    ' 最近一次真人玩家 chat_in 所在的区域，用于过滤其他区域的综合/交易频道 talk 事件
    Private _lastPlayerZone As String = ""

    ' 事件讨论循环状态：事件文件更新后，每 DiscussionIntervalMs 基于最新事件持续生成一条台词，直到下一次事件更新
    Private ReadOnly _discussionLock As New Object()
    Private _discussionTopic As BotEvent = Nothing
    Private _discussionTopicEventId As ULong = 0
    Private _discussionBot As String = ""
    Private _discussionChannel As String = "say"
    Private ReadOnly _discussionHistory As New List(Of String)()
    Private _discussionNextMs As Long = 0
    Private _discussionRunning As Boolean = False
    Private _discussionSeq As Long = 0
    Private _preferredSpeaker As String = ""
    Private _preferredChannel As String = "say"
    Private _lastLocale As String = "zhCN"
    Private _lastDiscussionSpeaker As String = ""

    ' 附近机器人候选池：从事件（以及启动时读取当前事件文件历史）收集，讨论循环随机挑选发言者
    Private Class BotCandidate
        Public Property Name As String = ""
        Public Property Race As String = ""
        Public Property Zone As String = ""
        Public Property MapId As Integer = 0
        Public Property HasPos As Boolean
        Public Property X As Double
        Public Property Y As Double
        Public Property Z As Double
        Public Property LastSeenMs As Long
        Public Property GroupChannel As String = ""
    End Class

    Private Class SpeakerPick
        Public Property Bot As String = ""
        Public Property Channel As String = "say"
    End Class

    Private ReadOnly _poolLock As New Object()
    Private ReadOnly _bots As New Dictionary(Of String, BotCandidate)(StringComparer.OrdinalIgnoreCase)
    Private ReadOnly _rng As New Random()
    Private _playerHasPos As Boolean = False
    Private _playerMapId As Integer = 0
    Private _playerX As Double
    Private _playerY As Double
    Private _playerZ As Double

    ' 每个 bot 的发言节流：同一 bot 两次响应至少间隔 MinReplyIntervalMs（默认 3000ms）
    Private ReadOnly _speakLock As New Object()
    Private ReadOnly _lastSpeakMs As New Dictionary(Of String, Long)(StringComparer.OrdinalIgnoreCase)

    Public Sub New(cfg As AppConfig, replies As ReplyFile, invoker As ILlmInvoker)
        _cfg = cfg
        _replies = replies
        _invoker = invoker
        _semaphore = New SemaphoreSlim(Math.Max(1, cfg.Workers), Math.Max(1, cfg.Workers))
    End Sub

    Public Sub Shutdown()
        ' 等待正在进行的请求结束（最多 15 秒）
        Dim deadline As DateTime = DateTime.UtcNow.AddSeconds(15)
        While (Volatile.Read(_pendingChat) + Volatile.Read(_pendingTalk)) > 0 OrElse DiscussionRunning()
            If DateTime.UtcNow >= deadline Then Exit While
            Thread.Sleep(100)
        End While
    End Sub

    Private Function DiscussionRunning() As Boolean
        SyncLock _discussionLock
            Return _discussionRunning
        End SyncLock
    End Function

    Public Sub Handle(ev As BotEvent)
        If ev Is Nothing Then Return
        ObserveEvent(ev)
        If ev.EventType = "start" OrElse ev.EventType = "stop" Then StopDiscussion()
        Select Case ev.EventType
            Case "chat_in"
                If Not ev.FromIsBot AndAlso Not String.IsNullOrEmpty(ev.Zone) Then _lastPlayerZone = ev.Zone
                If Not _cfg.ChatEnabled OrElse _invoker Is Nothing Then Return
                StartChat(ev, isMoment:=False)
                UpdateDiscussionTopic(ev)
            Case "moment"
                If Not _cfg.MomentsEnabled OrElse _invoker Is Nothing Then Return
                StartChat(ev, isMoment:=True)
                UpdateDiscussionTopic(ev)
            Case "talk"
                If Not _cfg.TalkEnabled OrElse _invoker Is Nothing Then Return
                If IsForeignFaction(ev.Race, _cfg.PlayerFaction) Then
                    Log.Info($"跳过 talk(id={ev.Id}, bot={ev.Bot}, race={ev.Race})：敌对阵营，玩家看不到")
                    Return
                End If
                Dim tch As String = If(ev.Channel, "").Trim().ToLowerInvariant()
                If (tch = "general" OrElse tch = "trade") AndAlso _lastPlayerZone <> "" AndAlso ev.Zone <> "" AndAlso Not String.Equals(ev.Zone, _lastPlayerZone, StringComparison.Ordinal) Then
                    Log.Info($"跳过 talk(id={ev.Id}, bot={ev.Bot}, channel={tch}, zone={ev.Zone})：与玩家所在区域({_lastPlayerZone})不同，频道看不到")
                    Return
                End If
                StartTalk(ev)
                UpdateDiscussionTopic(ev)
            Case "raid_line"
                If _cfg.RaidLineEnabled AndAlso _invoker IsNot Nothing Then StartRaidLine(ev)
            Case "action_result"
                Log.Info($"动作结果: bot={ev.Bot}, reply_to={ev.ActionReplyTo}, act={ev.ActionAct}, ok={ev.ActionOk}, why={ev.ActionWhy}, detail={ev.Detail}")
            Case "start"
                Log.Info($"服务器启动事件: unclean_stop={ev.GetFlag("unclean_stop")}, last_crash={ev.GetString("last_crash")}")
            Case "stuck", "quest_fail", "death_loop", "dropped"
                Log.Info($"事件 {ev.EventType}: bot={ev.Bot} detail={ev.Detail}")
                If ev.EventType <> "dropped" Then UpdateDiscussionTopic(ev)
            Case "spell_fail"
                Log.Info($"事件 {ev.EventType}: bot={ev.Bot} detail={ev.Detail}")
        End Select
    End Sub

    Private Sub StartChat(ev As BotEvent, isMoment As Boolean)
        Dim pending As Integer = Volatile.Read(_pendingChat)
        If pending >= _cfg.Workers * 3 Then
            Log.Info($"跳过 {(If(isMoment, "moment", "chat_in"))}(id={ev.Id}, bot={ev.Bot})：等待队列已满")
            Return
        End If
        Interlocked.Increment(_pendingChat)
        Dim ignored As Task = ProcessChatAsync(ev, isMoment)
    End Sub

    Private Sub StartTalk(ev As BotEvent)
        ' 只在实际并发已满时跳过 talk；玩家聊天优先但不完全饿死综合频道/闲聊
        Dim chatPending As Integer = Volatile.Read(_pendingChat)
        Dim total As Integer = chatPending + Volatile.Read(_pendingTalk)
        Dim maxPending As Integer = Math.Max(2, _cfg.Workers * 2)
        If chatPending >= Math.Max(1, _cfg.Workers) OrElse total >= maxPending Then
            Log.Info($"跳过 talk(id={ev.Id}, bot={ev.Bot})：并发已满(chat={chatPending}, total={total}, workers={_cfg.Workers})")
            Return
        End If
        Interlocked.Increment(_pendingTalk)
        Dim ignored As Task = ProcessTalkAsync(ev)
    End Sub

    Private Sub StartRaidLine(ev As BotEvent)
        ' DeepSeek 延迟通常高于 raid_line 的 wait_ms 截止时间，默认关闭
        Log.Info($"忽略 raid_line(id={ev.Id}, bot={ev.Bot})")
    End Sub

    Private Async Function ProcessChatAsync(ev As BotEvent, isMoment As Boolean) As Task
        Dim acquired As Boolean = False
        Dim started As Stopwatch = Stopwatch.StartNew()
        Try
            Await _semaphore.WaitAsync()
            acquired = True

            Dim bot As String = ev.Bot
            Dim speaker As String = If(isMoment, ev.Recipient, ev.From)
            Dim channel As String = If(String.IsNullOrEmpty(ev.Channel), "say", ev.Channel)
            Dim histKey As String = $"{bot}|{channel}|{speaker}"

            If Not ReserveSpeak(bot) Then
                Log.Info($"跳过 {(If(isMoment, "moment", "chat_in"))}(id={ev.Id}, bot={bot})：{_cfg.MinReplyIntervalMs}ms 发言节流")
                Return
            End If

            Dim actionMode As Boolean = Not isMoment AndAlso _cfg.ActionsEnabled AndAlso ev.CanPresent AndAlso ev.Can.Count > 0
            Dim session As BotActionSession = Nothing
            If actionMode Then
                session = New BotActionSession(ev)
                If session.Tools.Count = 0 Then actionMode = False
            End If

            Dim pair As PromptPair = If(actionMode, PromptBuilder.BuildActionChatPrompt(ev), PromptBuilder.BuildChatPrompt(ev, isMoment))
            Dim history As String = GetHistoryText(histKey)
            Dim userPrompt As String = pair.UserPrompt
            If history <> "" Then
                userPrompt = "最近的对话：" & Environment.NewLine & history & Environment.NewLine & userPrompt
            End If

            Dim raw As String = ""
            If actionMode Then
                Log.Info($"chat_in(id={ev.Id}, bot={bot}) 启用动作工具: {session.ToolNames()}")
                Dim toolTimeout As Integer = Math.Min(_cfg.RequestTimeoutSec, Math.Max(5, _cfg.ActionMaxAgeSec))
                Dim ask As LlmAskResult = Await _invoker.AskWithToolsAsync(pair.SystemPrompt, userPrompt, toolTimeout, 0.85, session, _cfg.ActionToolMaxRounds)
                If Not ask.Success Then
                    Log.Info($"动作工具请求无有效结果，跳过 chat_in(id={ev.Id}, bot={bot}): {ask.ErrorMessage}")
                    Return
                End If
                raw = ask.Output
                If ask.ToolCalls > 0 Then
                    Log.Info($"chat_in(id={ev.Id}, bot={bot}) 工具调用次数={ask.ToolCalls}")
                End If
            Else
                raw = Await _invoker.AskAsync(pair.SystemPrompt, userPrompt, _cfg.RequestTimeoutSec, 0.85)
            End If

            If String.IsNullOrWhiteSpace(raw) AndAlso Not (actionMode AndAlso session IsNot Nothing AndAlso session.HasPendingAction) Then
                Log.Info($"模型无回复，跳过 {(If(isMoment, "moment", "chat_in"))}(id={ev.Id}, bot={bot})")
                Return
            End If

            Dim elapsed As TimeSpan = started.Elapsed
            If elapsed.TotalSeconds > _cfg.MaxAgeSec Then
                Log.Info($"回复过旧已丢弃: bot={bot}, 耗时={elapsed.TotalSeconds:0.0}s")
                Return
            End If

            Dim pending As BotReplyAction = Nothing
            If actionMode AndAlso session IsNot Nothing AndAlso session.HasPendingAction Then
                If elapsed.TotalSeconds <= _cfg.ActionMaxAgeSec Then
                    pending = session.PendingAction
                Else
                    Log.Info($"动作提案已过期，仅允许发送文本: bot={bot}, 耗时={elapsed.TotalSeconds:0.0}s, 限制={_cfg.ActionMaxAgeSec}s, do={session.PendingAction.Describe()}")
                End If
            End If

            Dim say As String = ReplyCleaner.CleanReply(raw, bot, _cfg.MaxLineBytes)
            If say = "" AndAlso pending Is Nothing Then
                Log.Info($"清洗后无可用台词/动作，跳过: bot={bot}")
                Return
            End If

            Dim delay As Integer = If(say = "", 0, TypingDelayMs(say, elapsed))
            ' 显式指定发言频道：普通/say、队伍/party、团队/raid；whisper 等尽量转到公开频道
            Dim replyChannel As String = ChooseReplyChannel(ev, isMoment)
            _replies.WriteReply(New BotReply With {
                .ReplyTo = ev.Id,
                .Say = say,
                .Channel = replyChannel,
                .DelayMs = delay,
                .Action = pending
            })
            If say <> "" Then
                AppendDiscussionLine(ev, say)
                AppendHistory(histKey, ev, isMoment, speaker, bot, say)
            End If
            Dim actionText As String = If(pending IsNot Nothing, $" [do: {pending.Describe()}]", "")
            Dim sayText As String = If(say = "", "(action-only)", say)
            Log.Info($"{bot} ← {speaker} [in={channel}, out={replyChannel}{If(isMoment, ",moment", "")}] ({elapsed.TotalSeconds:0.0}s): {sayText}{actionText}")
        Catch ex As Exception
            Log.Info($"处理聊天事件失败: {ex.GetType().Name}: {ex.Message}")
        Finally
            If acquired Then _semaphore.Release()
            Interlocked.Decrement(_pendingChat)
        End Try
    End Function

    Private Async Function ProcessTalkAsync(ev As BotEvent) As Task
        Dim acquired As Boolean = False
        Dim started As Stopwatch = Stopwatch.StartNew()
        Try
            Await _semaphore.WaitAsync()
            acquired = True

            Dim bot As String = ev.Bot
            If Not ReserveSpeak(bot) Then
                Log.Info($"跳过 talk(id={ev.Id}, bot={bot})：{_cfg.MinReplyIntervalMs}ms 发言节流")
                Return
            End If
            Dim pair As PromptPair = PromptBuilder.BuildTalkPrompt(ev)
            Dim raw As String = Await _invoker.AskAsync(pair.SystemPrompt, pair.UserPrompt, _cfg.TalkTimeoutSec, 0.9)
            If String.IsNullOrWhiteSpace(raw) Then
                Log.Info($"talk 无回复: bot={bot}, id={ev.Id}")
                Return
            End If

            ' 服务端对 talk 的最长等待约 25 秒
            If started.Elapsed.TotalSeconds > 20.0 Then
                Log.Info($"talk 回复过旧已丢弃: bot={bot}, 耗时={started.Elapsed.TotalSeconds:0.0}s")
                Return
            End If

            Dim say As String = ReplyCleaner.CleanReply(raw, bot, _cfg.MaxLineBytes)
            If say = "" Then Return

            Dim ch As String = If(ev.Channel = "general" OrElse ev.Channel = "trade" OrElse ev.Channel = "say", ev.Channel, "say")
            Dim delay As Integer = TypingDelayMs(say, started.Elapsed)
            _replies.WriteReply(ev.Id, say, ch, delay)
            AppendDiscussionLine(ev, say)
            Log.Info($"{bot} [talk/{ch}] ({started.Elapsed.TotalSeconds:0.0}s): {say}")
        Catch ex As Exception
            Log.Info($"处理 talk 事件失败: {ex.GetType().Name}: {ex.Message}")
        Finally
            If acquired Then _semaphore.Release()
            Interlocked.Decrement(_pendingTalk)
        End Try
    End Function

    ''' <summary>
    ''' 选择回复频道：
    ''' - chat_in：say/party/raid 保持原频道；whisper 等根据提示词中的队伍/团队上下文转到 raid/party，否则 say。
    ''' - moment：使用事件指定的 party 或 raid 频道。
    ''' - talk：say/general/trade 保持事件频道，其余回退 say（由调用方处理）。
    ''' </summary>
    Public Shared Function ChooseReplyChannel(ev As BotEvent, isMoment As Boolean) As String
        Dim ch As String = If(ev.Channel, "").Trim().ToLowerInvariant()
        If isMoment Then
            If ch = "raid" OrElse ch = "party" Then Return ch
            Return "party"
        End If
        If ch = "say" OrElse ch = "party" OrElse ch = "raid" Then Return ch
        Dim ctx As String = (If(ev.Prompt, "") & " " & If(ev.GetString("social"), "")).ToLowerInvariant()
        If ctx.Contains("raid group") OrElse ctx.Contains("raid chat") Then Return "raid"
        If ctx.Contains("in a party") OrElse ctx.Contains("party chat") Then Return "party"
        Return "say"
    End Function

    ''' <summary>
    ''' 判断该 bot 种族是否与配置的玩家阵营敌对（种族 ID 来自事件 race 字段）。
    ''' </summary>
    Public Shared Function IsForeignFaction(race As String, playerFaction As String) As Boolean
        Dim pf As String = If(playerFaction, "").Trim().ToLowerInvariant()
        If pf <> "horde" AndAlso pf <> "alliance" Then Return False
        Dim r As Integer
        If Not Integer.TryParse(If(race, "").Trim(), r) Then Return False
        Dim isAlliance As Boolean = (r = 1 OrElse r = 3 OrElse r = 4 OrElse r = 7 OrElse r = 11)
        Dim isHorde As Boolean = (r = 2 OrElse r = 5 OrElse r = 6 OrElse r = 8 OrElse r = 10)
        If Not isAlliance AndAlso Not isHorde Then Return False
        If pf = "horde" Then Return isAlliance
        Return isHorde
    End Function

    Private Sub UpdateDiscussionTopic(ev As BotEvent)
        If Not _cfg.DiscussionEnabled OrElse _invoker Is Nothing Then Return
        Select Case If(ev.EventType, "").Trim().ToLowerInvariant()
            Case "chat_in"
                If String.IsNullOrEmpty(ev.Bot) Then Return
            Case "moment"
                If String.IsNullOrEmpty(ev.Bot) Then Return
            Case "talk"
                If String.IsNullOrEmpty(ev.Bot) Then Return
            Case "spell_fail", "death_loop", "stuck", "quest_fail"
                If String.IsNullOrEmpty(ev.Bot) AndAlso String.IsNullOrEmpty(_preferredSpeaker) Then Return
            Case Else
                Return
        End Select
        SyncLock _discussionLock
            _discussionTopic = ev
            _discussionTopicEventId = ev.Id
            _discussionHistory.Clear()
            _discussionSeq += 1
            _discussionNextMs = Environment.TickCount64 + Math.Max(250, _cfg.DiscussionIntervalMs)
        End SyncLock
    End Sub

    ''' <summary>
    ''' 把事件中的机器人以及玩家位置/阵营/频道上下文记入候选池，用于随机挑选讨论发言者。
    ''' </summary>
    Private Sub ObserveEvent(ev As BotEvent)
        If ev Is Nothing Then Return
        If Not String.IsNullOrEmpty(ev.Locale) Then _lastLocale = ev.Locale

        Dim now As Long = Environment.TickCount64
        Dim etype As String = If(ev.EventType, "").Trim().ToLowerInvariant()
        Dim ch As String = If(ev.Channel, "").Trim().ToLowerInvariant()

        If Not String.IsNullOrEmpty(ev.Bot) AndAlso etype <> "start" AndAlso etype <> "stop" AndAlso etype <> "dropped" Then
            SyncLock _poolLock
                Dim c As BotCandidate = Nothing
                If Not _bots.TryGetValue(ev.Bot, c) Then
                    c = New BotCandidate With {.Name = ev.Bot}
                    _bots(ev.Bot) = c
                End If
                If Not String.IsNullOrEmpty(ev.Race) Then c.Race = ev.Race
                If Not String.IsNullOrEmpty(ev.Zone) Then c.Zone = ev.Zone
                If ev.MapId <> 0 OrElse ev.HasPos Then c.MapId = ev.MapId
                If ev.HasPos Then
                    c.HasPos = True
                    c.X = ev.PosX
                    c.Y = ev.PosY
                    c.Z = ev.PosZ
                End If
                c.LastSeenMs = now
                ' 记录该机器人所在的队伍/团队频道（用于随机选人后仍在可见频道发言）
                If (etype = "moment" OrElse (etype = "chat_in")) AndAlso (ch = "party" OrElse ch = "raid") Then
                    c.GroupChannel = ch
                End If
                If _bots.Count > 4000 Then
                    Dim stale As New List(Of String)()
                    For Each kv In _bots
                        If now - kv.Value.LastSeenMs > 1800000 Then stale.Add(kv.Key)
                    Next
                    For Each k In stale : _bots.Remove(k) : Next
                    If _bots.Count > 4000 Then _bots.Clear()
                End If
            End SyncLock
        End If

        ' 玩家位置/区域：以真人玩家发起的聊天或组队 moment 事件的机器人位置近似为玩家附近位置
        If etype = "chat_in" AndAlso Not ev.FromIsBot Then
            If Not String.IsNullOrEmpty(ev.Zone) Then _lastPlayerZone = ev.Zone
            If ev.HasPos Then
                SyncLock _poolLock
                    _playerHasPos = True
                    _playerMapId = ev.MapId
                    _playerX = ev.PosX
                    _playerY = ev.PosY
                    _playerZ = ev.PosZ
                End SyncLock
            End If
        ElseIf etype = "moment" Then
            If Not String.IsNullOrEmpty(ev.Zone) Then _lastPlayerZone = ev.Zone
            If ev.HasPos Then
                SyncLock _poolLock
                    _playerHasPos = True
                    _playerMapId = ev.MapId
                    _playerX = ev.PosX
                    _playerY = ev.PosY
                    _playerZ = ev.PosZ
                End SyncLock
            End If
        End If

        If (etype = "chat_in" OrElse etype = "moment") AndAlso Not String.IsNullOrEmpty(ev.Bot) Then
            Dim pch As String = ChooseReplyChannel(ev, etype = "moment")
            If pch = "say" OrElse pch = "party" OrElse pch = "raid" Then
                _preferredSpeaker = ev.Bot
                _preferredChannel = pch
            End If
        End If
    End Sub

    ''' <summary>
    ''' 启动时读取当前小时事件文件的历史内容，仅用于填充附近机器人候选池，不重复回复旧事件。
    ''' </summary>
    Public Function SeedFromBridgeFolder(folder As String) As Integer
        Try
            If Not Directory.Exists(folder) Then Return 0
            Dim newest As String = Nothing
            Dim newestTime As DateTime = DateTime.MinValue
            For Each f As String In Directory.GetFiles(folder, "events-*.jsonl")
                Try
                    Dim t As DateTime = File.GetLastWriteTimeUtc(f)
                    If newest Is Nothing OrElse t > newestTime Then newest = f : newestTime = t
                Catch
                End Try
            Next
            If newest Is Nothing Then Return 0
            Dim lines As String() = Nothing
            Try
                lines = File.ReadAllLines(newest, Encoding.UTF8)
            Catch
                Return 0
            End Try
            Dim start As Integer = Math.Max(0, lines.Length - 5000)
            Dim count As Integer = 0
            For i As Integer = start To lines.Length - 1
                Dim ev As BotEvent = Nothing
                If BotEvent.TryParse(lines(i), ev) AndAlso ev IsNot Nothing Then
                    ObserveEvent(ev)
                    count += 1
                End If
            Next
            SyncLock _poolLock
                Log.Info($"已从历史事件载入 {count} 条、{_bots.Count} 个机器人候选")
            End SyncLock
            Return count
        Catch
            Return 0
        End Try
    End Function

    ''' <summary>
    ''' 为一次讨论随机挑选发言机器人与频道：优先玩家附近的同阵营机器人，避免连续同一个机器人。
    ''' </summary>
    Private Function PickDiscussionSpeaker(topic As BotEvent, prevSpeaker As String) As SpeakerPick
        Dim now As Long = Environment.TickCount64
        Dim topicCh As String = If(topic.Channel, "").Trim().ToLowerInvariant()
        Dim fallbackCh As String = If(topicCh = "party" OrElse topicCh = "raid", topicCh, "say")
        Dim fallbackBot As String = If(Not String.IsNullOrEmpty(topic.Bot), topic.Bot, _preferredSpeaker)
        If String.IsNullOrEmpty(fallbackBot) Then fallbackBot = _preferredSpeaker

        SyncLock _poolLock
            Dim zoneWanted As String = If(Not String.IsNullOrEmpty(topic.Zone), topic.Zone, _lastPlayerZone)
            Dim all As New List(Of BotCandidate)()
            Dim sameZone As New List(Of BotCandidate)()
            Dim groupAll As New List(Of BotCandidate)()
            Dim groupZone As New List(Of BotCandidate)()
            For Each c As BotCandidate In _bots.Values
                ' 队伍/团队机器人可能随玩家跨区域移动而很久没有新事件，保留更长时间；普通候选保留 30 分钟
                Dim ttl As Long = If(Not String.IsNullOrEmpty(c.GroupChannel), 4L * 3600L * 1000L, 30L * 60L * 1000L)
                If now - c.LastSeenMs > ttl Then Continue For
                If IsForeignFaction(c.Race, _cfg.PlayerFaction) Then Continue For
                all.Add(c)
                Dim inZone As Boolean = String.IsNullOrEmpty(zoneWanted) OrElse String.IsNullOrEmpty(c.Zone) OrElse String.Equals(c.Zone, zoneWanted, StringComparison.Ordinal)
                If inZone Then sameZone.Add(c)
                If Not String.IsNullOrEmpty(c.GroupChannel) Then
                    groupAll.Add(c)
                    If inZone Then groupZone.Add(c)
                End If
            Next
            If all.Count = 0 Then Return New SpeakerPick With {.Bot = fallbackBot, .Channel = fallbackCh}

            Dim pool As List(Of BotCandidate) = Nothing
            Dim near As New List(Of BotCandidate)()
            If _playerHasPos Then
                For Each c As BotCandidate In all
                    If c.HasPos AndAlso c.MapId = _playerMapId Then
                        Dim dx As Double = c.X - _playerX
                        Dim dy As Double = c.Y - _playerY
                        Dim dz As Double = c.Z - _playerZ
                        If dx * dx + dy * dy + dz * dz <= 120.0 * 120.0 Then near.Add(c)
                    End If
                Next
            End If

            If topicCh = "party" OrElse topicCh = "raid" Then
                ' 团队/队伍主题：优先同区域的队伍机器人，其次所有已知队伍机器人（他们可能随队换了区域）
                If groupZone.Count >= 2 Then
                    pool = groupZone
                ElseIf groupAll.Count >= 2 Then
                    pool = groupAll
                ElseIf groupAll.Count = 1 Then
                    ' 只有一个已知队伍机器人时，补入附近/同区域其它同阵营机器人一起随机（非队伍机器人用 say）
                    pool = New List(Of BotCandidate)(groupAll)
                    For Each c As BotCandidate In near
                        If Not pool.Contains(c) Then pool.Add(c)
                    Next
                    For Each c As BotCandidate In sameZone
                        If Not pool.Contains(c) Then pool.Add(c)
                    Next
                    If pool.Count < 2 Then
                        For Each c As BotCandidate In all
                            If Not pool.Contains(c) Then pool.Add(c)
                            If pool.Count >= 8 Then Exit For
                        Next
                    End If
                Else
                    pool = If(near.Count > 0, near, If(sameZone.Count > 0, sameZone, all))
                End If
            Else
                ' 普通/综合/诊断主题：优先玩家 120 码内的机器人；若同区域候选太少则放宽到全候选池（队伍机器人跨区域后区域字段可能滞后）
                If near.Count >= 2 Then
                    pool = near
                ElseIf sameZone.Count >= 2 Then
                    pool = sameZone
                ElseIf groupAll.Count >= 2 Then
                    pool = groupAll
                ElseIf near.Count = 1 Then
                    pool = New List(Of BotCandidate)(near)
                    For Each c As BotCandidate In all
                        If Not pool.Contains(c) Then pool.Add(c)
                        If pool.Count >= 8 Then Exit For
                    Next
                ElseIf all.Count > 0 Then
                    pool = all
                End If
            End If
            If pool Is Nothing OrElse pool.Count = 0 Then pool = all

            Dim choices As List(Of BotCandidate) = pool
            If pool.Count > 1 AndAlso Not String.IsNullOrEmpty(prevSpeaker) Then
                Dim filtered As New List(Of BotCandidate)()
                For Each c As BotCandidate In pool
                    If Not String.Equals(c.Name, prevSpeaker, StringComparison.OrdinalIgnoreCase) Then filtered.Add(c)
                Next
                If filtered.Count > 0 Then choices = filtered
            End If
            Dim chosen As BotCandidate = choices(_rng.Next(choices.Count))
            ' 只有已知在队伍/团队里的机器人才用 party/raid 频道；其它机器人用 say，避免服务端因不在队伍而丢弃
            Dim ch As String = If(Not String.IsNullOrEmpty(chosen.GroupChannel), chosen.GroupChannel, "say")
            Return New SpeakerPick With {.Bot = chosen.Name, .Channel = ch}
        End SyncLock
    End Function

    Public Sub StopDiscussion()
        SyncLock _discussionLock
            _discussionTopic = Nothing
            _discussionTopicEventId = 0
            _discussionHistory.Clear()
            _discussionNextMs = 0
            _discussionSeq += 1
        End SyncLock
    End Sub

    ''' <summary>
    ''' 主循环每个 tick 调用：到达 DiscussionIntervalMs 且没有正在进行的讨论时，基于最新事件主题生成下一条台词。
    ''' </summary>
    Public Sub TickDiscussion()
        If Not _cfg.DiscussionEnabled OrElse _invoker Is Nothing Then Return
        Dim topic As BotEvent = Nothing
        Dim bot As String = ""
        Dim ch As String = "say"
        Dim hist As List(Of String) = Nothing
        Dim seq As Long = 0
        Dim prevSpeaker As String = ""
        Dim now As Long = Environment.TickCount64
        SyncLock _discussionLock
            If _discussionTopic Is Nothing OrElse _discussionRunning Then Return
            If now < _discussionNextMs Then Return
            If (Volatile.Read(_pendingChat) + Volatile.Read(_pendingTalk)) > 0 Then Return
            _discussionRunning = True
            _discussionNextMs = now + Math.Max(250, _cfg.DiscussionIntervalMs)
            topic = _discussionTopic
            prevSpeaker = _lastDiscussionSpeaker
            hist = New List(Of String)(_discussionHistory)
            seq = _discussionSeq
        End SyncLock
        ' 每一轮讨论随机挑选玩家附近的机器人发言，避免固定同一个人
        Dim pick As SpeakerPick = PickDiscussionSpeaker(topic, prevSpeaker)
        bot = If(pick.Bot, "")
        ch = If(String.IsNullOrEmpty(pick.Channel), "say", pick.Channel)
        If String.IsNullOrEmpty(bot) Then
            SyncLock _discussionLock
                _discussionRunning = False
            End SyncLock
            Return
        End If
        SyncLock _discussionLock
            If _discussionSeq = seq Then _lastDiscussionSpeaker = bot
        End SyncLock
        Dim ignored As Task = ProcessDiscussionAsync(topic, bot, ch, hist, seq)
    End Sub

    Private Async Function ProcessDiscussionAsync(topic As BotEvent, bot As String, ch As String, hist As List(Of String), seq As Long) As Task
        Dim acquired As Boolean = False
        Dim started As Stopwatch = Stopwatch.StartNew()
        Try
            Await _semaphore.WaitAsync()
            acquired = True
            Dim locale As String = If(String.IsNullOrEmpty(_lastLocale), "zhCN", _lastLocale)
            Dim pair As PromptPair = PromptBuilder.BuildDiscussionPrompt(topic, hist, bot, ch, locale)
            Dim raw As String = Await _invoker.AskAsync(pair.SystemPrompt, pair.UserPrompt, _cfg.RequestTimeoutSec, 0.9)
            If String.IsNullOrWhiteSpace(raw) Then
                Log.Info($"discussion 无回复: bot={bot}")
                Return
            End If
            Dim say As String = ReplyCleaner.CleanReply(raw, bot, _cfg.MaxLineBytes)
            If say = "" Then Return
            _replies.WriteBotLine(bot, say, ch, 0)
            AppendDiscussionLineBySeq(seq, say)
            Log.Info($"{bot} [discussion/{ch}] ({started.Elapsed.TotalSeconds:0.0}s): {say}")
        Catch ex As Exception
            Log.Info($"处理 discussion 失败: {ex.GetType().Name}: {ex.Message}")
        Finally
            If acquired Then _semaphore.Release()
            SyncLock _discussionLock
                _discussionRunning = False
            End SyncLock
        End Try
    End Function

    Private Sub AppendDiscussionLine(ev As BotEvent, say As String)
        If String.IsNullOrWhiteSpace(say) Then Return
        SyncLock _discussionLock
            If _discussionTopic Is Nothing OrElse _discussionTopicEventId <> ev.Id Then Return
            _discussionHistory.Add(say)
            While _discussionHistory.Count > 12
                _discussionHistory.RemoveAt(0)
            End While
        End SyncLock
    End Sub

    Private Sub AppendDiscussionLineBySeq(seq As Long, say As String)
        If String.IsNullOrWhiteSpace(say) Then Return
        SyncLock _discussionLock
            If _discussionSeq <> seq Then Return
            _discussionHistory.Add(say)
            While _discussionHistory.Count > 12
                _discussionHistory.RemoveAt(0)
            End While
        End SyncLock
    End Sub

    Private Function ReserveSpeak(bot As String) As Boolean
        If _cfg.MinReplyIntervalMs <= 0 Then Return True
        Dim now As Long = Environment.TickCount64
        SyncLock _speakLock
            Dim last As Long
            If _lastSpeakMs.TryGetValue(bot, last) AndAlso now - last < _cfg.MinReplyIntervalMs Then Return False
            _lastSpeakMs(bot) = now
            If _lastSpeakMs.Count > 4096 Then _lastSpeakMs.Clear()
            Return True
        End SyncLock
    End Function

    Private Function TypingDelayMs(say As String, elapsed As TimeSpan) As Integer
        If Not _cfg.TypingDelay Then Return 0
        Dim target As Double = Math.Min(6.0, 0.8 + say.Length / 6.0)
        Dim remaining As Double = target - elapsed.TotalSeconds
        If remaining <= 0 Then Return 0
        Return CInt(Math.Min(6000.0, remaining * 1000.0))
    End Function

    Private Function GetHistoryText(key As String) As String
        SyncLock _historyLock
            Dim q As Queue(Of String) = Nothing
            If Not _history.TryGetValue(key, q) OrElse q.Count = 0 Then Return ""
            Return String.Join(Environment.NewLine, q.ToArray())
        End SyncLock
    End Function

    Private Sub AppendHistory(key As String, ev As BotEvent, isMoment As Boolean, speaker As String, bot As String, say As String)
        SyncLock _historyLock
            Dim q As Queue(Of String) = Nothing
            If Not _history.TryGetValue(key, q) Then
                q = New Queue(Of String)()
                _history(key) = q
            End If
            If isMoment Then
                q.Enqueue($"({ev.Detail})")
            Else
                q.Enqueue($"{If(String.IsNullOrEmpty(speaker), "某人", speaker)}: {ev.Text}")
            End If
            q.Enqueue($"{bot}: {say}")
            While q.Count > 8
                q.Dequeue()
            End While
        End SyncLock
    End Sub

End Class
