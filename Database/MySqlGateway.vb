Imports System
Imports System.Collections.Generic
Imports MySql.Data.MySqlClient

Namespace WOWForeverBot.Database

    ''' <summary>
    ''' Thin MySQL gateway. The C++ module keeps one CharacterDatabase pool and
    ''' reaches static content with a qualified schema name; this port does the
    ''' same by passing an optional database to each statement.
    ''' </summary>
    Public NotInheritable Class MySqlGateway

        Private ReadOnly _config As AppConfig

        Public Sub New(config As AppConfig)
            If config Is Nothing Then Throw New ArgumentNullException(NameOf(config))
            _config = config
        End Sub

        Public Function Open(Optional database As String = Nothing) As MySqlConnection
            Dim c As New MySqlConnection(_config.ConnectionString(database))
            Try
                c.Open()
                Return c
            Catch
                c.Dispose()
                Throw
            End Try
        End Function

        Public Function ServerVersion() As String
            Using c As MySqlConnection = Open()
                Return c.ServerVersion
            End Using
        End Function

        Public Function ListDatabases() As List(Of String)
            Dim result As New List(Of String)()
            For Each row As String() In Query("SHOW DATABASES")
                If row.Length > 0 Then result.Add(row(0))
            Next
            Return result
        End Function

        Public Function ListTables(database As String) As List(Of String)
            Dim result As New List(Of String)()
            For Each row As String() In Query("SHOW TABLES", database)
                If row.Length > 0 Then result.Add(row(0))
            Next
            Return result
        End Function

        ''' <summary>Rows as string arrays; DBNull becomes an empty string.</summary>
        Public Function Query(sql As String, Optional database As String = Nothing) As List(Of String())
            Dim rows As New List(Of String())()
            Using c As MySqlConnection = Open(database)
                Using cmd As MySqlCommand = c.CreateCommand()
                    cmd.CommandText = sql
                    Using r As MySqlDataReader = cmd.ExecuteReader()
                        Do While r.Read()
                            Dim row(r.FieldCount - 1) As String
                            For i As Integer = 0 To r.FieldCount - 1
                                row(i) = If(r.IsDBNull(i), "", r.GetValue(i).ToString())
                            Next
                            rows.Add(row)
                        Loop
                    End Using
                End Using
            End Using
            Return rows
        End Function

        Public Function Execute(sql As String, Optional database As String = Nothing) As Integer
            Using c As MySqlConnection = Open(database)
                Using cmd As MySqlCommand = c.CreateCommand()
                    cmd.CommandText = sql
                    Return cmd.ExecuteNonQuery()
                End Using
            End Using
        End Function

        Public Function Scalar(sql As String, Optional database As String = Nothing) As String
            Using c As MySqlConnection = Open(database)
                Using cmd As MySqlCommand = c.CreateCommand()
                    cmd.CommandText = sql
                    Dim value As Object = cmd.ExecuteScalar()
                    Return If(value Is Nothing OrElse value Is DBNull.Value, "", value.ToString())
                End Using
            End Using
        End Function

    End Class

End Namespace
