Imports System.Threading
Imports System.Threading.Tasks
Imports Ollama
Imports Ollama.JSON.FunctionCall

Public Class LlmAskResult
    Public Property Output As String = ""
    Public Property Success As Boolean = False
    Public Property TimedOut As Boolean = False
    Public Property ErrorMessage As String = ""
    Public Property ToolCalls As Integer = 0
End Class

Public Interface ILlmInvoker
    ReadOnly Property ModelName As String
    ReadOnly Property ProviderName As String

    Function AskAsync(systemPrompt As String,
                      userPrompt As String,
                      timeoutSec As Integer,
                      Optional temperature As Double = 0.8) As Task(Of String)

    Function AskWithToolsAsync(systemPrompt As String,
                               userPrompt As String,
                               timeoutSec As Integer,
                               temperature As Double,
                               session As BotActionSession,
                               maxRounds As Integer) As Task(Of LlmAskResult)
End Interface

''' <summary>
''' 对 G:\LLMs\src\Ollama 的 LLMConfig / LLMClient 的薄封装：
''' 直接读取 llm.ini（例如 AthenaDesktop\llm.ini），通过 LLMUrl 创建 OpenAI 兼容 provider 调用 DeepSeek。
''' </summary>
Public Class LlmInvoker
    Implements ILlmInvoker

    Public ReadOnly Config As LLMConfig

    Public Sub New(iniPath As String)
        Config = LLMConfig.Load(iniPath)
    End Sub

    Public ReadOnly Property ModelName As String Implements ILlmInvoker.ModelName
        Get
            If Config Is Nothing Then Return ""
            Return If(Config.model, "")
        End Get
    End Property

    Public ReadOnly Property ProviderName As String Implements ILlmInvoker.ProviderName
        Get
            If Config Is Nothing Then Return ""
            Return If(Config.provider, "")
        End Get
    End Property

    Public Async Function AskAsync(systemPrompt As String,
                                   userPrompt As String,
                                   timeoutSec As Integer,
                                   Optional temperature As Double = 0.8) As Task(Of String) Implements ILlmInvoker.AskAsync
        If Config Is Nothing OrElse String.IsNullOrWhiteSpace(Config.provider) OrElse String.IsNullOrWhiteSpace(Config.model) Then
            Log.Info("llm.ini 配置不完整（缺少 provider 或 model）")
            Return ""
        End If

        Dim result As String = ""
        Try
            Dim provider As ILLMProvider = LLMUrl.Create(Config.provider, apikey:=Config.key)
            ' preserveMemory:=False：每次请求只带本次 system + user，不把不同 bot 的历史串在一起；
            ' maxRound:=2：失败最多重试一次，避免长时间卡在 15 轮重试上。
            Using client As New LLMClient(provider, Config.model, Nothing, False, 2)
                client.temperature = temperature
                client.echo_think_chunks = False
                client.system_message = systemPrompt
                Using cts As New CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(5, timeoutSec)))
                    Try
                        Dim resp As LLMsResponse = Await client.Chat(userPrompt, cts.Token)
                        If resp IsNot Nothing Then result = If(resp.output, "").Trim()
                    Catch ex As OperationCanceledException
                        Log.Info($"模型请求超时({timeoutSec}s)")
                    Catch ex As Exception
                        Log.Info($"模型请求失败: {ex.GetType().Name}: {ex.Message}")
                    End Try
                End Using
            End Using
        Catch ex As Exception
            Log.Info($"创建 LLM 客户端失败: {ex.GetType().Name}: {ex.Message}")
        End Try

        Return result
    End Function

    ''' <summary>
    ''' 带 BotBridge 动作工具的多轮 LLM 请求。每个工具回调捕获本次请求的 session，只记录待提交动作。
    ''' 成功返回最终文本；超时、异常或超过最大轮次时 Success=False，调用方应丢弃待提交动作。
    ''' </summary>
    Public Async Function AskWithToolsAsync(systemPrompt As String,
                                            userPrompt As String,
                                            timeoutSec As Integer,
                                            temperature As Double,
                                            session As BotActionSession,
                                            maxRounds As Integer) As Task(Of LlmAskResult) Implements ILlmInvoker.AskWithToolsAsync
        Dim outcome As New LlmAskResult()
        If Config Is Nothing OrElse String.IsNullOrWhiteSpace(Config.provider) OrElse String.IsNullOrWhiteSpace(Config.model) Then
            outcome.ErrorMessage = "llm.ini 配置不完整（缺少 provider 或 model）"
            Log.Info(outcome.ErrorMessage)
            Return outcome
        End If
        If session Is Nothing Then
            outcome.ErrorMessage = "动作工具会话为空"
            Log.Info(outcome.ErrorMessage)
            Return outcome
        End If

        Try
            Dim provider As ILLMProvider = LLMUrl.Create(Config.provider, apikey:=Config.key)
            Dim rounds As Integer = Math.Max(4, maxRounds)
            Using client As New LLMClient(provider, Config.model, Nothing, False, rounds)
                client.temperature = temperature
                client.echo_think_chunks = False
                client.system_message = systemPrompt

                For Each tool As BotActionTool In session.Tools
                    Dim captured As BotActionTool = tool
                    client.AddFunction(captured.Definition,
                        Function(fc As FunctionCall) As String
                            Return session.Invoke(captured, fc)
                        End Function)
                Next

                Using cts As New CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(5, timeoutSec)))
                    Try
                        Dim resp As LLMsResponse = Await client.Chat(userPrompt, cts.Token)
                        If resp IsNot Nothing Then
                            outcome.Output = If(resp.output, "").Trim()
                            outcome.Success = True
                        Else
                            outcome.ErrorMessage = "模型返回为空"
                        End If
                    Catch ex As OperationCanceledException
                        outcome.TimedOut = True
                        outcome.ErrorMessage = $"模型工具请求超时({timeoutSec}s)"
                        Log.Info(outcome.ErrorMessage)
                    Catch ex As Exception
                        outcome.ErrorMessage = $"{ex.GetType().Name}: {ex.Message}"
                        Log.Info($"工具模型请求失败: {outcome.ErrorMessage}")
                    End Try
                End Using
            End Using
        Catch ex As Exception
            outcome.ErrorMessage = $"创建 LLM 客户端失败: {ex.GetType().Name}: {ex.Message}"
            Log.Info(outcome.ErrorMessage)
        End Try

        outcome.ToolCalls = session.ToolCalls
        Return outcome
    End Function

End Class
