Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Security.Cryptography
Imports System.Text
Imports WOWForeverBot.Database

Namespace WOWForeverBot.Persistence

    Public Enum MigrationTarget
        Characters
        [Shared]
    End Enum

    Public NotInheritable Class MigrationPlanItem
        Public Property Version As Integer
        Public Property Target As MigrationTarget
        Public Property File As String = ""
        Public Property StatementCount As Integer
        Public Property Applied As Boolean
    End Class

    ''' <summary>
    ''' Port of Persistence/PlayerbotMigrationMgr: per-target ledger,
    ''' -- @target: directives and {SHARED} substitution. Applying migrations
    ''' is explicit; Load/serve never writes to the schema.
    ''' </summary>
    Public NotInheritable Class MigrationManager

        Private ReadOnly _db As MySqlGateway
        Private ReadOnly _cfg As AppConfig

        Public Sub New(db As MySqlGateway, cfg As AppConfig)
            _db = db
            _cfg = cfg
        End Sub

        Public Function VersionTable(target As MigrationTarget) As String
            Return If(target = MigrationTarget.Shared,
                      "`" & _cfg.SharedDatabase & "`.playerbot_v2_schema_version",
                      "playerbot_v2_schema_version")
        End Function

        Public Function AppliedVersions(target As MigrationTarget) As HashSet(Of Integer)
            Dim result As New HashSet(Of Integer)()
            Try
                For Each row As String() In _db.Query("SELECT version FROM " & VersionTable(target), _cfg.CharactersDatabase)
                    Dim v As Integer = 0
                    If row.Length > 0 AndAlso Integer.TryParse(row(0), v) Then result.Add(v)
                Next
            Catch
                ' No ledger table yet: treat as no migrations applied.
            End Try
            Return result
        End Function

        Public Function Status() As Dictionary(Of MigrationTarget, HashSet(Of Integer))
            Return New Dictionary(Of MigrationTarget, HashSet(Of Integer)) From {
                {MigrationTarget.Characters, AppliedVersions(MigrationTarget.Characters)},
                {MigrationTarget.Shared, AppliedVersions(MigrationTarget.Shared)}
            }
        End Function

        Public Shared Function ParseTarget(line As String, ByRef target As MigrationTarget) As Boolean
            Dim s As String = If(line, "")
            Dim at As Integer = s.IndexOf("@target:", StringComparison.OrdinalIgnoreCase)
            If at < 0 Then Return False
            Dim value As String = s.Substring(at + 8).Trim().ToLowerInvariant()
            If value = "shared" Then
                target = MigrationTarget.Shared
                Return True
            End If
            If value = "characters" Then
                target = MigrationTarget.Characters
                Return True
            End If
            Return False
        End Function

        Public Function SubstituteShared(sql As String) As String
            Return If(sql, "").Replace("{SHARED}", "`" & _cfg.SharedDatabase & "`")
        End Function

        Private NotInheritable Class ParsedFile
            Public Property Version As Integer
            Public Property Target As MigrationTarget = MigrationTarget.Characters
            Public Property Statements As New List(Of String)()
            Public Property Path As String = ""
        End Class

        Private Shared Function ParseFile(path As String) As ParsedFile
            Dim name As String = System.IO.Path.GetFileName(path)
            Dim digits As String = New String(name.TakeWhile(Function(c) Char.IsDigit(c)).ToArray())
            Dim version As Integer = 0
            Integer.TryParse(digits, version)

            Dim parsed As New ParsedFile() With {.Version = version, .Path = path}
            Dim sb As New StringBuilder()
            For Each raw As String In File.ReadAllLines(path)
                Dim line As String = raw.TrimEnd()
                Dim directive As MigrationTarget = parsed.Target
                If ParseTarget(line, directive) Then
                    parsed.Target = directive
                    Continue For
                End If
                If line.TrimStart().StartsWith("--", StringComparison.Ordinal) Then Continue For
                sb.AppendLine(line)
                If line.EndsWith(";", StringComparison.Ordinal) Then
                    Dim stmt As String = sb.ToString().Trim()
                    If stmt.Length > 0 Then parsed.Statements.Add(stmt)
                    sb.Clear()
                End If
            Next
            Return parsed
        End Function

        ''' <summary>Read-only plan: which versions are missing on each ledger.</summary>
        Public Function Plan(sqlDirectory As String) As List(Of MigrationPlanItem)
            Dim result As New List(Of MigrationPlanItem)()
            If Not Directory.Exists(sqlDirectory) Then Return result
            Dim applied As Dictionary(Of MigrationTarget, HashSet(Of Integer)) = Status()
            For Each path As String In Directory.EnumerateFiles(sqlDirectory, "*.sql").OrderBy(Function(p) p)
                Dim parsed As ParsedFile = ParseFile(path)
                If parsed.Version = 0 Then Continue For
                result.Add(New MigrationPlanItem() With {
                    .Version = parsed.Version,
                    .Target = parsed.Target,
                    .File = System.IO.Path.GetFileName(path),
                    .StatementCount = parsed.Statements.Count,
                    .Applied = applied(parsed.Target).Contains(parsed.Version)
                })
            Next
            Return result
        End Function

        ''' <summary>
        ''' Applies only missing versions. Never called by Load or Serve; an
        ''' operator must invoke this explicitly with a backup in place.
        ''' </summary>
        Public Function ApplyMissing(sqlDirectory As String) As List(Of String)
            Dim log As New List(Of String)()
            If Not Directory.Exists(sqlDirectory) Then
                log.Add("SQL directory not found: " & sqlDirectory)
                Return log
            End If

            For Each target As MigrationTarget In {MigrationTarget.Characters, MigrationTarget.Shared}
                Dim table As String = VersionTable(target)
                _db.Execute("CREATE TABLE IF NOT EXISTS " & table &
                            " (version INT UNSIGNED NOT NULL PRIMARY KEY, applied_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP, sha256 CHAR(64) NOT NULL)" &
                            " ENGINE=InnoDB DEFAULT CHARSET=utf8mb4", _cfg.CharactersDatabase)
            Next

            For Each item As MigrationPlanItem In Plan(sqlDirectory)
                If item.Applied Then Continue For
                Dim parsed As ParsedFile = ParseFile(System.IO.Path.Combine(sqlDirectory, item.File))
                Dim appliedHere As Integer = 0
                For Each stmt As String In parsed.Statements
                    If stmt.IndexOf("playerbot_v2_schema_version", StringComparison.OrdinalIgnoreCase) >= 0 Then Continue For
                    _db.Execute(SubstituteShared(stmt), _cfg.CharactersDatabase)
                    appliedHere += 1
                Next
                Dim hash As String = ""
                Using sha As SHA256 = SHA256.Create()
                    hash = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(parsed.Path))).Replace("-", "").ToLowerInvariant()
                End Using
                _db.Execute("INSERT INTO " & VersionTable(parsed.Target) & " (version, sha256) VALUES (" &
                            parsed.Version.ToString(CultureInfo.InvariantCulture) & ",'" & hash & "')", _cfg.CharactersDatabase)
                log.Add($"applied {item.File} to {parsed.Target} ({appliedHere} statements)")
            Next
            Return log
        End Function

    End Class

End Namespace
