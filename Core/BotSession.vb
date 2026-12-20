Imports System

Namespace WOWForeverBot.Core

    ''' <summary>
    ''' Port of BotActivityTier.h/.cpp and TickScheduler::set_tier: one
    ''' scheduler entry per bot, including the Idle→Hibernate ramp.
    ''' </summary>
    Public NotInheritable Class BotSession

        Public Const IdleRampToParked As Integer = 5

        Public Property Id As ULong
        Public Property State As BotState = BotState.LoggingIn
        Public Property Tier As ActivityTier = ActivityTier.Idle
        Public Property IdleStreak As Integer
        Public Property LastTickMs As UInteger
        Public Property NextSnapshotMs As UInteger

        Public Property IsAlive As Boolean = True
        Public Property InCombat As Boolean
        Public Property IsMoving As Boolean
        Public Property IsSwimming As Boolean
        Public Property IsGrouped As Boolean
        Public Property HasObjective As Boolean
        Public Property NearRealPlayer As Boolean
        Public Property IsOwned As Boolean
        Public Property IsCasting As Boolean
        Public Property IsPathBlocked As Boolean

        Public Sub New(id As ULong)
            Me.Id = id
        End Sub

        ' BotActivityTier.cpp: ClassifyTier()
        Public Function ClassifyTier() As ActivityTier
            If Not IsAlive Then Return ActivityTier.Idle
            If InCombat Then Return ActivityTier.Combat
            If IsMoving OrElse IsSwimming OrElse IsGrouped Then Return ActivityTier.Active

            ' Cruise is decided by the world-thread classifier (objective and
            ' no human nearby) before calling set_tier in the C++ module.
            If HasObjective AndAlso Not NearRealPlayer AndAlso Not IsPathBlocked AndAlso Not IsCasting Then
                Return ActivityTier.Cruise
            End If
            Return ActivityTier.Idle
        End Function

        ' TickScheduler.cpp: set_tier()
        Public Sub SetTier(classified As ActivityTier, nowMs As UInteger)
            Dim effective As ActivityTier = classified
            If classified = ActivityTier.Idle Then
                If IdleStreak < IdleRampToParked Then IdleStreak += 1
                If IdleStreak >= IdleRampToParked Then effective = ActivityTier.Hibernate
            Else
                IdleStreak = 0
            End If

            If Tier = effective Then Return
            Tier = effective
            NextSnapshotMs = nowMs  ' immediate re-evaluation on promotion
        End Sub

        Public Function Tick(nowMs As UInteger) As Boolean
            If nowMs < NextSnapshotMs Then Return False
            If nowMs - LastTickMs < CType(BotTypes.TickPeriod(Tier), UInteger) Then Return False
            LastTickMs = nowMs
            Return True
        End Function

    End Class

End Namespace
