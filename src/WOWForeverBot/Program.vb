Imports System.Diagnostics
Imports System.IO
Imports System.Text
Imports System.Threading
Imports System.Threading.Tasks

Module Program

    Private ReadOnly _cts As New CancellationTokenSource()

    Function Main(args As String()) As Integer
        Try
            Console.OutputEncoding = Encoding.UTF8
        Catch
        End Try

        Dim configPath As String = Path.Combine(AppContext.BaseDirectory, "LLMBot.ini")
        Dim runSelfTest As Boolean = False
        Dim testLlm As Boolean = False
        Dim bridgeOverride As String = Nothing
        Dim llmOverride As String = Nothing

        Dim i As Integer = 0
        While i < args.Length
            Select Case args(i).ToLowerInvariant()
                Case "--config"
                    i += 1
                    If i < args.Length Then configPath = args(i)
                Case "--bridge"
                    i += 1
                    If i < args.Length Then bridgeOverride = args(i)
                Case "--llm"
                    i += 1
                    If i < args.Length Then llmOverride = args(i)
                Case "--selftest"
                    runSelfTest = True
                Case "--test-llm"
                    testLlm = True
                Case "--help", "-h", "/?"
                    PrintHelp()
                    Return 0
            End Select
            i += 1
        End While

        Dim cfg As AppConfig = AppConfig.Load(configPath)
        If Not String.IsNullOrWhiteSpace(bridgeOverride) Then cfg.BridgeFolder = bridgeOverride
        If Not String.IsNullOrWhiteSpace(llmOverride) Then cfg.LlmIni = llmOverride
        Log.FilePath = cfg.LogFile

        If runSelfTest Then
            Dim reportPath As String = Path.Combine(AppContext.BaseDirectory, "selftest-report.json")
            Return SelfTest.RunAll(reportPath)
        End If

        If Not File.Exists(cfg.LlmIni) Then
            Log.Info($"找不到 llm 配置文件: {cfg.LlmIni}")
            Return 2
        End If

        If testLlm Then Return RunLlmTestAsync(cfg).GetAwaiter().GetResult()

        ' 单实例保护：避免同时运行多个 LLMBot 对同一批事件重复调用 LLM 和重复回复
        Dim singleInstance As Mutex = Nothing
        Dim createdNew As Boolean = False
        Try
            singleInstance = New Mutex(True, "Global\LLMBot_SingleInstance", createdNew)
        Catch ex As Exception
            Log.Info($"创建单实例互斥量失败，忽略: {ex.Message}")
            createdNew = True
        End Try
        If Not createdNew Then
            Log.Info("已有另一个 LLMBot 实例在运行，本实例退出。")
            Return 3
        End If

        Try
            Return RunLoopAsync(cfg).GetAwaiter().GetResult()
        Finally
            If singleInstance IsNot Nothing Then
                Try
                    singleInstance.ReleaseMutex()
                    singleInstance.Dispose()
                Catch
                End Try
            End If
        End Try
    End Function

    Private Sub PrintHelp()
        Console.WriteLine("LLMBot - 通过 BotBridge 文件桥 + DeepSeek 让服务器中的机器人聊天和执行动作")
        Console.WriteLine()
        Console.WriteLine("  LLMBot.exe                  运行机器人聊天循环")
        Console.WriteLine("  LLMBot.exe --selftest       运行离线自检并生成 selftest-report.json")
        Console.WriteLine("  LLMBot.exe --test-llm       仅测试一次 DeepSeek/llm.ini 调用")
        Console.WriteLine("  --config <file>             指定 LLMBot.ini 路径")
        Console.WriteLine("  --bridge <folder>           覆盖 BotBridge 目录")
        Console.WriteLine("  --llm <file>                覆盖 llm.ini 路径")
    End Sub

    Private Async Function RunLlmTestAsync(cfg As AppConfig) As Task(Of Integer)
        Dim invoker As New LlmInvoker(cfg.LlmIni)
        Log.Info($"LLM 测试: provider={invoker.ProviderName}, model={invoker.ModelName}")
        Dim sw As Stopwatch = Stopwatch.StartNew()
        Dim reply As String = Await invoker.AskAsync(
            "你是一个游戏聊天助手。只输出一句简短台词，不要解释，不要输出引号。",
            "用简体中文说一句《魔兽世界》风格的开场白。",
            30)
        Log.Info($"耗时 {sw.Elapsed.TotalSeconds:0.0}s，返回: {reply}")
        Return If(String.IsNullOrWhiteSpace(reply), 1, 0)
    End Function

    Private Async Function RunLoopAsync(cfg As AppConfig) As Task(Of Integer)
        ' LLMClient 流式输出会直接 Console.Write，多个并发请求会互相穿插扰乱日志；
        ' 这里把原始控制台输出隐藏，仅由 Log 输出带时间/频道/机器人标签的完整回复。
        Dim realOut As TextWriter = Console.Out
        Log.ConsoleWriter = realOut
        Try
            Console.SetOut(TextWriter.Null)
        Catch
        End Try

        Dim invoker As New LlmInvoker(cfg.LlmIni)
        Dim replies As New ReplyFile(cfg.BridgeFolder)
        Dim service As New ChatService(cfg, replies, invoker)
        Dim tail As New EventTail(cfg.BridgeFolder)
        Call service.SeedFromBridgeFolder(cfg.BridgeFolder)

        AddHandler Console.CancelKeyPress,
            Sub(sender, e)
                e.Cancel = True
                _cts.Cancel()
            End Sub

        Log.Info("LLMBot 启动")
        Log.Info($"桥接目录: {cfg.BridgeFolder}")
        Log.Info($"LLM 配置: {cfg.LlmIni} (provider={invoker.ProviderName}, model={invoker.ModelName})")
        Log.Info($"并发: workers={cfg.Workers}, chat={cfg.ChatEnabled}, talk={cfg.TalkEnabled}, moment={cfg.MomentsEnabled}, raid_line={cfg.RaidLineEnabled}")
        Log.Info($"动作工具: actions={cfg.ActionsEnabled}, actionMaxAge={cfg.ActionMaxAgeSec}s, actionToolMaxRounds={cfg.ActionToolMaxRounds}")

        replies.Ping()
        Dim lastPing As DateTime = DateTime.UtcNow
        Dim lastWarn As DateTime = DateTime.MinValue

        Try
            While Not _cts.IsCancellationRequested
                Dim events As List(Of BotEvent) = tail.Poll()
                If events.Count > 0 Then
                    For Each ev As BotEvent In events
                        service.Handle(ev)
                    Next
                End If

                service.TickDiscussion()

                If DateTime.UtcNow - lastPing > TimeSpan.FromSeconds(20) Then
                    replies.Ping()
                    lastPing = DateTime.UtcNow
                End If

                If tail.LastFileName Is Nothing AndAlso DateTime.UtcNow - lastWarn > TimeSpan.FromSeconds(15) Then
                    lastWarn = DateTime.UtcNow
                    Log.Info($"等待事件文件: {Path.Combine(cfg.BridgeFolder, "events-*.jsonl")} （请确认服务器已启用 Playerbot.Bridge.Enable = 1 并已 reload config 或重启）")
                End If

                Await Task.Delay(cfg.PollMs, _cts.Token)
            End While
        Catch ex As OperationCanceledException
        Catch ex As Exception
            Log.Info($"主循环异常: {ex.GetType().Name}: {ex.Message}")
            Return 1
        End Try

        Log.Info("正在停止，等待进行中的请求结束...")
        service.Shutdown()
        Log.Info("LLMBot 已停止")
        Return 0
    End Function

End Module
