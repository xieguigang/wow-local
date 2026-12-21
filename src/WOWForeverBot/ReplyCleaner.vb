Imports System.Globalization
Imports System.Text
Imports System.Text.RegularExpressions

''' <summary>
''' 把模型输出清洗成可写进 replies.jsonl 的一句游戏聊天台词：
''' 去掉 think 块、只留首行、去掉名字前缀/引号、去掉 | 与控制字符/emoji、按 UTF-8 字节数截断。
''' </summary>
Public Module ReplyCleaner

    Private ReadOnly EdgeTrimChars As Char() = {
        """"c, "'"c, ChrW(&H201C), ChrW(&H201D), ChrW(&H2018), ChrW(&H2019),
        ChrW(&H300C), ChrW(&H300D), "*"c, "`"c
    }

    Public Function CleanReply(raw As String, botName As String, maxBytes As Integer) As String
        If String.IsNullOrWhiteSpace(raw) Then Return ""

        Dim s As String = raw.Replace(vbCrLf, vbLf).Replace(vbCr, vbLf)
        s = Regex.Replace(s, "<think>[\s\S]*?</think>", "", RegexOptions.IgnoreCase)

        ' 只取第一行非空文本
        Dim first As String = ""
        For Each ln As String In s.Split(ChrW(10))
            Dim t As String = ln.Trim()
            If t <> "" Then
                first = t
                Exit For
            End If
        Next
        s = first.Trim()

        s = s.Trim(EdgeTrimChars)
        s = StripSpeakerLabel(s, botName)

        s = s.Replace("|", " ").Replace("｜", " ")

        ' 去掉控制字符、非 BMP 字符（emoji 代理对）与常见不可显示符号
        Dim sb As New StringBuilder(s.Length)
        For Each ch As Char In s
            If ch = ChrW(9) Then
                sb.Append(" "c)
            ElseIf AscW(ch) >= 32 AndAlso AscW(ch) <> 127 AndAlso Not Char.IsSurrogate(ch) AndAlso Not Char.IsControl(ch) Then
                sb.Append(ch)
            End If
        Next
        s = Regex.Replace(sb.ToString(), "\s+", " ").Trim()
        s = s.Trim(EdgeTrimChars)
        If s.Length >= 2 AndAlso s.StartsWith("(") AndAlso s.EndsWith(")") AndAlso s.IndexOf(" "c) < 0 Then
            s = s.Trim("("c, ")"c)
        End If

        If maxBytes > 0 Then s = TrimToUtf8Bytes(s, maxBytes)
        Return s.Trim()
    End Function

    Private Function StripSpeakerLabel(s As String, botName As String) As String
        If String.IsNullOrEmpty(s) Then Return s
        Dim m As Match = Regex.Match(s, "^\s*(?:\[([^\]]{1,24})\]|([^:\s]{1,24}))\s*[:：]\s*(.+)$")
        If Not m.Success Then Return s
        Dim label As String = If(m.Groups(1).Success, m.Groups(1).Value, m.Groups(2).Value).Trim()
        Dim low As String = label.ToLowerInvariant()
        Dim isBotName As Boolean = Not String.IsNullOrEmpty(botName) AndAlso label.Equals(botName, StringComparison.OrdinalIgnoreCase)
        Dim isGeneric As Boolean = low = "say" OrElse low = "reply" OrElse low = "answer" OrElse low = "response" OrElse low = "回复" OrElse low = "回答" OrElse low = "回答："
        If isBotName OrElse isGeneric Then
            Return m.Groups(3).Value.Trim()
        End If
        Return s
    End Function

    Public Function TrimToUtf8Bytes(s As String, maxBytes As Integer) As String
        If String.IsNullOrEmpty(s) OrElse maxBytes <= 0 Then Return s
        Dim enc As New UTF8Encoding(False)
        If enc.GetByteCount(s) <= maxBytes Then Return s
        Dim info As New StringInfo(s)
        Dim sb As New StringBuilder()
        Dim used As Integer = 0
        For i As Integer = 0 To info.LengthInTextElements - 1
            Dim te As String = info.SubstringByTextElements(i, 1)
            Dim n As Integer = enc.GetByteCount(te)
            If used + n > maxBytes Then Exit For
            sb.Append(te)
            used += n
        Next
        Return sb.ToString().Trim()
    End Function

End Module
