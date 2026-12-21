Imports System.Collections.Generic
Imports System.Globalization
Imports System.Text
Imports System.Text.RegularExpressions
Imports Ollama.JSON.FunctionCall

''' <summary>
''' 一个可供当前 chat_in 调用的动作工具：Action 是 wire 动作名，Definition 是给 LLMClient.AddFunction 的 schema。
''' </summary>
Public Class BotActionTool
    Public Property Action As String = ""
    Public Property Definition As FunctionModel = Nothing
End Class

''' <summary>
''' PlayerbotV2 BotBridge 动作目录、工具 schema 与本地校验。
''' 规则对齐服务端 BotBridgeFormat.h / BOT_BRIDGE.md 以及上游参考 tools/bot_bridge_ollama.py 的 clean_action。
''' </summary>
Public Module BotActionCatalog

    Public Const ToolPrefix As String = "bot_"

    Public ReadOnly ACTIONS As String() = {
        "follow", "stay", "resume", "attack", "stop_attack", "flee", "go_to",
        "accept_quest", "turn_in", "drop_quest", "share_quest", "unstuck",
        "sit", "stand", "mount", "dismount", "emote", "cast", "order",
        "trade", "step", "sign_charter"
    }

    Public ReadOnly EMOTES As String() = {
        "wave", "hello", "bye", "bow", "thank", "cheer", "laugh", "dance",
        "salute", "point", "yes", "nod", "no", "cry", "roar", "flex", "kneel",
        "applaud", "shy", "talk", "question", "exclamation", "rude", "chicken",
        "beg", "shout", "eat"
    }

    Public ReadOnly ORDERS As String() = {
        "follow", "stay", "hold", "resume", "come", "disengage", "flee", "attack",
        "assist", "mount", "dismount", "sit", "stand", "release", "passive",
        "defensive", "aggressive", "accept", "accept all", "turn in", "turnin",
        "share", "quests", "quest list", "loot", "loot all", "sell grey", "sell junk",
        "repair", "equip upgrades", "upgrades", "use your best gear", "wear your best gear",
        "gear", "inventory", "stats", "who", "buff", "heal", "jump", "wave", "salute",
        "dance", "pull", "pull back", "pullback", "fall back", "fallback", "back",
        "rally here", "spread", "spread out", "spaced out", "stack", "tight", "close",
        "max dps", "save mana", "normal"
    }

    Public ReadOnly ORDER_PREFIXES As String() = {
        "use ", "drop quest ", "equip ", "craft ", "formation ", "spacing ",
        "distance ", "follow distance ", "tactics "
    }

    Public ReadOnly STEP_DIRS As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase) From {
        {"back", "back"}, {"backward", "back"}, {"backwards", "back"}, {"behind", "back"},
        {"forward", "forward"}, {"forwards", "forward"}, {"ahead", "forward"}, {"front", "forward"},
        {"left", "left"}, {"right", "right"}, {"away", "away"}, {"out", "away"},
        {"closer", "closer"}, {"close", "closer"}, {"toward", "closer"}, {"towards", "closer"},
        {"in", "closer"}, {"me", "closer"}, {"to me", "closer"}
    }

    Public Function IsKnownAction(action As String) As Boolean
        Dim a As String = If(action, "").Trim().ToLowerInvariant()
        Return Array.IndexOf(ACTIONS, a) >= 0
    End Function

    Public Function CanContains(ev As BotEvent, action As String) As Boolean
        If ev Is Nothing OrElse Not ev.CanPresent Then Return False
        Dim a As String = If(action, "").Trim()
        For Each c As String In ev.Can
            If String.Equals(c, a, StringComparison.OrdinalIgnoreCase) Then Return True
        Next
        Return False
    End Function

    Public Function IsActionAllowedByEvent(ev As BotEvent, action As String) As Boolean
        Return ev IsNot Nothing AndAlso ev.CanPresent AndAlso CanContains(ev, action)
    End Function

    ''' <summary>
    ''' 只注册当前 chat_in 的 can 中列出的动作，未知动作忽略。
    ''' </summary>
    Public Function BuildTools(ev As BotEvent) As List(Of BotActionTool)
        Dim result As New List(Of BotActionTool)()
        If ev Is Nothing OrElse Not ev.CanPresent Then Return result
        For Each raw As String In ev.Can
            Dim act As String = If(raw, "").Trim().ToLowerInvariant()
            If Not IsKnownAction(act) Then Continue For
            Dim exists As Boolean = False
            For Each t As BotActionTool In result
                If String.Equals(t.Action, act, StringComparison.Ordinal) Then
                    exists = True
                    Exit For
                End If
            Next
            If exists Then Continue For
            result.Add(New BotActionTool With {
                .Action = act,
                .Definition = BuildDefinition(act)
            })
        Next
        Return result
    End Function

    Public Function BuildDefinition(action As String) As FunctionModel
        Dim act As String = If(action, "").Trim().ToLowerInvariant()
        Select Case act
            Case "follow"
                Return MakeModel(act, "跟随玩家。需要跟随玩家时调用；target 可选 speaker（默认）或 owner。", New String() {},
                                 Param("target", "目标：speaker 或 owner，省略为 speaker", "string"))
            Case "stay"
                Return MakeModel(act, "原地停留听命，不继续原来的行动。", New String() {})
            Case "resume"
                Return MakeModel(act, "恢复机器人自己的计划，不再停留或跟随。", New String() {})
            Case "attack"
                Return MakeModel(act, "攻击敌对怪物。必须提供附近敌对目标的 ref，或使用 target=speaker_target（仅当玩家当前选中敌对目标时可用）。", New String() {},
                                 Param("ref", "near 列表中 kind=hostile 的 ref 整数", "integer"),
                                 Param("target", "可选，只能填 speaker_target：使用玩家当前选中的敌对目标", "string"))
            Case "stop_attack"
                Return MakeModel(act, "停止当前战斗和攻击。", New String() {})
            Case "flee"
                Return MakeModel(act, "脱离战斗并跑向玩家。target 可选 speaker（默认）或 owner。", New String() {},
                                 Param("target", "目标：speaker 或 owner，省略为 speaker", "string"))
            Case "go_to"
                Return MakeModel(act, "走向一个地点或玩家。四种方式任选一种：ref（near 中非敌对目标）、target（speaker/owner）、place（地点名/设施/区域名）、或 x 和 y（可选 z）。", New String() {},
                                 Param("ref", "near 列表中非敌对目标的 ref 整数，例如任务发布者、NPC、物体", "integer"),
                                 Param("target", "可选目标：speaker 或 owner", "string"),
                                 Param("place", "地点名，例如 inn、mailbox、flight master、vendor、repair、bank、trainer、stable、auction house、graveyard 或城镇/区域名", "string"),
                                 Param("x", "世界坐标 X，必须与 y 一起提供", "number"),
                                 Param("y", "世界坐标 Y，必须与 x 一起提供", "number"),
                                 Param("z", "世界坐标 Z，可选；只有提供 x 和 y 时可用", "number"))
            Case "accept_quest"
                Return MakeModel(act, "接受附近任务发布者当前提供给该机器人的任务。quest 必须来自 near 中某个发布者的 quests[].id。", New String() {"quest"},
                                 Param("quest", "任务 ID 整数，来自 near 发布者的 quests", "integer"))
            Case "turn_in"
                Return MakeModel(act, "交还已完成的任务。quest 可选；省略时交还所有可交任务。", New String() {},
                                 Param("quest", "任务 ID 整数，可选", "integer"))
            Case "drop_quest"
                Return MakeModel(act, "放弃一个任务。", New String() {"quest"},
                                 Param("quest", "任务 ID 整数", "integer"))
            Case "share_quest"
                Return MakeModel(act, "与队伍分享任务。quest 可选。", New String() {},
                                 Param("quest", "任务 ID 整数，可选", "integer"))
            Case "unstuck"
                Return MakeModel(act, "解除卡住：向前轻推 5 码。每 2 分钟只能使用一次。", New String() {})
            Case "sit"
                Return MakeModel(act, "坐下。", New String() {})
            Case "stand"
                Return MakeModel(act, "站起。", New String() {})
            Case "mount"
                Return MakeModel(act, "召唤坐骑骑乘；只能在户外使用。", New String() {})
            Case "dismount"
                Return MakeModel(act, "下坐骑。", New String() {})
            Case "emote"
                Return MakeModel(act, "播放表情动作。emote 必须是允许列表中的词：" & String.Join(", ", EMOTES), New String() {"emote"},
                                 Param("emote", "表情词，例如 wave/hello/bow/thank/laugh/dance/salute/point/yes/no/cheer", "string"))
            Case "cast"
                Return MakeModel(act, "施放机器人自己的法术。spell 必须来自 spells 列表；damage 需要敌对 ref 或 speaker_target，campfire/self 无需目标，heal/buff/resurrect 目标为 speaker/self/owner。", New String() {"spell"},
                                 Param("spell", "spells 列表中的法术名称", "string"),
                                 Param("ref", "damage 法术可用的敌对 ref 整数", "integer"),
                                 Param("target", "目标：speaker、self、owner 或 speaker_target", "string"))
            Case "order"
                Return MakeModel(act, "下达机器人自己的安全命令。order 必须来自服务端允许的命令白名单或受控前缀；请写真实名称，不要写占位符。示例：follow、stay、loot、sell grey、repair、use mailbox、drop quest Rat Catching、craft water 10。", New String() {"order"},
                                 Param("order", "规范化的命令词，例如 follow、loot、sell grey、repair、use mailbox、craft water 10", "string"))
            Case "trade"
                Return MakeModel(act, "与请求者打开交易窗口并放入物品。仅对机器人所有者或队伍领导者有效，服务端会检查距离和战斗状态。", New String() {},
                                 Param("items", "想要给玩家的物品描述，例如 food、potions、bandages 或物品名；省略表示按玩家需要挑选", "string"))
            Case "step"
                Return MakeModel(act, "朝指定方向移动并停在附近。dir 为 back/forward/left/right/away/closer，yards 为 1-20 码（默认 5）。", New String() {"dir"},
                                 Param("dir", "方向：back、forward、left、right、away、closer", "string"),
                                 Param("yards", "移动码数 1-20，默认 5", "integer"))
            Case "sign_charter"
                Return MakeModel(act, "在请求者携带的公会宪章上签名。", New String() {})
            Case Else
                Return MakeModel(act, "执行机器人动作 " & act, New String() {})
        End Select
    End Function

    ''' <summary>
    ''' 校验一次工具调用并生成待写出的动作。只接受 ev.can 中列出的动作，不修改事件或写文件。
    ''' </summary>
    Public Function TryBuildAction(ev As BotEvent, action As String, args As Dictionary(Of String, String),
                                   ByRef request As BotReplyAction, ByRef err As String) As Boolean
        request = Nothing
        err = ""
        If ev Is Nothing Then
            err = "当前事件为空"
            Return False
        End If
        Dim act As String = If(action, "").Trim().ToLowerInvariant()
        If Not IsKnownAction(act) Then
            err = $"未知动作：{action}"
            Return False
        End If
        If Not IsActionAllowedByEvent(ev, act) Then
            err = $"动作 {act} 不在当前事件允许的 can 列表中"
            Return False
        End If

        Dim req As New BotReplyAction With {.Action = act}
        Dim s As String

        Select Case act
            Case "follow", "flee"
                Dim target As String = LowerArg(args, "target")
                If target = "" Then target = "speaker"
                If target <> "speaker" AndAlso target <> "owner" Then
                    err = $"{act} 的 target 只能是 speaker 或 owner"
                    Return False
                End If
                If target = "owner" Then req.Target = "owner"

            Case "attack"
                Dim refText As String = ArgValue(args, "ref")
                Dim target As String = LowerArg(args, "target")
                Dim refVal As Integer
                If refText <> "" Then
                    If Not TryParseIntText(refText, refVal) Then
                        err = "attack 的 ref 必须是整数"
                        Return False
                    End If
                    Dim nearItem As BotNearItem = FindNear(ev, refVal)
                    If nearItem Is Nothing Then
                        err = $"ref={refVal} 不在当前 near 列表中"
                        Return False
                    End If
                    If Not String.Equals(nearItem.Kind, "hostile", StringComparison.OrdinalIgnoreCase) Then
                        err = $"ref={refVal} 不是敌对目标，不能用于 attack"
                        Return False
                    End If
                    req.Ref = refVal
                Else
                    If target <> "" AndAlso target <> "speaker_target" Then
                        err = "attack 的 target 只能填 speaker_target，或改用 ref"
                        Return False
                    End If
                    If Not String.Equals(ev.SpeakerTargetKind, "hostile", StringComparison.OrdinalIgnoreCase) Then
                        err = "玩家当前没有选中敌对目标，attack 需要提供敌对 ref"
                        Return False
                    End If
                    req.Target = "speaker_target"
                End If

            Case "go_to"
                Dim refText As String = ArgValue(args, "ref")
                Dim target As String = LowerArg(args, "target")
                Dim place As String = ArgValue(args, "place")
                Dim xText As String = ArgValue(args, "x")
                Dim yText As String = ArgValue(args, "y")
                Dim zText As String = ArgValue(args, "z")
                Dim hasRef As Boolean = refText <> ""
                Dim hasTarget As Boolean = target <> ""
                Dim hasPlace As Boolean = place <> ""
                Dim hasCoord As Boolean = xText <> "" OrElse yText <> "" OrElse zText <> ""
                Dim modeCount As Integer = 0
                If hasRef Then modeCount += 1
                If hasTarget Then modeCount += 1
                If hasPlace Then modeCount += 1
                If hasCoord Then modeCount += 1
                If modeCount = 0 Then
                    target = "speaker"
                    hasTarget = True
                    modeCount = 1
                End If
                If modeCount > 1 Then
                    err = "go_to 只能选择 ref、target、place、x/y 中的一种目标方式"
                    Return False
                End If

                If hasRef Then
                    Dim refVal As Integer
                    If Not TryParseIntText(refText, refVal) Then
                        err = "go_to 的 ref 必须是整数"
                        Return False
                    End If
                    Dim nearItem As BotNearItem = FindNear(ev, refVal)
                    If nearItem Is Nothing Then
                        err = $"ref={refVal} 不在当前 near 列表中"
                        Return False
                    End If
                    If String.Equals(nearItem.Kind, "hostile", StringComparison.OrdinalIgnoreCase) Then
                        err = $"ref={refVal} 是敌对目标，go_to 不能走向敌对目标"
                        Return False
                    End If
                    req.Ref = refVal
                ElseIf hasTarget Then
                    If target <> "speaker" AndAlso target <> "owner" Then
                        err = "go_to 的 target 只能是 speaker 或 owner"
                        Return False
                    End If
                    req.Target = target
                ElseIf hasPlace Then
                    place = place.Trim()
                    If place.Length > 80 Then place = place.Substring(0, 80)
                    If place = "" Then
                        err = "go_to 的 place 不能为空"
                        Return False
                    End If
                    req.Place = place
                ElseIf hasCoord Then
                    If xText = "" OrElse yText = "" Then
                        err = "go_to 的坐标必须同时提供 x 和 y"
                        Return False
                    End If
                    Dim xv As Double, yv As Double, zv As Double
                    If Not TryParseDoubleText(xText, xv) OrElse Not TryParseDoubleText(yText, yv) Then
                        err = "go_to 的 x/y 必须是数字"
                        Return False
                    End If
                    req.X = xv
                    req.Y = yv
                    If zText <> "" Then
                        If Not TryParseDoubleText(zText, zv) Then
                            err = "go_to 的 z 必须是数字"
                            Return False
                        End If
                        req.Z = zv
                    End If
                End If

            Case "accept_quest", "drop_quest"
                Dim questText As String = ArgValue(args, "quest")
                Dim questVal As Integer
                If questText = "" OrElse Not TryParseIntText(questText, questVal) OrElse questVal <= 0 Then
                    err = $"{act} 需要正整数 quest"
                    Return False
                End If
                If act = "accept_quest" Then
                    Dim offered As Boolean = False
                    For Each n As BotNearItem In ev.Near
                        For Each q As BotNearQuest In n.Quests
                            If q.Id = questVal Then
                                offered = True
                                Exit For
                            End If
                        Next
                        If offered Then Exit For
                    Next
                    If Not offered Then
                        err = $"任务 {questVal} 不在当前 near 的任务发布者可提供任务中"
                        Return False
                    End If
                End If
                req.Quest = questVal

            Case "turn_in", "share_quest"
                Dim questText As String = ArgValue(args, "quest")
                If questText <> "" Then
                    Dim questVal As Integer
                    If Not TryParseIntText(questText, questVal) OrElse questVal <= 0 Then
                        err = $"{act} 的 quest 必须是正整数"
                        Return False
                    End If
                    req.Quest = questVal
                End If

            Case "emote"
                Dim emote As String = LowerArg(args, "emote")
                If emote = "" OrElse Not IsAllowedEmote(emote) Then
                    err = "emote 不在允许的表情列表中：" & String.Join(", ", EMOTES)
                    Return False
                End If
                req.Emote = emote

            Case "cast"
                Dim wanted As String = ArgValue(args, "spell")
                If wanted = "" Then
                    err = "cast 需要 spell"
                    Return False
                End If
                Dim spell As BotSpellItem = FindSpell(ev, wanted)
                If spell Is Nothing Then
                    err = $"法术 {wanted} 不在当前 spells 列表中"
                    Return False
                End If
                req.Spell = spell.Name
                Dim kind As String = If(spell.Kind, "").Trim().ToLowerInvariant()
                If kind = "damage" Then
                    Dim refText As String = ArgValue(args, "ref")
                    Dim target As String = LowerArg(args, "target")
                    Dim refVal As Integer
                    If refText <> "" Then
                        If Not TryParseIntText(refText, refVal) Then
                            err = "cast 的 ref 必须是整数"
                            Return False
                        End If
                        Dim nearItem As BotNearItem = FindNear(ev, refVal)
                        If nearItem Is Nothing Then
                            err = $"ref={refVal} 不在当前 near 列表中"
                            Return False
                        End If
                        If Not String.Equals(nearItem.Kind, "hostile", StringComparison.OrdinalIgnoreCase) Then
                            err = $"ref={refVal} 不是敌对目标，不能用于 damage 法术"
                            Return False
                        End If
                        req.Ref = refVal
                    Else
                        If target <> "" AndAlso target <> "speaker_target" Then
                            err = "damage 法术的 target 只能填 speaker_target，或改用 ref"
                            Return False
                        End If
                        If Not String.Equals(ev.SpeakerTargetKind, "hostile", StringComparison.OrdinalIgnoreCase) Then
                            err = "玩家当前没有选中敌对目标，damage 法术需要提供敌对 ref"
                            Return False
                        End If
                        req.Target = "speaker_target"
                    End If
                ElseIf kind = "campfire" OrElse kind = "self" Then
                    ' 无需目标
                Else
                    Dim target As String = LowerArg(args, "target")
                    If target = "" Then target = "speaker"
                    If target <> "speaker" AndAlso target <> "self" AndAlso target <> "owner" AndAlso target <> "speaker_target" Then
                        err = "cast 的 target 只能是 speaker、self、owner 或 speaker_target"
                        Return False
                    End If
                    req.Target = target
                End If

            Case "order"
                s = NormalizeOrder(ArgValue(args, "order"))
                If Not IsSafeOrder(s) Then
                    err = "order 不在服务端允许的安全命令白名单或受控前缀中"
                    Return False
                End If
                req.Order = s

            Case "trade"
                s = ArgValue(args, "items")
                If s.Length > 120 Then s = s.Substring(0, 120)
                If s <> "" Then req.Items = s

            Case "step"
                Dim rawDir As String = LowerArg(args, "dir")
                If rawDir = "" Then
                    err = "step 需要 dir"
                    Return False
                End If
                Dim canonical As String = Nothing
                If Not STEP_DIRS.TryGetValue(rawDir, canonical) Then
                    err = "step 的 dir 只能是 back、forward、left、right、away 或 closer"
                    Return False
                End If
                Dim yardsVal As Integer = 5
                Dim yardsText As String = ArgValue(args, "yards")
                If yardsText <> "" Then
                    If Not TryParseIntText(yardsText, yardsVal) Then
                        err = "step 的 yards 必须是整数"
                        Return False
                    End If
                    yardsVal = Math.Max(1, Math.Min(20, yardsVal))
                End If
                req.Dir = canonical
                req.Yards = yardsVal

            Case Else
                ' stay / resume / stop_attack / unstuck / sit / stand / mount / dismount / sign_charter 无额外参数
        End Select

        request = req
        Return True
    End Function

    Public Function ArgValue(args As Dictionary(Of String, String), name As String) As String
        If args Is Nothing Then Return ""
        Dim v As String = Nothing
        If args.TryGetValue(name, v) Then Return If(v, "").Trim()
        For Each kv As KeyValuePair(Of String, String) In args
            If String.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase) Then Return If(kv.Value, "").Trim()
        Next
        Return ""
    End Function

    Private Function LowerArg(args As Dictionary(Of String, String), name As String) As String
        Return ArgValue(args, name).Trim().ToLowerInvariant()
    End Function

    Public Function FindNear(ev As BotEvent, ref As Integer) As BotNearItem
        If ev Is Nothing OrElse ref <= 0 Then Return Nothing
        For Each n As BotNearItem In ev.Near
            If n.Ref = ref Then Return n
        Next
        Return Nothing
    End Function

    Public Function IsAllowedEmote(emote As String) As Boolean
        Dim e As String = If(emote, "").Trim().ToLowerInvariant()
        If e = "" Then Return False
        Return Array.FindIndex(EMOTES, Function(x As String) String.Equals(x, e, StringComparison.OrdinalIgnoreCase)) >= 0
    End Function

    Public Function SpellKey(name As String) As String
        Dim s As String = If(name, "").Trim().ToLowerInvariant()
        s = Regex.Replace(s, "\s*\(\s*rank\s*\d+\s*\)\s*$", "", RegexOptions.IgnoreCase)
        s = Regex.Replace(s, "\s+rank\s+\d+\s*$", "", RegexOptions.IgnoreCase)
        Dim sb As New StringBuilder()
        Dim lastSpace As Boolean = True
        For Each ch As Char In s
            If Char.IsLetterOrDigit(ch) Then
                sb.Append(Char.ToLowerInvariant(ch))
                lastSpace = False
            Else
                If Not lastSpace Then sb.Append(" "c)
                lastSpace = True
            End If
        Next
        Return sb.ToString().Trim()
    End Function

    Public Function FindSpell(ev As BotEvent, wanted As String) As BotSpellItem
        If ev Is Nothing Then Return Nothing
        Dim key As String = SpellKey(wanted)
        If key = "" Then Return Nothing
        For Each sp As BotSpellItem In ev.Spells
            If SpellKey(sp.Name) = key Then Return sp
        Next
        Dim words As String() = key.Split(New Char() {" "c}, StringSplitOptions.RemoveEmptyEntries)
        If words.Length = 0 Then Return Nothing
        Dim match As BotSpellItem = Nothing
        Dim matches As Integer = 0
        For Each sp As BotSpellItem In ev.Spells
            Dim parts As String() = SpellKey(sp.Name).Split(New Char() {" "c}, StringSplitOptions.RemoveEmptyEntries)
            Dim all As Boolean = True
            For Each w As String In words
                If Array.IndexOf(parts, w) < 0 Then
                    all = False
                    Exit For
                End If
            Next
            If all Then
                match = sp
                matches += 1
            End If
        Next
        If matches = 1 Then Return match
        Return Nothing
    End Function

    Public Function NormalizeOrder(raw As String) As String
        Dim s As String = Regex.Replace((If(raw, "")).Trim().ToLowerInvariant(), "\s+", " ")
        Return s.Trim(New Char() {" "c, "."c, "!"c, "?"c, "/"c, ";"c})
    End Function

    Public Function IsSafeOrder(order As String) As Boolean
        Dim s As String = NormalizeOrder(order)
        If s = "" OrElse s.Contains("<") OrElse s.Contains(">") Then Return False
        If Array.IndexOf(ORDERS, s) >= 0 Then Return True
        For Each p As String In ORDER_PREFIXES
            If s.StartsWith(p, StringComparison.Ordinal) AndAlso s.Length > p.Length Then Return True
        Next
        Return False
    End Function

    Private Function TryParseIntText(text As String, ByRef value As Integer) As Boolean
        Return Integer.TryParse((If(text, "")).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, value)
    End Function

    Private Function TryParseDoubleText(text As String, ByRef value As Double) As Boolean
        Return Double.TryParse((If(text, "")).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, value)
    End Function

    Private Function Param(name As String, desc As String, schemaType As String) As ParameterProperties
        Dim p As New ParameterProperties(name, desc)
        p.type = schemaType
        Return p
    End Function

    Private Function MakeModel(action As String, desc As String, required As String(), ParamArray ps As ParameterProperties()) As FunctionModel
        Dim fm As New FunctionModel(ToolPrefix & action, desc, ps)
        fm.parameters.required = required
        Return fm
    End Function

End Module
