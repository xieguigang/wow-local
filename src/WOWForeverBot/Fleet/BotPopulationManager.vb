Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.Linq
Imports System.Text.Json
Imports WOWForeverBot.Core
Imports WOWForeverBot.Database

Namespace WOWForeverBot.Fleet

    Public Enum PopulationShape
        MaxHeavy
        Pyramid
        Bell
        Flat
    End Enum

    Public NotInheritable Class PopulationBucket
        Public Property LevelLo As Byte
        Public Property LevelHi As Byte
        Public Property AllianceTarget As UInteger
        Public Property HordeTarget As UInteger
        Public Property AllianceActual As UInteger
        Public Property HordeActual As UInteger
    End Class

    Public NotInheritable Class PopulationSnapshot
        Public Property TotalTarget As UInteger
        Public Property TotalActual As UInteger
        Public Property LevelCap As Byte = 60
        Public Property Shape As PopulationShape = PopulationShape.Pyramid
        Public Property Buckets As New List(Of PopulationBucket)()
    End Class

    ''' <summary>
    ''' Port of Fleet/BotPopulationManager.h's shape/reconcile surface.
    ''' The C++ manager drives logins, JIT creation and logout in the world;
    ''' this port computes the same per-bucket targets from the DB curve and
    ''' reports the login/logout plan instead of manufacturing client packets.
    ''' </summary>
    Public NotInheritable Class BotPopulationManager

        Private ReadOnly _db As MySqlGateway
        Private ReadOnly _cfg As AppConfig
        Private _targetRows As New List(Of String())()
        Private _lastTickMs As UInteger
        Private _lastPlan As String = "not reconciled"

        Public Sub New(db As MySqlGateway, cfg As AppConfig)
            _db = db
            _cfg = cfg
        End Sub

        Public ReadOnly Property LastPlan As String
            Get
                Return _lastPlan
            End Get
        End Property

        Public ReadOnly Property LastTickMs As UInteger
            Get
                Return _lastTickMs
            End Get
        End Property

        Public Sub LoadTargets()
            _targetRows = _db.Query(
                "SELECT target_id, realm_id, effective_at, total_target, floor, ceiling, horde_pct, payload_json " &
                "FROM playerbot_v2_population_target ORDER BY effective_at DESC LIMIT 1", _cfg.CharactersDatabase)
        End Sub

        Public Function MsUntilNextReconcile(nowMs As UInteger) As UInteger
            Dim interval As UInteger = CType(Math.Max(1, _cfg.PopulationTickSec) * 1000, UInteger)
            Dim elapsed As UInteger = If(nowMs >= _lastTickMs, nowMs - _lastTickMs, 0UI)
            Return If(elapsed >= interval, 0UI, interval - elapsed)
        End Function

        Private Shared Function ReadUInt(row As String(), i As Integer, fallback As UInteger) As UInteger
            Dim v As UInteger = 0
            If i < row.Length AndAlso UInteger.TryParse(row(i), v) Then Return v
            Return fallback
        End Function

        Private Shared Function ShapeFromJson(json As String) As PopulationShape
            If String.IsNullOrWhiteSpace(json) Then Return PopulationShape.Pyramid
            Try
                Using doc As JsonDocument = JsonDocument.Parse(json)
                    Dim prop As JsonElement = Nothing
                    Dim name As String = ""
                    If doc.RootElement.TryGetProperty("shape", prop) OrElse
                       doc.RootElement.TryGetProperty("Shape", prop) Then
                        name = prop.GetString()
                    End If
                    Select Case If(name, "").ToLowerInvariant()
                        Case "maxheavy", "max_heavy" : Return PopulationShape.MaxHeavy
                        Case "bell" : Return PopulationShape.Bell
                        Case "flat" : Return PopulationShape.Flat
                        Case Else : Return PopulationShape.Pyramid
                    End Select
                End Using
            Catch
                Return PopulationShape.Pyramid
            End Try
        End Function

        Public Function Snapshot(registry As BotRegistry) As PopulationSnapshot
            Dim snap As New PopulationSnapshot()
            Dim hordePct As UInteger = 50UI
            If _targetRows.Count > 0 Then
                Dim row As String() = _targetRows(0)
                snap.TotalTarget = ReadUInt(row, 3, 0UI)
                Dim floorValue As UInteger = ReadUInt(row, 4, 0UI)
                Dim ceiling As UInteger = ReadUInt(row, 5, 0UI)
                If ceiling > 0 Then snap.TotalTarget = Math.Min(Math.Max(snap.TotalTarget, floorValue), ceiling)
                hordePct = Math.Min(100UI, ReadUInt(row, 6, 50UI))
                snap.Shape = ShapeFromJson(If(row.Length > 7, row(7), ""))
            End If

            Const bucketCount As Integer = 6
            Dim weights(bucketCount - 1) As Double
            For i As Integer = 0 To bucketCount - 1
                Select Case snap.Shape
                    Case PopulationShape.Flat : weights(i) = 1.0
                    Case PopulationShape.MaxHeavy : weights(i) = i + 1
                    Case PopulationShape.Bell : weights(i) = 1.0 + Math.Sin((i + 0.5) * Math.PI / bucketCount) * 2.0
                    Case Else : weights(i) = bucketCount - i
                End Select
            Next
            Dim weightSum As Double = weights.Sum()
            For i As Integer = 0 To bucketCount - 1
                Dim lo As Byte = CType(i * 10 + 1, Byte)
                Dim hi As Byte = CType((i + 1) * 10, Byte)
                Dim target As UInteger = CType(Math.Round(snap.TotalTarget * weights(i) / weightSum), UInteger)
                snap.Buckets.Add(New PopulationBucket() With {
                    .LevelLo = lo, .LevelHi = hi,
                    .AllianceTarget = CType(Math.Round(target * (100 - hordePct) / 100.0), UInteger),
                    .HordeTarget = CType(Math.Round(target * hordePct / 100.0), UInteger)
                })
            Next

            For Each entry As BotRegistry.Entry In registry.All()
                If entry.Level = 0 Then Continue For
                Dim idx As Integer = Math.Min(bucketCount - 1, (entry.Level - 1) \ 10)
                Dim bucket As PopulationBucket = snap.Buckets(idx)
                If entry.SpawnState <> SpawnState.Active Then Continue For
                If IsAlliance(entry.Race) Then
                    bucket.AllianceActual += 1UI
                Else
                    bucket.HordeActual += 1UI
                End If
                snap.TotalActual += 1UI
            Next
            Return snap
        End Function

        Public Function OnWorldTick(nowMs As UInteger, registry As BotRegistry) As String
            If MsUntilNextReconcile(nowMs) <> 0 Then Return _lastPlan
            Return ForceReconcile(nowMs, registry)
        End Function

        Public Function ForceReconcile(nowMs As UInteger, registry As BotRegistry) As String
            _lastTickMs = nowMs
            Dim snap As PopulationSnapshot = Snapshot(registry)
            Dim loginNeed As UInteger = 0UI
            Dim logoutNeed As UInteger = 0UI
            For Each b As PopulationBucket In snap.Buckets
                If b.AllianceActual < b.AllianceTarget Then loginNeed += b.AllianceTarget - b.AllianceActual Else logoutNeed += b.AllianceActual - b.AllianceTarget
                If b.HordeActual < b.HordeTarget Then loginNeed += b.HordeTarget - b.HordeActual Else logoutNeed += b.HordeActual - b.HordeTarget
            Next
            _lastPlan = $"target={snap.TotalTarget} actual={snap.TotalActual} shape={snap.Shape} login={loginNeed} logout={logoutNeed}"
            Return _lastPlan
        End Function

        Private Shared Function IsAlliance(race As Byte) As Boolean
            Select Case race
                Case 1, 3, 4, 7, 11, 12, 14 : Return True
                Case Else : Return False
            End Select
        End Function

    End Class

End Namespace
