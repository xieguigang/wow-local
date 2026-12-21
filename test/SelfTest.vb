Imports System.Collections.Generic
Imports System.IO
Imports System.Text
Imports System.Text.Json
Imports Microsoft.VisualBasic.ApplicationServices.Debugging
Imports Ollama.JSON.FunctionCall

''' <summary>
''' LLMBot 离线自检（--selftest）：使用 DebugAudit 记录测试结果并生成 JSON 测试报告。
''' 覆盖事件尾随（含半行与文件轮转）、回复写盘格式、模型输出清洗、提示词构造、人设稳定性。
''' </summary>
Public Module SelfTest

    Public Function RunAll(reportPath As String) As Integer
        DebugAudit.Reset()
        DebugAudit.ThrowOnFailure = False

        Dim tmp As String = Path.Combine(Path.GetTempPath(), "llmbot_selftest_" & Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory(tmp)
        Call DebugAudit.Capture(name:="临时目录", val:=tmp)

        Try
            TestEventTail(tmp)
            TestReplyFile(tmp)
            TestActionTools(tmp)
            TestCleanReply()
            TestPrompts()
            TestPersona()
            TestChannels()
        Catch ex As Exception
            DebugAudit.Test(False, "自检过程出现未捕获异常: " & ex.ToString())
        Finally
            Try
                Directory.Delete(tmp, True)
            Catch
            End Try
        End Try

        DebugAudit.Mark("自检结束", $"failureCount={DebugAudit.FailureCount}")
        Try
            DebugAudit.SaveReport(reportPath)
        Catch ex As Exception
            Console.WriteLine("保存测试报告失败: " & ex.Message)
        End Try
        Console.WriteLine(DebugAudit.Dump())
        Console.WriteLine($"测试报告已保存: {reportPath}")
        Return If(DebugAudit.FailureCount = 0, 0, 1)
    End Function

    Private Sub TestEventTail(tmp As String)
        Dim folder As String = Path.Combine(tmp, "bridge_events")
        Directory.CreateDirectory(folder)
        Dim eventsPath As String = Path.Combine(folder, "events-20261218-2000.jsonl")
        Dim oldLine As String = "{""id"":1001,""type"":""chat_in"",""bot"":""Brannor"",""from"":""Karrz"",""channel"":""whisper"",""text"":""old"",""level"":14,""class"":""warrior"",""race"":""dwarf""}"
        File.WriteAllText(eventsPath, oldLine & vbLf, New UTF8Encoding(False))

        Dim tail As New EventTail(folder)
        Dim evs As List(Of BotEvent) = tail.Poll()
        DebugAudit.Test(evs.Count = 0, "启动时应跳过已有历史事件，避免重启后重放旧事件")

        ' 追加一条新事件
        Dim line1 As String = "{""id"":1002,""type"":""chat_in"",""bot"":""Brannor"",""from"":""Karrz"",""channel"":""whisper"",""text"":""你好"",""level"":14,""class"":""warrior"",""race"":""dwarf""}"
        Using fs As New FileStream(eventsPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)
            Dim b As Byte() = Encoding.UTF8.GetBytes(line1 & vbLf)
            fs.Write(b, 0, b.Length)
        End Using
        evs = tail.Poll()
        DebugAudit.Test(evs.Count = 1, "应读取到启动后的新事件")
        If evs.Count = 1 Then
            DebugAudit.AreEqual(1002UL, evs(0).Id, "事件 id 应正确")
            DebugAudit.AreEqual("chat_in", evs(0).EventType, "事件类型应正确")
            DebugAudit.AreEqual("你好", evs(0).Text, "中文文本应正确")
            DebugAudit.AreEqual("warrior", evs(0).ClassName, "职业字段应正确")
        End If

        Dim line2 As String = "{""id"":1003,""type"":""talk"",""bot"":""Aria"",""talk"":""Brannor: hi"",""scene"":""city gate""}"
        Using fs As New FileStream(eventsPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)
            Dim b As Byte() = Encoding.UTF8.GetBytes(line2)
            fs.Write(b, 0, b.Length)
        End Using
        evs = tail.Poll()
        DebugAudit.Test(evs.Count = 0, "未以换行结尾的半行不应被解析")

        Using fs As New FileStream(eventsPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)
            Dim b As Byte() = Encoding.UTF8.GetBytes(vbLf)
            fs.Write(b, 0, b.Length)
        End Using
        evs = tail.Poll()
        DebugAudit.Test(evs.Count = 1 AndAlso evs(0).Id = 1003UL, "补齐换行后应读取到半行事件")

        Dim events2Path As String = Path.Combine(folder, "events-20261218-2100.jsonl")
        File.WriteAllText(events2Path, "{""id"":2001,""type"":""chat_in"",""bot"":""B"",""from"":""P"",""text"":""new""}" & vbLf, New UTF8Encoding(False))
        File.SetLastWriteTimeUtc(events2Path, DateTime.UtcNow.AddSeconds(5))
        tail.ForceScan()
        evs = tail.Poll()
        DebugAudit.Test(evs.Count = 1 AndAlso evs(0).Id = 2001UL, "事件文件轮转后应切换并读取新文件事件")

        DebugAudit.Mark("事件尾随测试完成")
    End Sub

    Private Sub TestChannels()
        Dim ev As BotEvent = Nothing
        BotEvent.TryParse("{""id"":1,""type"":""chat_in"",""bot"":""A"",""from"":""P"",""channel"":""say"",""text"":""hi""}", ev)
        DebugAudit.AreEqual("say", ChatService.ChooseReplyChannel(ev, False), "say 消息应回 say 频道")

        BotEvent.TryParse("{""id"":2,""type"":""chat_in"",""bot"":""A"",""from"":""P"",""channel"":""party"",""text"":""hi""}", ev)
        DebugAudit.AreEqual("party", ChatService.ChooseReplyChannel(ev, False), "party 消息应回 party 频道")

        BotEvent.TryParse("{""id"":3,""type"":""chat_in"",""bot"":""A"",""from"":""P"",""channel"":""raid"",""text"":""hi""}", ev)
        DebugAudit.AreEqual("raid", ChatService.ChooseReplyChannel(ev, False), "raid 消息应回 raid 频道")

        BotEvent.TryParse("{""id"":4,""type"":""chat_in"",""bot"":""A"",""from"":""P"",""channel"":""whisper"",""text"":""hi"",""prompt"":""You are in a raid group and P says something in raid chat.""}", ev)
        DebugAudit.AreEqual("raid", ChatService.ChooseReplyChannel(ev, False), "whisper 且处于团队时应转 raid 频道")

        BotEvent.TryParse("{""id"":5,""type"":""chat_in"",""bot"":""A"",""from"":""P"",""channel"":""whisper"",""text"":""hi"",""prompt"":""You are in a party and P says something in party chat.""}", ev)
        DebugAudit.AreEqual("party", ChatService.ChooseReplyChannel(ev, False), "whisper 且处于队伍时应转 party 频道")

        BotEvent.TryParse("{""id"":6,""type"":""chat_in"",""bot"":""A"",""from"":""P"",""channel"":""whisper"",""text"":""hi""}", ev)
        DebugAudit.AreEqual("say", ChatService.ChooseReplyChannel(ev, False), "无队伍上下文的 whisper 应转 say 频道")

        BotEvent.TryParse("{""id"":7,""type"":""moment"",""bot"":""A"",""channel"":""raid"",""what"":""kill"",""detail"":""you killed x""}", ev)
        DebugAudit.AreEqual("raid", ChatService.ChooseReplyChannel(ev, True), "moment 应保持 raid 频道")

        DebugAudit.Test(ChatService.IsForeignFaction("1", "horde"), "联盟种族对人类判断为敌对阵营")
        DebugAudit.Test(Not ChatService.IsForeignFaction("2", "horde"), "部落兽人对部落判断为同阵营")
        DebugAudit.Test(Not ChatService.IsForeignFaction("5", "horde"), "被遗忘者对部落判断为同阵营")
        DebugAudit.Test(ChatService.IsForeignFaction("5", "alliance"), "被遗忘者对联盟判断为敌对阵营")
        DebugAudit.Test(Not ChatService.IsForeignFaction("1", ""), "未设置阵营时不过滤")

        ' 讨论循环提示词应包含事件主题与历史发言
        Dim topicEv As BotEvent = Nothing
        BotEvent.TryParse("{""id"":10,""type"":""spell_fail"",""bot"":""Aria"",""zone"":""西瘟疫之地"",""spell"":""治疗波"",""detail"":""spell failed 5 times in a minute""}", topicEv)
        DebugAudit.Test(topicEv IsNot Nothing, "应能解析 spell_fail 事件")
        If topicEv IsNot Nothing Then
            Dim hist As New List(Of String) From {"上一句台词"}
            Dim dp As PromptPair = PromptBuilder.BuildDiscussionPrompt(topicEv, hist, "Aria", "party", "zhCN")
            DebugAudit.Test(dp.UserPrompt.Contains("治疗波") AndAlso dp.UserPrompt.Contains("西瘟疫之地"), "讨论提示词应包含事件内容")
            DebugAudit.Test(dp.UserPrompt.Contains("上一句台词"), "讨论提示词应包含历史发言避免重复")
            DebugAudit.Test(dp.SystemPrompt.Contains("继续讨论") AndAlso dp.SystemPrompt.Contains("简体中文"), "讨论系统提示应要求继续讨论并用中文")
        End If
        DebugAudit.Mark("频道与阵营策略测试完成")
    End Sub

    Private Sub TestReplyFile(tmp As String)
        Dim folder As String = Path.Combine(tmp, "bridge_replies")
        Directory.CreateDirectory(folder)
        Dim rf As New ReplyFile(folder)
        rf.Ping()
        DebugAudit.Test(File.Exists(rf.RepliesPath()), "Ping 应创建 replies.jsonl")
        rf.WriteReply(1001UL, "你好，|世界", "say", 500)

        Dim bytes As Byte() = File.ReadAllBytes(rf.RepliesPath())
        DebugAudit.Test(bytes.Length > 3, "回复文件应非空")
        DebugAudit.Test(Not (bytes.Length >= 3 AndAlso bytes(0) = &HEF AndAlso bytes(1) = &HBB AndAlso bytes(2) = &HBF), "replies.jsonl 不应带 UTF-8 BOM")
        DebugAudit.Test(bytes(bytes.Length - 1) = 10, "回复行应以换行符结尾")

        Dim text As String = Encoding.UTF8.GetString(bytes)
        DebugAudit.Test(text.Contains("你好") AndAlso Not text.Contains("\u4f60"), "中文应直接写入而不是 unicode 转义")

        Using doc As JsonDocument = JsonDocument.Parse(text.TrimEnd(ChrW(10)))
            Dim r As JsonElement = doc.RootElement
            DebugAudit.AreEqual(1001UL, r.GetProperty("reply_to").GetUInt64(), "reply_to 应正确")
            DebugAudit.AreEqual("say", r.GetProperty("channel").GetString(), "channel 应正确")
            DebugAudit.AreEqual(500, r.GetProperty("delay_ms").GetInt32(), "delay_ms 应正确")
            DebugAudit.Test(Not r.GetProperty("say").GetString().Contains("|"), "say 中不应包含 |")
            Dim doElem As JsonElement
            DebugAudit.Test(Not r.TryGetProperty("do", doElem), "回复中不应包含动作字段 do")
        End Using

        ' 主动发言（无 reply_to），讨论循环使用
        rf.WriteBotLine("Aria", "继续讨论|新内容", "say", 0)
        Dim lines As String() = File.ReadAllLines(rf.RepliesPath(), Encoding.UTF8)
        DebugAudit.Test(lines.Length >= 2, "主动发言应追加为新行")
        Using doc As JsonDocument = JsonDocument.Parse(lines(lines.Length - 1))
            Dim r As JsonElement = doc.RootElement
            DebugAudit.AreEqual("Aria", r.GetProperty("bot").GetString(), "主动发言 bot 应正确")
            DebugAudit.AreEqual("say", r.GetProperty("channel").GetString(), "主动发言 channel 应正确")
            Dim replyElem As JsonElement
            DebugAudit.Test(Not r.TryGetProperty("reply_to", replyElem), "主动发言不应包含 reply_to")
            DebugAudit.Test(Not r.GetProperty("say").GetString().Contains("|"), "主动发言文本不应包含 |")
        End Using

        rf.Ping()
        DebugAudit.Mark("回复文件测试完成")
    End Sub

    Private Sub TestCleanReply()
        DebugAudit.AreEqual("你好呀", ReplyCleaner.CleanReply("Brannor: 你好呀" & vbLf & "第二行", "Brannor", 150), "应剥离角色名前缀并只保留首行")
        DebugAudit.AreEqual("Hello there!", ReplyCleaner.CleanReply("  ""Hello there!""  ", "Brannor", 150), "应去掉引号")
        DebugAudit.AreEqual("你好", ReplyCleaner.CleanReply("<think>思考中</think>你好", "Brannor", 150), "应去掉 think 块")
        DebugAudit.AreEqual("早上好", ReplyCleaner.CleanReply("[Aria]: 早上好", "Aria", 150), "应剥离方括号名字前缀")
        DebugAudit.AreEqual("好的", ReplyCleaner.CleanReply("回复：好的", "Brannor", 150), "应剥离通用回复前缀")

        Dim withEmoji As String = ReplyCleaner.CleanReply("你好呀" & ChrW(&HD83D) & ChrW(&HDE00) & "再见", "Brannor", 150)
        DebugAudit.Test(Not withEmoji.Contains(ChrW(&HD83D)) AndAlso Not withEmoji.Contains("|"), "应移除 emoji 代理字符与竖线")

        Dim longText As String = New String("一"c, 100)
        Dim cut As String = ReplyCleaner.CleanReply(longText, "Brannor", 30)
        Dim cutBytes As Integer = New UTF8Encoding(False).GetByteCount(cut)
        DebugAudit.Test(cutBytes <= 30 AndAlso cutBytes >= 27, "应按 UTF-8 字节数截断且不拆坏字符")

        DebugAudit.Mark("回复清洗测试完成")
    End Sub

    Private Sub TestPrompts()
        Dim ev As BotEvent = Nothing
        Dim ok As Boolean = BotEvent.TryParse("{""id"":5,""type"":""chat_in"",""bot"":""Brannor"",""from"":""小明"",""channel"":""say"",""text"":""你好，你是谁？"",""locale"":""zhCN"",""level"":14,""class"":""warrior"",""race"":""dwarf"",""zone"":""暴风城""}", ev)
        DebugAudit.Test(ok, "应能解析 chat_in 事件")
        If ok Then
            Dim p As PromptPair = PromptBuilder.BuildChatPrompt(ev, False)
            DebugAudit.Test(p.SystemPrompt.Contains("Brannor"), "system 提示词应包含机器人名字")
            DebugAudit.Test(p.UserPrompt.Contains("小明") AndAlso p.UserPrompt.Contains("你好，你是谁？"), "user 提示词应包含说话人与内容")
            DebugAudit.Test(p.SystemPrompt.Contains("简体中文"), "locale=zhCN 时应要求简体中文")
        End If

        Dim talkEv As BotEvent = Nothing
        ok = BotEvent.TryParse("{""id"":6,""type"":""talk"",""bot"":""Aria"",""channel"":""say"",""scene"":""暴风城门口闲聊"",""locale"":""zhCN"",""talk"":""Brannor: 今天天气不错\nAria: 是啊""}", talkEv)
        DebugAudit.Test(ok, "应能解析 talk 事件")
        If ok Then
            Dim tp As PromptPair = PromptBuilder.BuildTalkPrompt(talkEv)
            DebugAudit.Test(tp.SystemPrompt.Contains("Aria") AndAlso tp.SystemPrompt.Contains("暴风城门口闲聊"), "talk 提示词应包含机器人名与场景")
            DebugAudit.Test(tp.UserPrompt.Contains("Brannor: 今天天气不错"), "talk 提示词应包含已有聊天记录")
        End If

        Dim nearEv As BotEvent = Nothing
        ok = BotEvent.TryParse("{""id"":7,""type"":""chat_in"",""bot"":""Brannor"",""from"":""小明"",""channel"":""say"",""text"":""周围有什么？"",""locale"":""zhCN"",""level"":14,""class"":""warrior"",""race"":""dwarf"",""zone"":""暴风城"",""doing"":""fighting Defias Thug"",""weather"":""clear"",""time_of_day"":""evening"",""quest"":{""id"":416,""name"":""Rat Catching""},""near"":[{""ref"":1,""kind"":""hostile"",""name"":""Defias Thug"",""level"":12,""dist"":18,""count"":3},{""ref"":2,""kind"":""quest_giver"",""name"":""Mountaineer Kadrell"",""dist"":12,""quests"":[{""id"":416,""name"":""Rat Catching""}]},{""ref"":3,""kind"":""npc"",""name"":""Innkeeper Farley"",""level"":30,""dist"":25},{""ref"":4,""kind"":""object"",""name"":""Mailbox"",""dist"":9}]}", nearEv)
        DebugAudit.Test(ok, "应能解析含 near 的 chat_in 事件")
        If ok Then
            Dim np As PromptPair = PromptBuilder.BuildChatPrompt(nearEv, False)
            DebugAudit.Test(np.UserPrompt.Contains("Defias Thug") AndAlso np.UserPrompt.Contains("3只"), "提示词应包含附近敌对怪物与数量")
            DebugAudit.Test(np.UserPrompt.Contains("Mountaineer Kadrell") AndAlso np.UserPrompt.Contains("Rat Catching"), "提示词应包含任务发布者与可接任务")
            DebugAudit.Test(np.UserPrompt.Contains("Innkeeper Farley") AndAlso np.UserPrompt.Contains("Mailbox"), "提示词应包含附近 NPC 与物体")
            DebugAudit.Test(np.UserPrompt.Contains("fighting Defias Thug") AndAlso np.UserPrompt.Contains("当前的任务"), "提示词应包含当前动作与任务")
        End If

        DebugAudit.Mark("提示词构造测试完成")
    End Sub

    Private Sub TestPersona()
        Dim a As String = PromptBuilder.PersonaFor("Brannor", "dwarf", "warrior")
        Dim b As String = PromptBuilder.PersonaFor("Brannor", "dwarf", "warrior")
        DebugAudit.AreEqual(a, b, "同一机器人的人设应稳定一致")
        DebugAudit.Test(a.Contains("性格") AndAlso a.Contains("风格"), "人设描述应包含性格与风格")
        DebugAudit.Mark("人设稳定性测试完成")
    End Sub

    Private Sub TestActionTools(tmp As String)
        Dim ev As BotEvent = BuildFullActionEvent()
        DebugAudit.Test(ev IsNot Nothing, "应能解析带动作上下文的 chat_in 事件")
        If ev Is Nothing Then Return

        DebugAudit.Test(ev.CanPresent, "chat_in 应标记 can 已下发")
        DebugAudit.AreEqual(22, ev.Can.Count, "can 应包含 22 个动作")
        DebugAudit.AreEqual(4, ev.Near.Count, "near 应解析 4 个条目")
        If ev.Near.Count >= 2 Then
            DebugAudit.AreEqual(2, ev.Near(0).Count, "敌对 near count 应正确")
            DebugAudit.AreEqual(416, ev.Near(1).Quests(0).Id, "任务发布者 quest id 应正确")
        End If
        DebugAudit.AreEqual(3, ev.Spells.Count, "spells 应解析 3 个法术")
        DebugAudit.AreEqual("hostile", ev.SpeakerTargetKind, "speaker_target_kind 应正确")
        DebugAudit.Test(ev.Owned AndAlso ev.FromIsOwner, "owned/from_is_owner 应正确")
        DebugAudit.AreEqual(1, ev.Group.Count, "group 应正确")

        Dim ar As BotEvent = Nothing
        Dim arOk As Boolean = BotEvent.TryParse("{""id"":3002,""type"":""action_result"",""bot"":""Brannor"",""act"":""attack"",""ok"":1,""why"":"""",""detail"":""attacking Defias Thug"",""reply_to"":3001}", ar)
        DebugAudit.Test(arOk AndAlso ar IsNot Nothing, "应能解析 action_result")
        If ar IsNot Nothing Then
            DebugAudit.AreEqual("attack", ar.ActionAct, "action_result act 应正确")
            DebugAudit.Test(ar.ActionOk, "action_result ok 应正确")
            DebugAudit.AreEqual(3001UL, ar.ActionReplyTo, "action_result reply_to 应正确")
        End If

        Dim tools As List(Of BotActionTool) = BotActionCatalog.BuildTools(ev)
        DebugAudit.AreEqual(22, tools.Count, "应生成 22 个动作工具")
        For Each tool As BotActionTool In tools
            DebugAudit.Test(tool.Definition IsNot Nothing, "每个动作工具都应有 FunctionModel")
            If tool.Definition IsNot Nothing Then
                DebugAudit.AreEqual(BotActionCatalog.ToolPrefix & tool.Action, tool.Definition.name, "工具名应为 bot_<action>")
                If tool.Definition.parameters IsNot Nothing AndAlso tool.Definition.parameters.properties IsNot Nothing Then
                    For Each kv As KeyValuePair(Of String, ParameterProperties) In tool.Definition.parameters.properties
                        Dim pt As String = kv.Value.type
                        DebugAudit.Test(pt = "string" OrElse pt = "integer" OrElse pt = "number", $"工具 {tool.Definition.name} 参数 {kv.Key} 应使用标准 JSON Schema 类型，实际 {pt}")
                    Next
                End If
            End If
        Next

        ' 基础校验：通过路径
        ExpectAction(ev, "follow", MakeArgs(), "follow 默认 speaker")
        ExpectAction(ev, "attack", MakeArgs("ref", "1"), "attack 敌对 ref")
        ExpectAction(ev, "attack", MakeArgs("target", "speaker_target"), "attack 玩家选中敌对目标")
        ExpectAction(ev, "go_to", MakeArgs("ref", "2"), "go_to 非敌对 ref")
        ExpectAction(ev, "go_to", MakeArgs("place", "inn"), "go_to place")
        ExpectAction(ev, "go_to", MakeArgs("x", "1.5", "y", "2.5"), "go_to 坐标")
        ExpectAction(ev, "accept_quest", MakeArgs("quest", "416"), "accept_quest near 提供的任务")
        ExpectAction(ev, "turn_in", MakeArgs(), "turn_in 无 quest")
        ExpectAction(ev, "turn_in", MakeArgs("quest", "416"), "turn_in 指定 quest")
        ExpectAction(ev, "drop_quest", MakeArgs("quest", "416"), "drop_quest")
        ExpectAction(ev, "share_quest", MakeArgs(), "share_quest 无 quest")
        ExpectAction(ev, "emote", MakeArgs("emote", "wave"), "emote wave")
        ExpectAction(ev, "cast", MakeArgs("spell", "Fireball", "ref", "1"), "cast damage 敌对 ref")
        ExpectAction(ev, "cast", MakeArgs("spell", "Fireball (Rank 2)", "ref", "1"), "cast 忽略 Rank 后缀")
        ExpectAction(ev, "cast", MakeArgs("spell", "Lesser Heal", "target", "owner"), "cast heal owner")
        ExpectAction(ev, "order", MakeArgs("order", "sell grey"), "order 白名单")
        ExpectAction(ev, "order", MakeArgs("order", "use mailbox"), "order 受控前缀")
        ExpectAction(ev, "trade", MakeArgs("items", "water"), "trade items")
        ExpectAction(ev, "step", MakeArgs("dir", "back", "yards", "99"), "step 越界应截断")
        For Each act As String In New String() {"stay", "resume", "stop_attack", "unstuck", "sit", "stand", "mount", "dismount", "sign_charter"}
            ExpectAction(ev, act, MakeArgs(), act & " 无参数动作")
        Next

        ' 校验数值和字段
        Dim req As BotReplyAction = Nothing
        Dim err As String = ""
        DebugAudit.Test(BotActionCatalog.TryBuildAction(ev, "step", MakeArgs("dir", "back", "yards", "99"), req, err), "step yards 应截断为合法值")
        If req IsNot Nothing Then DebugAudit.AreEqual(20, req.Yards.Value, "step yards 上限应为 20")
        req = Nothing : err = ""
        DebugAudit.Test(BotActionCatalog.TryBuildAction(ev, "go_to", MakeArgs("x", "1.5", "y", "2.5"), req, err), "go_to 坐标应通过")
        If req IsNot Nothing Then
            DebugAudit.Test(req.X.HasValue AndAlso req.Y.HasValue AndAlso Math.Abs(req.X.Value - 1.5) < 0.001, "go_to 坐标应正确解析")
        End If

        ' 拒绝路径
        RejectAction(ev, "attack", MakeArgs("ref", "2"), "attack 非敌对 ref")
        ExpectAction(ev, "attack", MakeArgs(), "attack 无参数时使用玩家选中的敌对目标")
        RejectAction(ev, "go_to", MakeArgs("ref", "1"), "go_to 敌对 ref")
        RejectAction(ev, "go_to", MakeArgs("x", "1"), "go_to 缺 y")
        RejectAction(ev, "go_to", MakeArgs("place", "inn", "target", "speaker"), "go_to 多种目标方式")
        RejectAction(ev, "accept_quest", MakeArgs("quest", "999"), "accept_quest 未提供任务")
        RejectAction(ev, "accept_quest", MakeArgs(), "accept_quest 缺 quest")
        RejectAction(ev, "drop_quest", MakeArgs(), "drop_quest 缺 quest")
        RejectAction(ev, "emote", MakeArgs("emote", "unknown"), "非法 emote")
        RejectAction(ev, "cast", MakeArgs("spell", "NoSuchSpell", "ref", "1"), "cast 未提供法术")
        RejectAction(ev, "cast", MakeArgs("spell", "Fireball", "ref", "2"), "cast damage 非敌对 ref")
        RejectAction(ev, "order", MakeArgs("order", "open trade"), "order 非白名单")
        RejectAction(ev, "step", MakeArgs("dir", "sideways"), "step 非法 dir")
        RejectAction(ev, "step", MakeArgs("dir", "back", "yards", "abc"), "step 非整数 yards")

        Dim limited As BotEvent = Nothing
        BotEvent.TryParse("{""id"":3004,""type"":""chat_in"",""bot"":""Brannor"",""can"":[""follow""]}", limited)
        RejectAction(limited, "attack", MakeArgs("ref", "1"), "can 中未列出的动作")
        DebugAudit.Test(BotActionCatalog.BuildTools(limited).Count = 1, "只应为 can 中的动作生成工具")

        ' 工具会话：只记录，不写文件；最多一个动作
        Dim session As New BotActionSession(ev)
        Dim toolFollow As BotActionTool = session.Tools.Find(Function(t As BotActionTool) t.Action = "follow")
        Dim toolAttack As BotActionTool = session.Tools.Find(Function(t As BotActionTool) t.Action = "attack")
        DebugAudit.Test(toolFollow IsNot Nothing AndAlso toolAttack IsNot Nothing, "会话应包含 follow/attack 工具")
        If toolFollow IsNot Nothing AndAlso toolAttack IsNot Nothing Then
            Dim r1 As String = session.Invoke(toolFollow, New FunctionCall With {.name = "bot_follow", .arguments = MakeArgs("target", "owner")})
            DebugAudit.Test(r1.Contains("queued"), "首次有效工具调用应返回 queued")
            DebugAudit.Test(session.HasPendingAction AndAlso session.PendingAction.Action = "follow" AndAlso session.PendingAction.Target = "owner", "应记录 follow 待提交动作")
            Dim r2 As String = session.Invoke(toolAttack, New FunctionCall With {.name = "bot_attack", .arguments = MakeArgs("ref", "1")})
            DebugAudit.Test(r2.Contains("already_action"), "第二次动作提案应被拒绝")
            DebugAudit.Test(session.PendingAction.Action = "follow", "第二次动作不得覆盖第一个待提交动作")
            DebugAudit.AreEqual(2, session.ToolCalls, "工具调用次数应计数")
        End If

        ' 带动作的回复文件格式
        TestActionReplyFile(tmp)

        ' 动作提示词与上下文
        Dim pair As PromptPair = PromptBuilder.BuildActionChatPrompt(ev)
        DebugAudit.Test(pair.SystemPrompt.Contains("动作工具") AndAlso pair.SystemPrompt.Contains("最多调用一个"), "动作提示词应说明工具与单动作约束")
        DebugAudit.Test(pair.UserPrompt.Contains("ref=1") AndAlso pair.UserPrompt.Contains("416=Rat Catching"), "动作提示词应包含 near 的 ref 与任务 ID")
        DebugAudit.Test(pair.UserPrompt.Contains("Fireball(damage)") AndAlso pair.UserPrompt.Contains("kind=hostile"), "动作提示词应包含法术类别与玩家选中目标")

        DebugAudit.Mark("动作工具测试完成")
    End Sub

    Private Sub TestActionReplyFile(tmp As String)
        Dim folder As String = Path.Combine(tmp, "action_replies")
        Dim rf As New ReplyFile(folder)
        rf.WriteReply(New BotReply With {
            .ReplyTo = 2002,
            .Say = "好的，马上攻击",
            .Channel = "say",
            .DelayMs = 123,
            .Action = New BotReplyAction With {.Action = "attack", .Ref = 2}
        })
        rf.WriteReply(New BotReply With {
            .ReplyTo = 2003,
            .Say = "",
            .Channel = "party",
            .DelayMs = 0,
            .Action = New BotReplyAction With {.Action = "step", .Dir = "back", .Yards = 20}
        })
        Dim lines As String() = File.ReadAllLines(rf.RepliesPath(), Encoding.UTF8)
        DebugAudit.Test(lines.Length = 2, "应写入 say+do 和 do-only 两行")

        Using doc As JsonDocument = JsonDocument.Parse(lines(0))
            Dim r As JsonElement = doc.RootElement
            DebugAudit.AreEqual("attack", r.GetProperty("do").GetString(), "do 应为 attack")
            DebugAudit.AreEqual(2, r.GetProperty("ref").GetInt32(), "ref 应为数字 2")
            DebugAudit.Test(r.GetProperty("ref").ValueKind = JsonValueKind.Number, "ref 应为 JSON number")
            DebugAudit.AreEqual("好的，马上攻击", r.GetProperty("say").GetString(), "say 应正确")
        End Using
        Using doc As JsonDocument = JsonDocument.Parse(lines(1))
            Dim r As JsonElement = doc.RootElement
            Dim sayElem As JsonElement
            DebugAudit.Test(Not r.TryGetProperty("say", sayElem), "do-only 回复不应包含 say")
            DebugAudit.AreEqual("step", r.GetProperty("do").GetString(), "do 应为 step")
            DebugAudit.AreEqual("back", r.GetProperty("dir").GetString(), "dir 应正确")
            DebugAudit.AreEqual(20, r.GetProperty("yards").GetInt32(), "yards 应为数字 20")
        End Using
    End Sub

    Private Function BuildFullActionEvent() As BotEvent
        Dim canJson As String = JsonSerializer.Serialize(BotActionCatalog.ACTIONS)
        Dim sb As New StringBuilder()
        sb.Append("{""id"":3001,""type"":""chat_in"",""bot"":""Brannor"",""from"":""Karrz"",""channel"":""whisper"",""text"":""跟着我攻击那只怪"",")
        sb.Append("""level"":14,""class"":""warrior"",""race"":""dwarf"",""zone"":""艾尔文森林"",""locale"":""zhCN"",")
        sb.Append("""owned"":1,""from_is_owner"":1,""speaker_target"":""Defias Thug"",""speaker_target_kind"":""hostile"",")
        sb.Append("""group_order"":0,""group"":[""Brannor""],""can"":").Append(canJson).Append(",")
        sb.Append("""near"":[{""ref"":1,""kind"":""hostile"",""name"":""Defias Thug"",""level"":12,""dist"":18,""count"":2},")
        sb.Append("{""ref"":2,""kind"":""quest_giver"",""name"":""Mountaineer Kadrell"",""dist"":12.5,""quests"":[{""id"":416,""name"":""Rat Catching""}]},")
        sb.Append("{""ref"":3,""kind"":""npc"",""name"":""Innkeeper Farley"",""level"":30,""dist"":25},")
        sb.Append("{""ref"":4,""kind"":""object"",""name"":""Mailbox"",""dist"":9}],")
        sb.Append("""spells"":[{""name"":""Fireball"",""kind"":""damage""},{""name"":""Arcane Intellect"",""kind"":""buff""},{""name"":""Lesser Heal"",""kind"":""heal""}]}")
        Dim ev As BotEvent = Nothing
        BotEvent.TryParse(sb.ToString(), ev)
        Return ev
    End Function

    Private Function MakeArgs(ParamArray kv As String()) As Dictionary(Of String, String)
        Dim d As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
        Dim i As Integer = 0
        While i + 1 < kv.Length
            d(kv(i)) = kv(i + 1)
            i += 2
        End While
        Return d
    End Function

    Private Sub ExpectAction(ev As BotEvent, act As String, args As Dictionary(Of String, String), desc As String)
        Dim req As BotReplyAction = Nothing
        Dim err As String = ""
        Dim ok As Boolean = BotActionCatalog.TryBuildAction(ev, act, args, req, err)
        DebugAudit.Test(ok AndAlso req IsNot Nothing AndAlso req.Action = act, desc & If(ok, "", "：" & err))
    End Sub

    Private Sub RejectAction(ev As BotEvent, act As String, args As Dictionary(Of String, String), desc As String, Optional expectedOk As Boolean = False)
        Dim req As BotReplyAction = Nothing
        Dim err As String = ""
        Dim ok As Boolean = BotActionCatalog.TryBuildAction(ev, act, args, req, err)
        If expectedOk Then
            DebugAudit.Test(ok AndAlso req IsNot Nothing, desc)
        Else
            DebugAudit.Test(Not ok AndAlso req Is Nothing AndAlso err <> "", desc & "（实际 err=" & err & "）")
        End If
    End Sub

End Module
