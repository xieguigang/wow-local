Imports System.Collections.Generic
Imports System.Text.Encodings.Web
Imports System.Text.Json
Imports Ollama.JSON.FunctionCall

''' <summary>
''' 一次 chat_in 请求的工具会话：保存本次请求可用的 bot_* 工具和最多一个待提交动作。
''' 工具回调只做纯内存校验与记录，不写文件、不抛异常；最终由 ChatService 合并成一条回复写出。
''' </summary>
Public Class BotActionSession

    Private Shared ReadOnly JsonOptions As New JsonSerializerOptions With {
        .Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    }

    Private ReadOnly _lock As New Object()

    Public ReadOnly Property SourceEvent As BotEvent
    Public ReadOnly Property Tools As List(Of BotActionTool)
    Public Property PendingAction As BotReplyAction = Nothing
    Public Property ToolCalls As Integer = 0
    Public Property LastError As String = ""

    Public Sub New(ev As BotEvent)
        Me.New(ev, BotActionCatalog.BuildTools(ev))
    End Sub

    Public Sub New(ev As BotEvent, tools As List(Of BotActionTool))
        Me.SourceEvent = ev
        Me.Tools = If(tools, New List(Of BotActionTool)())
    End Sub

    Public ReadOnly Property HasPendingAction As Boolean
        Get
            Return PendingAction IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(PendingAction.Action)
        End Get
    End Property

    Public Function ToolNames() As String
        If Tools Is Nothing OrElse Tools.Count = 0 Then Return ""
        Dim names As New List(Of String)()
        For Each t As BotActionTool In Tools
            If t IsNot Nothing AndAlso t.Definition IsNot Nothing Then names.Add(t.Definition.name)
        Next
        Return String.Join(", ", names.ToArray())
    End Function

    ''' <summary>
    ''' LLMClient.AddFunction 的同步工具回调。始终返回 JSON 字符串，不抛出异常。
    ''' </summary>
    Public Function Invoke(tool As BotActionTool, fc As FunctionCall) As String
        Try
            SyncLock _lock
                ToolCalls += 1
                If tool Is Nothing OrElse String.IsNullOrWhiteSpace(tool.Action) Then
                    LastError = "未知工具"
                    Return ErrorJson("unknown_tool", LastError)
                End If
                If PendingAction IsNot Nothing Then
                    LastError = "本次回复已经有一个待执行动作，一条回复最多一个动作"
                    Log.Info($"工具 {tool.Action} 被拒绝：{LastError}")
                    Return ErrorJson("already_action", LastError)
                End If

                Dim args As Dictionary(Of String, String) = If(fc Is Nothing, Nothing, fc.arguments)
                Dim req As BotReplyAction = Nothing
                Dim err As String = ""
                If Not BotActionCatalog.TryBuildAction(SourceEvent, tool.Action, args, req, err) Then
                    LastError = err
                    Log.Info($"工具 {tool.Action} 参数被拒绝：{err}")
                    Return ErrorJson("invalid_argument", err)
                End If

                PendingAction = req
                LastError = ""
                Log.Info($"工具 {tool.Action} 已记录待提交动作：{req.Describe()}")
                Return SuccessJson(req)
            End SyncLock
        Catch ex As Exception
            LastError = $"{ex.GetType().Name}: {ex.Message}"
            Log.Info($"工具回调异常：{LastError}")
            Return ErrorJson("exception", LastError)
        End Try
    End Function

    Private Shared Function SuccessJson(req As BotReplyAction) As String
        Dim d As New Dictionary(Of String, Object) From {
            {"ok", True},
            {"queued", True},
            {"action", req.Action},
            {"summary", req.Describe()},
            {"note", "动作已记录，将在最终回复中提交，请不要再次调用动作工具；继续输出一句符合该动作的最终台词。"}
        }
        Return JsonSerializer.Serialize(d, JsonOptions)
    End Function

    Private Shared Function ErrorJson(code As String, message As String) As String
        Dim d As New Dictionary(Of String, Object) From {
            {"ok", False},
            {"error", If(message, "工具调用被拒绝")},
            {"code", code}
        }
        Return JsonSerializer.Serialize(d, JsonOptions)
    End Function

End Class
