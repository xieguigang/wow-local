Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Text
Imports System.Text.Json

Namespace ApplicationServices.Debugging

    Public Enum DebugAuditEventKind
        Check
        Assertion
        Info
    End Enum

    Public NotInheritable Class DebugAuditEvent
        Public Property Kind As DebugAuditEventKind
        Public Property Message As String = ""
        Public Property Expression As String = ""
        Public Property Time As DateTime = DateTime.UtcNow
        Public Property Passed As Boolean
    End Class

    ''' <summary>
    ''' Lightweight port of the DebugAudit module at
    ''' G:\GCModeller\src\runtime\sciBASIC#\Microsoft.VisualBasic.Core\src\ApplicationServices\Debugger\DebugAudit.vb
    ''' (the same namespace and Check/Test/AreEqual/SaveReport API), used by
    ''' console test programs to record results and emit a report.
    ''' </summary>
    Public Module DebugAudit

        Private ReadOnly _records As New List(Of DebugAuditEvent)()
        Private ReadOnly _captures As New Dictionary(Of String, Object)()
        Private _failures As Integer

        Public Property MaxEvents As Integer = 256
        Public Property ThrowOnFailure As Boolean = False

        Public ReadOnly Property FailureCount As Integer
            Get
                Return _failures
            End Get
        End Property

        Public ReadOnly Property Records As DebugAuditEvent()
            Get
                Return _records.ToArray()
            End Get
        End Property

        Public ReadOnly Property LastFailure As DebugAuditEvent
            Get
                For i As Integer = _records.Count - 1 To 0 Step -1
                    If Not _records(i).Passed Then Return _records(i)
                Next
                Return Nothing
            End Get
        End Property

        Public Sub Reset()
            _records.Clear()
            _captures.Clear()
            _failures = 0
        End Sub

        Public Sub Capture(name As String, value As Object)
            _captures(name) = value
        End Sub

        Public Function GetCaptures() As Dictionary(Of String, Object)
            Return New Dictionary(Of String, Object)(_captures)
        End Function

        Private Sub Add(kind As DebugAuditEventKind, passed As Boolean, message As String, expression As String)
            If _records.Count >= MaxEvents Then _records.RemoveAt(0)
            _records.Add(New DebugAuditEvent() With {
                .Kind = kind, .Passed = passed, .Message = If(message, ""),
                .Expression = If(expression, ""), .Time = DateTime.UtcNow
            })
            If Not passed Then
                _failures += 1
                Console.WriteLine("FAIL: " & If(message, expression))
                If ThrowOnFailure Then Throw New InvalidOperationException(If(message, expression))
            End If
        End Sub

        Public Function Check(condition As Boolean, Optional message As String = Nothing,
                              Optional expression As String = Nothing, Optional frame As String = Nothing) As Boolean
            Add(DebugAuditEventKind.Check, condition, message, If(expression, message))
            Return condition
        End Function

        Public Function Test(condition As Boolean, Optional message As String = Nothing,
                             Optional expression As String = Nothing) As Boolean
            Return Check(condition, message, expression)
        End Function

        Public Function Require(condition As Boolean, Optional message As String = Nothing) As Boolean
            Dim ok As Boolean = Check(condition, message)
            If Not ok Then Throw New InvalidOperationException(If(message, "assertion failed"))
            Return ok
        End Function

        Public Function AreEqual(Of T)(expected As T, actual As T, Optional message As String = Nothing) As Boolean
            Dim ok As Boolean = EqualityComparer(Of T).Default.Equals(expected, actual)
            Return Check(ok, If(message, $"expected {ValueText(expected)}, got {ValueText(actual)}"),
                         $"{ValueText(expected)} == {ValueText(actual)}")
        End Function

        Public Function ValueText(value As Object) As String
            If value Is Nothing Then Return "<null>"
            Dim s As String = Convert.ToString(value, CultureInfo.InvariantCulture)
            Return If(s.Length > 512, s.Substring(0, 512) & "...", s)
        End Function

        Public Function Dump(Optional includeRecords As Boolean = True) As String
            Dim sb As New StringBuilder()
            sb.AppendLine($"DebugAudit: {_records.Count} records, {_failures} failure(s)")
            If includeRecords Then
                For Each r As DebugAuditEvent In _records
                    sb.AppendLine($"  [{r.Time:O}] {(If(r.Passed, "PASS", "FAIL"))} {r.Message} {r.Expression}")
                Next
            End If
            Return sb.ToString()
        End Function

        Public Function ToJson(Optional indent As Boolean = True) As String
            Dim report As New Dictionary(Of String, Object)() From {
                {"time", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)},
                {"records", _records},
                {"captures", _captures},
                {"failures", _failures}
            }
            Return JsonSerializer.Serialize(report, New JsonSerializerOptions With {.WriteIndented = indent})
        End Function

        Public Sub SaveReport(path As String)
            File.WriteAllText(path, ToJson(True), New UTF8Encoding(False))
        End Sub

        Public Sub Mark(name As String, Optional message As String = Nothing)
            _records.Add(New DebugAuditEvent() With {
                .Kind = DebugAuditEventKind.Info, .Passed = True,
                .Message = If(message, name), .Expression = name, .Time = DateTime.UtcNow
            })
        End Sub

    End Module

End Namespace
