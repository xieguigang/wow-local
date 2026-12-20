Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.Text.RegularExpressions
Imports WOWForeverBot.Bridge
Imports WOWForeverBot.Core

Namespace WOWForeverBot.Commands

    ''' <summary>Intent kinds recorded in the per-bot ring (BotRegistry.h).</summary>
    Public Enum IntentKind As UInteger
        [None] = 0
        Follow = 1
        Stay = 2
        [Resume] = 3
        Attack = 4
        Assist = 5
        Flee = 6
        MoveTo = 7
        AcceptQuest = 8
        TurnInQuest = 9
        DropQuest = 10
        ShareQuest = 11
        Unstuck = 12
        Sit = 13
        Stand = 14
        Mount = 15
        Dismount = 16
        Emote = 17
        CastSpell = 18
        Loot = 19
        Repair = 20
        SellJunk = 21
        Release = 22
        MountUp = 23
        Formation = 24
        Distance = 25
        Tactics = 26
    End Enum

    Public NotInheritable Class CommandResult
        Public Property Handled As Boolean
        Public Property Message As String = ""
        Public Property Intent As IntentKind = IntentKind.None
    End Class

    ''' <summary>
    ''' Contract of BotCommandParser.DispatchSingle and the game-state-free
    ''' part of BotBridgeFormat.ReadAction: normalized words become intents
    ''' pushed into the bot's queue.
    ''' </summary>
    Public Module CommandParser

        Public Function Dispatch(bot As BotRegistry.Entry, sender As String, senderAccount As UInteger,
                                 message As String) As CommandResult
            Dim result As New CommandResult()
            If bot Is Nothing OrElse message Is Nothing Then Return result

            Dim line As String = Regex.Replace(message.Trim(), "\s+", " ").ToLowerInvariant()
            If line.StartsWith("all:", StringComparison.Ordinal) Then line = line.Substring(4).TrimStart()

            If bot.OwnerAccountId <> 0 AndAlso senderAccount <> 0 AndAlso senderAccount <> bot.OwnerAccountId Then
                result.Handled = True
                result.Message = "Only " & bot.Name & "'s owner can order it."
                Return result
            End If

            Select Case line
                Case "follow", "come" : Return Done(result, IntentKind.Follow, "Following " & sender & ".")
                Case "stay", "hold" : Return Done(result, IntentKind.Stay, "Staying here.")
                Case "resume" : Return Done(result, IntentKind.Resume, "Back to what I was doing.")
                Case "attack" : Return Done(result, IntentKind.Attack, "Attacking.")
                Case "assist" : Return Done(result, IntentKind.Assist, "Assisting.")
                Case "flee", "disengage" : Return Done(result, IntentKind.Flee, "Fleeing.")
                Case "release" : Return Done(result, IntentKind.Release, "Releasing spirit.")
                Case "mount" : Return Done(result, IntentKind.Mount, "Mounting up.")
                Case "dismount" : Return Done(result, IntentKind.Dismount, "Dismounting.")
                Case "sit" : Return Done(result, IntentKind.Sit, "Sitting.")
                Case "stand" : Return Done(result, IntentKind.Stand, "Standing.")
                Case "buff" : Return Done(result, IntentKind.CastSpell, "Buffing.")
                Case "heal" : Return Done(result, IntentKind.CastSpell, "Healing.")
                Case "loot", "loot all" : Return Done(result, IntentKind.Loot, "Looting.")
                Case "repair" : Return Done(result, IntentKind.Repair, "Repairing.")
                Case "sell junk", "sell grey" : Return Done(result, IntentKind.SellJunk, "Selling junk.")
                Case "unstuck" : Return Done(result, IntentKind.Unstuck, "Trying to get unstuck.")
                Case "accept", "accept all" : Return Done(result, IntentKind.AcceptQuest, "Accepting quests.")
                Case "turn in", "turnin" : Return Done(result, IntentKind.TurnInQuest, "Turning in quests.")
                Case "share" : Return Done(result, IntentKind.ShareQuest, "Sharing quest.")
                Case "inventory", "stats", "gear" : Return Done(result, IntentKind.None, "I am ready.")
            End Select

            Dim m As Match = Nothing
            m = Regex.Match(line, "^(?:go to|goto|move to|walk to)\s+(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)")
            If m.Success Then
                Return Done(result, IntentKind.MoveTo, "On my way.",
                            Single.Parse(m.Groups(1).Value, NumberStyles.Float, CultureInfo.InvariantCulture),
                            Single.Parse(m.Groups(2).Value, NumberStyles.Float, CultureInfo.InvariantCulture))
            End If
            m = Regex.Match(line, "^(?:formation|spacing)\s+(\w+)")
            If m.Success Then Return Done(result, IntentKind.Formation, "Formation set to " & m.Groups(1).Value & ".")
            m = Regex.Match(line, "^(?:distance|follow distance)\s+(\d+(?:\.\d+)?)")
            If m.Success Then Return Done(result, IntentKind.Distance, "Follow distance set.")
            If line.StartsWith("tactics ", StringComparison.Ordinal) Then Return Done(result, IntentKind.Tactics, "Tactics saved.")
            Return result
        End Function

        Public Function ApplyAction(bot As BotRegistry.Entry, a As BridgeAction) As CommandResult
            Dim result As New CommandResult()
            If a Is Nothing OrElse a.Act = Act.None Then Return result
            Dim kind As IntentKind = IntentKind.None
            Select Case a.Act
                Case Act.Follow : kind = IntentKind.Follow
                Case Act.Stay : kind = IntentKind.Stay
                Case Act.Resume : kind = IntentKind.Resume
                Case Act.Attack : kind = IntentKind.Attack
                Case Act.Flee : kind = IntentKind.Flee
                Case Act.GoTo : kind = IntentKind.MoveTo
                Case Act.AcceptQuest : kind = IntentKind.AcceptQuest
                Case Act.TurnIn : kind = IntentKind.TurnInQuest
                Case Act.DropQuest : kind = IntentKind.DropQuest
                Case Act.ShareQuest : kind = IntentKind.ShareQuest
                Case Act.Unstuck : kind = IntentKind.Unstuck
                Case Act.Sit : kind = IntentKind.Sit
                Case Act.Stand : kind = IntentKind.Stand
                Case Act.Mount : kind = IntentKind.Mount
                Case Act.Dismount : kind = IntentKind.Dismount
                Case Act.Emote : kind = IntentKind.Emote
                Case Act.CastSpell : kind = IntentKind.CastSpell
                Case Act.OrderAct
                    Dim norm As String = "", why As String = ""
                    If Not BridgeProtocol.SafeOrder(a.Order, norm, why) Then
                        result.Handled = True
                        result.Message = why
                        Return result
                    End If
                    Return Dispatch(bot, "bridge", 0UI, norm)
                Case Act.TradeAct : kind = IntentKind.Follow
                Case Act.StepAct : kind = IntentKind.MoveTo
                Case Act.SignCharter : kind = IntentKind.None
            End Select
            result.Handled = True
            result.Intent = kind
            result.Message = BridgeProtocol.ActName(a.Act) & " accepted"
            Return result
        End Function

        Private Function Done(result As CommandResult, kind As IntentKind, message As String,
                              Optional x As Single = 0.0F, Optional y As Single = 0.0F) As CommandResult
            result.Handled = True
            result.Intent = kind
            result.Message = message
            Return result
        End Function

    End Module

End Namespace
