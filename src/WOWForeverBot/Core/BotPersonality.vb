Imports System

Namespace WOWForeverBot.Core

    Public Enum SkillTier As Byte
        Novice = 0
        Competent = 1
        Expert = 2
        Elite = 3
    End Enum

    Public Enum Verbosity As Byte
        Silent = 0
        Terse = 1
        Normal = 2
        Chatty = 3
        Roleplay = 4
    End Enum

    Public Enum Aggression As Byte
        Passive = 0
        Defensive = 1
        Normal = 2
        Aggressive = 3
    End Enum

    Public Enum RiskTolerance As Byte
        Cautious = 0
        Careful = 1
        Normal = 2
        Reckless = 3
    End Enum

    Public Enum Politeness As Byte
        Rude = 0
        Neutral = 1
        Polite = 2
    End Enum

    Public Enum Loyalty As Byte
        Flighty = 0
        Normal = 1
        Devoted = 2
    End Enum

    Public Module ActivityPref
        Public Const Solo As Byte = 1
        Public Const Group As Byte = 2
        Public Const Pvp As Byte = 4
        Public Const Profession As Byte = 8
        Public Const Social As Byte = 16
        Public Const Housing As Byte = 32
        Public Const All As Byte = 63
    End Module

    ''' <summary>Bot/BotPersonality.h — fields map 1:1 to playerbot_v2_personality.</summary>
    Public NotInheritable Class BotPersonality

        Public Property SkillTier As SkillTier = SkillTier.Competent
        Public Property Verbosity As Verbosity = Verbosity.Normal
        Public Property Aggression As Aggression = Aggression.Normal
        Public Property RiskTolerance As RiskTolerance = RiskTolerance.Normal
        Public Property Politeness As Politeness = Politeness.Neutral
        Public Property Loyalty As Loyalty = Loyalty.Normal
        Public Property ActivityPref As Byte = WOWForeverBot.Core.ActivityPref.All
        Public Property ResponseDelayMs As UShort = 300
        Public Property ResponseJitterMs As UShort = 100
        Public Property MistakeRate As Byte = 2

        Public Shared Function DefaultPersonality() As BotPersonality
            Return New BotPersonality()
        End Function

        ' BotPersonality.cpp: splitmix64 with one salt per dimension, so the
        ' same seed always produces the same personality after a restart.
        Private Shared Function Mix(seed As ULong, salt As ULong) As ULong
            Dim z As ULong = seed + salt + &H9E3779B97F4A7C15UL
            z = (z Xor (z >> 30)) * &HBF58476D1CE4E5B9UL
            z = (z Xor (z >> 27)) * &H94D049BB133111EBUL
            Return z Xor (z >> 31)
        End Function

        Private Shared Function PickPct(seed As ULong, salt As ULong) As UInteger
            Return CType(Mix(seed, salt) Mod 100UL, UInteger)
        End Function

        Public Shared Function RandomPersonality(seed As ULong) As BotPersonality
            Dim p As New BotPersonality()
            Dim r As UInteger = PickPct(seed, &H10AUL)
            p.Aggression = If(r < 5, Aggression.Passive,
                              If(r < 30, Aggression.Defensive,
                                 If(r < 80, Aggression.Normal, Aggression.Aggressive)))

            r = PickPct(seed, &H20AUL)
            p.RiskTolerance = If(r < 10, RiskTolerance.Cautious,
                                 If(r < 40, RiskTolerance.Careful,
                                    If(r < 80, RiskTolerance.Normal, RiskTolerance.Reckless)))

            r = PickPct(seed, &H30AUL)
            p.Verbosity = If(r < 5, Verbosity.Silent,
                             If(r < 20, Verbosity.Terse,
                                If(r < 80, Verbosity.Normal,
                                   If(r < 95, Verbosity.Chatty, Verbosity.Roleplay))))

            r = PickPct(seed, &H40AUL)
            p.Politeness = If(r < 10, Politeness.Rude, If(r < 80, Politeness.Neutral, Politeness.Polite))

            r = PickPct(seed, &H50AUL)
            p.Loyalty = If(r < 15, Loyalty.Flighty, If(r < 85, Loyalty.Normal, Loyalty.Devoted))

            r = PickPct(seed, &H60AUL)
            p.SkillTier = If(r < 15, SkillTier.Novice,
                             If(r < 75, SkillTier.Competent,
                                If(r < 95, SkillTier.Expert, SkillTier.Elite)))
            Return p
        End Function

    End Class

End Namespace
