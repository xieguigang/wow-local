Imports System

Namespace WOWForeverBot.Core

    ' Ported from Bot/BotTypes.h — numeric values are equality-only in C++,
    ' but keeping the same order makes diagnostics comparable.
    Public Enum ActivityTier As Byte
        Combat = 0
        Active = 1
        Cruise = 2
        Idle = 3
        Hibernate = 4
    End Enum

    Public Enum BotState As Byte
        LoggingIn = 0
        Idle = 1
        Travelling = 2
        Questing = 3
        InCombat = 4
        Looting = 5
        Dead = 6
        Resurrecting = 7
        LoggingOut = 8
        AtVendor = 9
        AtMailbox = 10
        AtAuctionHouse = 11
        InGroup = 12
        InInstance = 13
        Decorating = 14
    End Enum

    Public Enum Role As Byte
        Tank = 0
        Healer = 1
        Dps = 2
        Unknown = 3
    End Enum

    Public Enum SpawnState As Byte
        Warm = 0
        Spawning = 1
        Active = 2
        Despawning = 3
    End Enum

    Public Module BotTypes

        ' BotActivityTier.h: TickPeriodFor()
        Public Function TickPeriod(tier As ActivityTier) As Integer
            Select Case tier
                Case ActivityTier.Combat : Return 100
                Case ActivityTier.Active : Return 150
                Case ActivityTier.Cruise : Return 600
                Case ActivityTier.Idle : Return 500
                Case ActivityTier.Hibernate : Return 2000
                Case Else : Return 500
            End Select
        End Function

        Public Function IsPrimaryState(state As BotState) As Boolean
            Return state <= BotState.LoggingOut
        End Function

    End Module

    Public Structure IntentHistoryEntry
        Public TimestampMs As UInteger
        Public IntentKind As UInteger
        Public Result As Byte
        Public X As Single
        Public Y As Single
        Public Z As Single
    End Structure

End Namespace
