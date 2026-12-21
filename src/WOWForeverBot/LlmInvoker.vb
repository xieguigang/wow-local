Imports System.Threading
Imports System.Threading.Tasks
Imports Ollama

''' <summary>
''' 对 G:\LLMs\src\Ollama 的 LLMConfig / LLMClient 的薄封装：
''' 直接读取 llm.ini（例如 AthenaDesktop\llm.ini），通过 LLMUrl 创建 OpenAI 兼容 provider 调用 DeepSeek。
''' </summary>
Public Class LlmInvoker

    Public ReadOnly Config As LLMConfig

    Public Sub New(iniPath As String)
        Config = LLMConfig.Load(iniPath)
    End Sub

    Public ReadOnly Property ModelName As String
        Get
            If Config Is Nothing Then Return ""
            Return If(Config.model, "")
        End Get
    End Property

    Public ReadOnly Property ProviderName As String
        Get
            If Config Is Nothing Then Return ""
            Return If(Config.provider, "")
        End Get
    End Property

    Public Async Function AskAsync(systemPrompt As String,
                                   userPrompt As String,
                                   timeoutSec As Integer,
                                   Optional temperature As Double = 0.8) As Task(Of String)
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

End Class
