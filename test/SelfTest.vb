Imports System.IO
Imports System.Text
Imports System.Text.Json
Imports Microsoft.VisualBasic.ApplicationServices.Debugging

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

End Module
