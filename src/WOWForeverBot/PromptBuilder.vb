Imports System.Collections.Generic
Imports System.Text
Imports System.Text.Json

Public Class PromptPair
    Public Property SystemPrompt As String = ""
    Public Property UserPrompt As String = ""
End Class

''' <summary>
''' 根据 BotBridge 事件构造发给 DeepSeek 的 system/user 提示词。
''' 角色人设按 bot 名字做稳定散列，保证同一个 bot 每次说话的性情一致。
''' </summary>
Public Class PromptBuilder

    Private Shared ReadOnly TemperTraits As String() = {
        "热情爽朗", "有点冷淡", "幽默爱开玩笑", "憨厚老实",
        "话痨但友善", "沉稳内敛", "爱吐槽", "充满好奇"
    }

    Private Shared ReadOnly StyleTraits As String() = {
        "说话简短直接", "喜欢用短句，语气轻松", "偶尔提到冒险见闻",
        "口语化，像普通玩家聊天", "说话带点江湖气", "温和有礼貌"
    }

    Public Shared Function BuildChatPrompt(ev As BotEvent, isMoment As Boolean) As PromptPair
        Dim bot As String = If(String.IsNullOrEmpty(ev.Bot), "某人", ev.Bot)
        Dim speaker As String = If(isMoment, ev.Recipient, ev.From)
        If String.IsNullOrEmpty(speaker) Then speaker = "附近的人"
        Dim cls As String = If(String.IsNullOrEmpty(ev.ClassName), "冒险者", ev.ClassName)
        Dim race As String = If(String.IsNullOrEmpty(ev.Race), "", ev.Race)
        Dim zone As String = If(String.IsNullOrEmpty(ev.Zone), "艾泽拉斯", ev.Zone)
        Dim area As String = If(String.IsNullOrEmpty(ev.Area), "", "·" & ev.Area)
        Dim channel As String = If(String.IsNullOrEmpty(ev.Channel), "say", ev.Channel)

        Dim sys As New StringBuilder()
        sys.AppendLine($"你是《魔兽世界》里的玩家角色「{bot}」：{ev.Level}级{race}{cls}，当前在{zone}{area}。")
        sys.AppendLine(PersonaFor(bot, race, cls))
        sys.AppendLine("你在游戏频道里和其他玩家或角色自然聊天，保持角色扮演，像真人玩家一样简短回应。")
        sys.AppendLine(LanguageInstruction(ev.Locale, ev.Text))
        sys.AppendLine("严格规则：只输出你要说的那一句台词本身；不要输出引号、JSON、角色名前缀、括号动作、换行、表情符号或任何解释；不要提及自己是AI、模型或程序；不要编造不知道的游戏信息。中文不超过40字，英文不超过80个字母。")
        If Not String.IsNullOrEmpty(ev.Prompt) Then
            sys.AppendLine("【服务器提供的角色与情境说明】")
            sys.AppendLine(ev.Prompt)
        End If

        Dim user As New StringBuilder()
        If Not String.IsNullOrEmpty(ev.Doing) Then user.AppendLine($"（你正在做：{ev.Doing}）")
        If Not String.IsNullOrEmpty(ev.Weather) OrElse Not String.IsNullOrEmpty(ev.TimeOfDay) Then
            user.AppendLine($"（天气：{If(String.IsNullOrEmpty(ev.Weather), "未知", ev.Weather)}；时间：{If(String.IsNullOrEmpty(ev.TimeOfDay), "未知", ev.TimeOfDay)}）")
        End If
        Dim questName As String = DescribeQuestName(ev)
        If questName <> "" Then user.AppendLine($"（你当前的任务：{questName}）")
        Dim nearText As String = DescribeNear(ev)
        If nearText <> "" Then user.AppendLine(nearText)
        If isMoment Then
            Dim what As String = If(String.IsNullOrEmpty(ev.What), "刚刚发生了一件事", ev.What)
            user.AppendLine($"刚刚发生的事件（{MomentLabel(what)}）：{ev.Detail}")
            If Not String.IsNullOrEmpty(ev.Example) Then user.AppendLine($"（固定台词参考，不要照抄：{ev.Example}）")
            user.AppendLine($"请以「{bot}」的身份对「{speaker}」说一句符合刚才情境的简短台词。")
        Else
            user.AppendLine($"频道：{channel}；「{speaker}」对你说：{ev.Text}")
            user.AppendLine($"请以「{bot}」的身份直接回应「{speaker}」，只输出一句台词。")
        End If

        Return New PromptPair With {.SystemPrompt = sys.ToString().Trim(), .UserPrompt = user.ToString().Trim()}
    End Function

    ''' <summary>
    ''' 带动作工具模式的 chat_in 提示词：正文仍只输出一句台词，需要动作时通过工具提交；
    ''' 同时提供精确的 can / near(ref, quest id) / spells / speaker_target / 权限上下文，避免模型猜参数。
    ''' </summary>
    Public Shared Function BuildActionChatPrompt(ev As BotEvent) As PromptPair
        Dim bot As String = If(String.IsNullOrEmpty(ev.Bot), "某人", ev.Bot)
        Dim speaker As String = If(String.IsNullOrEmpty(ev.From), "附近的人", ev.From)
        Dim cls As String = If(String.IsNullOrEmpty(ev.ClassName), "冒险者", ev.ClassName)
        Dim race As String = If(String.IsNullOrEmpty(ev.Race), "", ev.Race)
        Dim zone As String = If(String.IsNullOrEmpty(ev.Zone), "艾泽拉斯", ev.Zone)
        Dim area As String = If(String.IsNullOrEmpty(ev.Area), "", "·" & ev.Area)
        Dim channel As String = If(String.IsNullOrEmpty(ev.Channel), "say", ev.Channel)

        Dim sys As New StringBuilder()
        sys.AppendLine($"你是《魔兽世界》里的玩家角色「{bot}」：{ev.Level}级{race}{cls}，当前在{zone}{area}。")
        sys.AppendLine(PersonaFor(bot, race, cls))
        sys.AppendLine("你在游戏频道里和其他玩家或角色自然聊天，保持角色扮演，像真人玩家一样简短回应。")
        sys.AppendLine(LanguageInstruction(ev.Locale, ev.Text))
        sys.AppendLine("动作工具规则：当玩家要求你做动作时，调用提供的 bot_* 工具；一条回复最多调用一个动作工具，只使用当前可用动作和真实给出的 ref/任务 ID/法术名。工具调用只是提交动作请求，不代表动作已经完成；最终正文只输出一句符合情境的简短台词，不要输出 JSON、工具名、函数调用标记、括号动作或解释，不要提及自己是 AI、模型或程序。")
        If Not String.IsNullOrEmpty(ev.Prompt) Then
            sys.AppendLine("【服务器提供的角色与情境说明】")
            sys.AppendLine(ev.Prompt)
        End If

        Dim user As New StringBuilder()
        If Not String.IsNullOrEmpty(ev.Doing) Then user.AppendLine($"（你正在做：{ev.Doing}）")
        If Not String.IsNullOrEmpty(ev.Weather) OrElse Not String.IsNullOrEmpty(ev.TimeOfDay) Then
            user.AppendLine($"（天气：{If(String.IsNullOrEmpty(ev.Weather), "未知", ev.Weather)}；时间：{If(String.IsNullOrEmpty(ev.TimeOfDay), "未知", ev.TimeOfDay)}）")
        End If
        Dim questName As String = DescribeQuestName(ev)
        If questName <> "" Then user.AppendLine($"（你当前的任务：{questName}）")
        Dim contextText As String = DescribeActionContext(ev)
        If contextText <> "" Then user.AppendLine(contextText)
        user.AppendLine($"频道：{channel}；「{speaker}」对你说：{ev.Text}")
        user.AppendLine($"请以「{bot}」的身份回应「{speaker}」；需要动作时先调用动作工具，最终只输出一句台词。")

        Return New PromptPair With {.SystemPrompt = sys.ToString().Trim(), .UserPrompt = user.ToString().Trim()}
    End Function

    ''' <summary>
    ''' 动作模式下的精确上下文：可用动作、near 的 ref/任务 ID、法术名称与类别、玩家选中目标和权限信息。
    ''' </summary>
    Public Shared Function DescribeActionContext(ev As BotEvent) As String
        If ev Is Nothing Then Return ""
        Dim sb As New StringBuilder()

        If ev.CanPresent AndAlso ev.Can.Count > 0 Then
            sb.AppendLine("当前可用动作(can)：" & String.Join(", ", ev.Can.ToArray()))
        End If

        If ev.Near IsNot Nothing AndAlso ev.Near.Count > 0 Then
            Dim items As New List(Of String)()
            For Each n As BotNearItem In ev.Near
                If n Is Nothing OrElse n.Ref <= 0 Then Continue For
                Dim kind As String = If(n.Kind, "").Trim().ToLowerInvariant()
                Dim kindText As String = kind
                Select Case kind
                    Case "hostile" : kindText = "敌对怪物"
                    Case "quest_giver" : kindText = "任务发布者"
                    Case "npc" : kindText = "NPC"
                    Case "object" : kindText = "物体"
                End Select
                Dim parts As New StringBuilder()
                parts.Append($"ref={n.Ref} {kindText} {n.Name}")
                Dim extra As New List(Of String)()
                If n.Level > 0 Then extra.Add($"{n.Level}级")
                If n.Dist > 0 Then extra.Add($"{Math.Round(n.Dist)}码")
                If n.Count > 1 Then extra.Add($"约{n.Count}只")
                If extra.Count > 0 Then parts.Append("（" & String.Join("，", extra.ToArray()) & "）")
                If n.Quests IsNot Nothing AndAlso n.Quests.Count > 0 Then
                    Dim qs As New List(Of String)()
                    For Each q As BotNearQuest In n.Quests
                        If q IsNot Nothing AndAlso q.Id > 0 Then qs.Add($"{q.Id}={q.Name}")
                    Next
                    If qs.Count > 0 Then parts.Append("，可接任务：" & String.Join("；", qs.ToArray()))
                End If
                items.Add(parts.ToString())
            Next
            If items.Count > 0 Then sb.AppendLine("附近目标(near)：" & String.Join("；", items.ToArray()))
        End If

        If ev.Spells IsNot Nothing AndAlso ev.Spells.Count > 0 Then
            Dim sp As New List(Of String)()
            For Each s As BotSpellItem In ev.Spells
                If s Is Nothing OrElse String.IsNullOrEmpty(s.Name) Then Continue For
                sp.Add($"{s.Name}({s.Kind})")
            Next
            If sp.Count > 0 Then sb.AppendLine("可用法术(spells)：" & String.Join("，", sp.ToArray()))
        End If

        If Not String.IsNullOrEmpty(ev.SpeakerTarget) OrElse Not String.IsNullOrEmpty(ev.SpeakerTargetKind) Then
            sb.AppendLine($"玩家当前选中目标：{ev.SpeakerTarget}（kind={ev.SpeakerTargetKind}）")
        End If

        Dim perms As New List(Of String)()
        perms.Add($"owned={If(ev.Owned, 1, 0)}")
        perms.Add($"from_is_owner={If(ev.FromIsOwner, 1, 0)}")
        If ev.GroupOrder > 0 Then perms.Add($"group_order={ev.GroupOrder}")
        If ev.Group IsNot Nothing AndAlso ev.Group.Count > 0 Then perms.Add("group=" & String.Join(",", ev.Group.ToArray()))
        sb.AppendLine("权限/队伍上下文：" & String.Join("，", perms.ToArray()))

        Return sb.ToString().Trim()
    End Function

    Public Shared Function BuildTalkPrompt(ev As BotEvent) As PromptPair
        Dim bot As String = If(String.IsNullOrEmpty(ev.Bot), "某人", ev.Bot)
        Dim cls As String = If(String.IsNullOrEmpty(ev.ClassName), "冒险者", ev.ClassName)
        Dim race As String = If(String.IsNullOrEmpty(ev.Race), "", ev.Race)
        Dim scene As String = If(String.IsNullOrEmpty(ev.Scene), "街头闲聊", ev.Scene)
        Dim talk As String = If(ev.Talk, "").Trim()

        Dim sys As New StringBuilder()
        sys.AppendLine($"你是《魔兽世界》里的玩家角色「{bot}」：{ev.Level}级{race}{cls}。")
        sys.AppendLine(PersonaFor(bot, race, cls))
        sys.AppendLine($"当前场景：{scene}")
        If Not String.IsNullOrEmpty(ev.Weather) OrElse Not String.IsNullOrEmpty(ev.TimeOfDay) Then
            sys.AppendLine($"天气：{If(String.IsNullOrEmpty(ev.Weather), "未知", ev.Weather)}；时间：{If(String.IsNullOrEmpty(ev.TimeOfDay), "未知", ev.TimeOfDay)}。")
        End If
        sys.AppendLine(LanguageInstruction(ev.Locale, talk))
        sys.AppendLine("你和身边的其他角色正在闲聊。严格规则：只输出你要说的那一句台词本身；不要输出引号、JSON、角色名前缀、括号动作、换行、表情符号或任何解释；不要提及自己是AI、模型或程序。中文不超过40字，英文不超过80个字母。")

        Dim user As New StringBuilder()
        Dim nearText As String = DescribeNear(ev)
        If nearText <> "" Then user.AppendLine(nearText)
        If talk <> "" Then
            user.AppendLine("目前的聊天记录：")
            user.AppendLine(talk)
            user.AppendLine($"轮到你（{bot}）接话：直接输出你下一句自然台词，要承接并回应上面的聊天内容，不要重复已有台词。")
        Else
            user.AppendLine($"现在由你（{bot}）开始这段闲聊，直接输出你的第一句台词。")
        End If

        Return New PromptPair With {.SystemPrompt = sys.ToString().Trim(), .UserPrompt = user.ToString().Trim()}
    End Function

    ''' <summary>
    ''' 把 chat_in / stuck 事件中的 near 数组（仅在服务器 Playerbot.Bridge.Actions.Enable = 1 时下发）
    ''' 格式化为中文环境描述：附近敌对怪物（名称/等级/数量/距离）、任务发布者、NPC、物体。
    ''' </summary>
    Public Shared Function DescribeNear(ev As BotEvent) As String
        Dim raw As String = ev.GetRaw("near")
        If String.IsNullOrWhiteSpace(raw) Then Return ""
        Dim lines As New List(Of String)()
        Try
            Using doc As JsonDocument = JsonDocument.Parse(raw)
                If doc.RootElement.ValueKind <> JsonValueKind.Array Then Return ""
                For Each item As JsonElement In doc.RootElement.EnumerateArray()
                    Dim kind As String = JsonStr(item, "kind")
                    Dim name As String = JsonStr(item, "name")
                    If name = "" Then Continue For
                    Dim dist As Double = JsonNum(item, "dist")
                    Dim lvl As Double = JsonNum(item, "level")
                    Dim cnt As Double = JsonNum(item, "count")
                    Dim distText As String = If(dist > 0, $"{Math.Round(dist)}码处", "")
                    Select Case kind
                        Case "hostile"
                            Dim lvlText As String = If(lvl > 0, $"{Math.Round(lvl)}级 ", "")
                            Dim cntText As String = If(cnt > 1, $"约{Math.Round(cnt)}只 ", "")
                            lines.Add($"{distText}{cntText}敌对怪物：{lvlText}{name}")
                        Case "quest_giver"
                            Dim quests As String = DescribeQuests(item)
                            lines.Add($"{distText}任务发布者：{name}{If(quests <> "", "（可接任务：" & quests & "）", "")}")
                        Case "npc"
                            Dim lvlText As String = If(lvl > 0, $"{Math.Round(lvl)}级 ", "")
                            lines.Add($"{distText}{lvlText}NPC：{name}")
                        Case "object"
                            lines.Add($"{distText}附近物体：{name}")
                        Case Else
                            lines.Add($"{distText}{name}")
                    End Select
                Next
            End Using
        Catch
            Return ""
        End Try
        If lines.Count = 0 Then Return ""
        Return "周围环境：" & String.Join("；", lines.ToArray()) & "。"
    End Function

    Private Shared Function DescribeQuests(item As JsonElement) As String
        Dim v As JsonElement
        If Not item.TryGetProperty("quests", v) OrElse v.ValueKind <> JsonValueKind.Array Then Return ""
        Dim names As New List(Of String)()
        For Each q As JsonElement In v.EnumerateArray()
            Dim n As String = JsonStr(q, "name")
            If n <> "" Then names.Add(n)
        Next
        Return String.Join("、", names.ToArray())
    End Function

    Private Shared Function DescribeQuestName(ev As BotEvent) As String
        Dim raw As String = ev.GetRaw("quest")
        If String.IsNullOrWhiteSpace(raw) Then Return ""
        Try
            Using doc As JsonDocument = JsonDocument.Parse(raw)
                If doc.RootElement.ValueKind = JsonValueKind.Object Then Return JsonStr(doc.RootElement, "name")
            End Using
        Catch
        End Try
        Return ""
    End Function

    Public Shared Function MomentLabel(what As String) As String
        Select Case If(what, "").Trim().ToLowerInvariant()
            Case "kill" : Return "你击杀了一只怪物"
            Case "player_kill" : Return "你击杀了一名玩家"
            Case "died" : Return "你刚刚死亡"
            Case "wipe" : Return "队伍刚刚团灭"
            Case "boss_kill" : Return "队伍击杀了首领"
            Case "rezzed" : Return "队友刚刚复活了你"
            Case "loot" : Return "你拾取了物品"
            Case "quest" : Return "你的任务有了进展"
            Case "level_up" : Return "你升级了"
            Case "new_zone" : Return "你进入了新的区域"
            Case "ready_check" : Return "队长在确认大家是否准备好"
            Case "greet" : Return "你刚加入队伍"
            Case "need" : Return "你需要帮助"
            Case "offer" : Return "你有适合队友的物品可以给他"
            Case Else : Return what
        End Select
    End Function

    Private Shared Function JsonStr(el As JsonElement, name As String) As String
        Dim v As JsonElement
        If el.TryGetProperty(name, v) AndAlso v.ValueKind = JsonValueKind.String Then Return If(v.GetString(), "")
        Return ""
    End Function

    Private Shared Function JsonNum(el As JsonElement, name As String) As Double
        Dim v As JsonElement
        If el.TryGetProperty(name, v) AndAlso v.ValueKind = JsonValueKind.Number Then
            Dim d As Double
            If v.TryGetDouble(d) Then Return d
        End If
        Return 0
    End Function

    ''' <summary>
    ''' 事件讨论循环：围绕最新事件主题，结合之前的发言历史，生成下一句不重复的聊天台词。
    ''' </summary>
    Public Shared Function BuildDiscussionPrompt(topic As BotEvent, history As List(Of String), botName As String, channel As String, locale As String) As PromptPair
        Dim bot As String = If(String.IsNullOrEmpty(botName), If(String.IsNullOrEmpty(topic.Bot), "某人", topic.Bot), botName)
        Dim chWord As String = If(String.IsNullOrEmpty(channel), "say", channel)
        Dim desc As String = DescribeEventTopic(topic, bot)
        Dim loc As String = If(String.IsNullOrEmpty(locale), If(String.IsNullOrEmpty(topic.Locale), "zhCN", topic.Locale), locale)

        Dim sys As New StringBuilder()
        sys.AppendLine($"你是《魔兽世界》里的玩家角色「{bot}」，正在游戏内「{chWord}」频道参与聊天讨论。")
        sys.AppendLine(PersonaFor(bot, topic.Race, topic.ClassName))
        sys.AppendLine($"当前讨论的游戏事件：{desc}")
        sys.AppendLine(LanguageInstruction(loc, desc))
        sys.AppendLine("严格规则：只输出一句新的简短台词；围绕上述游戏事件继续讨论（换个角度、补充细节、吐槽或回应之前的发言），不要重复已说过的内容；不要输出引号、JSON、角色名前缀、括号动作、换行、表情符号或任何解释；不要提及自己是AI、模型或程序。中文不超过40字，英文不超过80个字母。")

        Dim user As New StringBuilder()
        user.AppendLine("本次事件主题：")
        user.AppendLine(desc)
        If history IsNot Nothing AndAlso history.Count > 0 Then
            user.AppendLine("之前的发言（不要重复或照抄，要接着说新的内容）：")
            For Each l As String In history
                user.AppendLine("- " & l)
            Next
        End If
        user.AppendLine($"请以「{bot}」的身份，针对这个事件直接说下一句新的台词。")

        Return New PromptPair With {.SystemPrompt = sys.ToString().Trim(), .UserPrompt = user.ToString().Trim()}
    End Function

    Public Shared Function DescribeEventTopic(ev As BotEvent, botName As String) As String
        Dim zone As String = If(String.IsNullOrEmpty(ev.Zone), "未知区域", ev.Zone)
        Dim who As String = If(String.IsNullOrEmpty(ev.Bot), If(String.IsNullOrEmpty(botName), "某机器人", botName), ev.Bot)
        Select Case If(ev.EventType, "").Trim().ToLowerInvariant()
            Case "chat_in"
                Dim from As String = If(String.IsNullOrEmpty(ev.From), "某位玩家", ev.From)
                Dim t As String = $"玩家「{from}」在「{If(String.IsNullOrEmpty(ev.Channel), "say", ev.Channel)}」频道对「{who}」说：{ev.Text}"
                Dim nearText As String = DescribeNear(ev)
                If nearText <> "" Then t &= " " & nearText
                If Not String.IsNullOrEmpty(ev.Doing) Then t &= $" （{who}正在：{ev.Doing}）"
                Return t
            Case "moment"
                Return $"事件（{MomentLabel(ev.What)}）：{ev.Detail}（角色「{who}」，对象「{ev.Recipient}」，区域：{zone}）"
            Case "talk"
                Dim chWord As String = If(String.IsNullOrEmpty(ev.Channel), "say", ev.Channel)
                Dim s As String = If(ev.Scene, "")
                If s.Length > 500 Then s = s.Substring(0, 500)
                Dim t As String = $"机器人在「{chWord}」频道的话题：{s}"
                If Not String.IsNullOrEmpty(ev.Talk) Then t &= " 已有聊天内容：" & ev.Talk
                Return t
            Case "spell_fail"
                Return $"角色「{who}」在{zone}施放技能「{ev.Spell}」连续失败：{ev.Detail}"
            Case "death_loop"
                Dim k As String = If(String.IsNullOrEmpty(ev.Killer), "", $"（击杀者：{ev.Killer}）")
                Return $"角色「{who}」在{zone}反复死亡：{ev.Detail}{k}"
            Case "stuck"
                Return $"角色「{who}」在{zone}卡住了：{ev.Detail}"
            Case "quest_fail"
                Return $"角色「{who}」在{zone}放弃了任务：{ev.Detail}"
            Case Else
                Return $"游戏事件 {ev.EventType}：角色「{who}」，区域：{zone}，详情：{ev.Detail}"
        End Select
    End Function

    Public Shared Function PersonaFor(botName As String, race As String, cls As String) As String
        Dim h As Integer = StableHash(If(botName, ""))
        If h < 0 Then h = -h
        Dim temperText As String = TemperTraits(h Mod TemperTraits.Length)
        Dim styleText As String = StyleTraits((h \ 7) Mod StyleTraits.Length)
        Return $"你的性格：{temperText}；说话风格：{styleText}。"
    End Function

    Public Shared Function LanguageInstruction(locale As String, sample As String) As String
        Dim loc As String = If(locale, "").Trim().ToLowerInvariant()
        Dim hasCjk As Boolean = False
        If Not String.IsNullOrEmpty(sample) Then
            For Each ch As Char In sample
                If AscW(ch) >= &H4E00 AndAlso AscW(ch) <= &H9FFF Then
                    hasCjk = True
                    Exit For
                End If
            Next
        End If
        If loc.StartsWith("zh") OrElse hasCjk Then Return "请使用简体中文回复。"
        If loc.StartsWith("ru") Then Return "Отвечай по-русски."
        Return "Reply in the same language as the latest message."
    End Function

    Public Shared Function StableHash(s As String) As Integer
        Dim h As ULong = 2166136261UL
        For Each ch As Char In If(s, "")
            h = h Xor CULng(AscW(ch))
            h = (h * 16777619UL) And &HFFFFFFFFUL
        Next
        Return CInt(h And &H7FFFFFFFUL)
    End Function

End Class
