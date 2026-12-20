Imports System
Imports System.Collections.Generic
Imports System.IO
Imports MySql.Data.MySqlClient

Namespace WOWForeverBot

    ''' <summary>
    ''' Reads the INI file that replaces the C++ module's playerbot.conf defaults.
    ''' </summary>
    Public NotInheritable Class AppConfig

        Public Property Hostname As String = "127.0.0.1"
        Public Property Port As Integer = 3307
        Public Property Username As String = "trinity"
        Public Property Password As String = ""
        Public Property CharactersDatabase As String = "characters"
        Public Property AuthDatabase As String = "auth"
        Public Property SharedDatabase As String = "playerbot"
        Public Property MigrationSqlDirectory As String = ""

        Public Property PopulationTickSec As Integer = 60
        Public Property HireMode As Byte = 0
        Public Property HireUpkeepPct As UInteger = 25
        Public Property ChatterChanceScale As Single = 1.0F

        Public Property AuthEnable As Boolean = True
        Public Property AuthBindAddress As String = "0.0.0.0"
        Public Property AuthPort As Integer = 3724
        Public Property BnetAuthEnable As Boolean = True
        Public Property BnetAuthPort As Integer = 1119
        Public Property BnetAuthBindAddress As String = "127.0.0.1"
        Public Property BnetChainPem As String = ""
        Public Property BnetKeyPem As String = ""

        Public Property BridgeEnable As Boolean = True
        Public Property ActionsEnable As Boolean = False
        Public Property BridgeFolder As String = "BotBridge"
        Public Property ReadMs As Integer = 200
        Public Property RotateMB As Integer = 16
        Public Property KeepDays As Integer = 7
        Public Property MaxEventsPerSec As UInteger = 30
        Public Property EventCooldownSec As UInteger = 300
        Public Property ReplyMaxAgeSec As UInteger = 60
        Public Property ClientTimeoutSec As UInteger = 120
        Public Property MaxLineBytes As Integer = 255
        Public Property BotLineGapMs As Integer = 8000

        Public Property BotsEnable As Boolean = True
        Public Property WorldEnable As Boolean = False
        Public Property TickMs As Integer = 100

        Public Function Clone() As AppConfig
            Return CType(Me.MemberwiseClone(), AppConfig)
        End Function

        ''' <summary>
        ''' Resolves configs/WOWForeverBot.ini from the output directory by
        ''' walking up to the repository root (src/ and test/ can both use it).
        ''' </summary>
        Public Shared Function FindConfigPath(startDir As String) As String
            Dim dir As String = startDir
            While Not String.IsNullOrEmpty(dir)
                Dim candidate As String = Path.Combine(dir, "configs", "WOWForeverBot.ini")
                If File.Exists(candidate) Then Return candidate
                candidate = Path.Combine(dir, "WOWForeverBot.ini")
                If File.Exists(candidate) Then Return candidate
                Dim parent As DirectoryInfo = Directory.GetParent(dir)
                If parent Is Nothing Then Exit While
                dir = parent.FullName
            End While
            Return Path.Combine(startDir, "WOWForeverBot.ini")
        End Function

        Public Function ConnectionString(Optional database As String = Nothing) As String
            Dim b As New MySqlConnectionStringBuilder()
            b.Server = Hostname
            b.Port = CUInt(Port)
            b.UserID = Username
            b.Password = Password
            b.CharacterSet = "utf8mb4"
            b.ConnectionTimeout = 10
            b.DefaultCommandTimeout = 30
            If Not String.IsNullOrWhiteSpace(database) Then b.Database = database
            Return b.ConnectionString
        End Function

        Public Shared Function Load(path As String) As AppConfig
            Dim cfg As New AppConfig()
            If Not File.Exists(path) Then Return cfg

            Dim values As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
            Dim section As String = ""
            For Each raw As String In File.ReadAllLines(path)
                Dim line As String = raw.Trim()
                If line.Length = 0 OrElse line.StartsWith(";"c) OrElse line.StartsWith("#"c) Then Continue For
                If line.StartsWith("["c) AndAlso line.EndsWith("]"c) Then
                    section = line.Substring(1, line.Length - 2).Trim()
                    Continue For
                End If
                Dim eq As Integer = line.IndexOf("="c)
                If eq <= 0 Then Continue For
                Dim key As String = line.Substring(0, eq).Trim()
                If section.Length > 0 Then key = section & "." & key
                values(key) = line.Substring(eq + 1).Trim()
            Next

            cfg.Hostname = GetStr(values, "database.hostname", cfg.Hostname)
            cfg.Port = GetInt(values, "database.port", cfg.Port)
            cfg.Username = GetStr(values, "database.username", cfg.Username)
            cfg.Password = GetStr(values, "database.password", cfg.Password)
            cfg.CharactersDatabase = GetStr(values, "database.charactersdatabase", cfg.CharactersDatabase)
            cfg.AuthDatabase = GetStr(values, "database.authdatabase", cfg.AuthDatabase)
            cfg.SharedDatabase = GetStr(values, "database.shareddatabase", cfg.SharedDatabase)
            cfg.MigrationSqlDirectory = GetStr(values, "database.migrationsqldirectory", cfg.MigrationSqlDirectory)

            cfg.BridgeEnable = GetBool(values, "bridge.enable", cfg.BridgeEnable)
            cfg.ActionsEnable = GetBool(values, "bridge.actionsenable", cfg.ActionsEnable)
            cfg.BridgeFolder = GetStr(values, "bridge.folder", cfg.BridgeFolder)
            cfg.ReadMs = GetInt(values, "bridge.readms", cfg.ReadMs)
            cfg.RotateMB = GetInt(values, "bridge.rotatemb", cfg.RotateMB)
            cfg.KeepDays = GetInt(values, "bridge.keepdays", cfg.KeepDays)
            cfg.MaxEventsPerSec = CType(GetUInt(values, "bridge.maxeventspersec", cfg.MaxEventsPerSec), UInteger)
            cfg.EventCooldownSec = CType(GetUInt(values, "bridge.eventcooldownsec", cfg.EventCooldownSec), UInteger)
            cfg.ReplyMaxAgeSec = CType(GetUInt(values, "bridge.replymaxagesec", cfg.ReplyMaxAgeSec), UInteger)
            cfg.ClientTimeoutSec = CType(GetUInt(values, "bridge.clienttimeoutsec", cfg.ClientTimeoutSec), UInteger)
            cfg.MaxLineBytes = GetInt(values, "bridge.maxlinebytes", cfg.MaxLineBytes)
            cfg.BotLineGapMs = GetInt(values, "bridge.botlinegapms", cfg.BotLineGapMs)

            cfg.BotsEnable = GetBool(values, "bots.enable", cfg.BotsEnable)
            cfg.WorldEnable = GetBool(values, "bots.worldenable", cfg.WorldEnable)
            cfg.TickMs = GetInt(values, "bots.tickms", cfg.TickMs)

            cfg.PopulationTickSec = GetInt(values, "fleet.populationticksec", cfg.PopulationTickSec)
            cfg.HireMode = CType(GetInt(values, "hire.mode", CInt(cfg.HireMode)), Byte)
            cfg.HireUpkeepPct = CType(GetUInt(values, "hire.upkeeppct", cfg.HireUpkeepPct), UInteger)
            cfg.ChatterChanceScale = GetFloat(values, "chatter.chancescale", cfg.ChatterChanceScale)

            cfg.AuthEnable = GetBool(values, "auth.enable", cfg.AuthEnable)
            cfg.AuthBindAddress = GetStr(values, "auth.bindaddress", cfg.AuthBindAddress)
            cfg.AuthPort = GetInt(values, "auth.port", cfg.AuthPort)
            cfg.BnetAuthEnable = GetBool(values, "auth.bnetenable", cfg.BnetAuthEnable)
            cfg.BnetAuthPort = GetInt(values, "auth.bnetport", cfg.BnetAuthPort)
            cfg.BnetAuthBindAddress = GetStr(values, "auth.bnetbindaddress", cfg.BnetAuthBindAddress)
            cfg.BnetChainPem = GetStr(values, "auth.chainpem", cfg.BnetChainPem)
            cfg.BnetKeyPem = GetStr(values, "auth.keypem", cfg.BnetKeyPem)
            Return cfg
        End Function

        Private Shared Function GetStr(values As Dictionary(Of String, String), key As String, fallback As String) As String
            Dim v As String = Nothing
            If values.TryGetValue(key, v) AndAlso v.Length > 0 Then Return v.Trim(""""c)
            Return fallback
        End Function

        Private Shared Function GetBool(values As Dictionary(Of String, String), key As String, fallback As Boolean) As Boolean
            Dim v As String = Nothing
            Dim parsed As Boolean = False
            If Not values.TryGetValue(key, v) Then Return fallback
            If Boolean.TryParse(v, parsed) Then Return parsed
            If v = "1" Then Return True
            If v = "0" Then Return False
            Return fallback
        End Function

        Private Shared Function GetInt(values As Dictionary(Of String, String), key As String, fallback As Integer) As Integer
            Dim v As String = Nothing
            Dim n As Integer = 0
            If values.TryGetValue(key, v) AndAlso Integer.TryParse(v, n) Then Return n
            Return fallback
        End Function

        Private Shared Function GetUInt(values As Dictionary(Of String, String), key As String, fallback As UInteger) As UInteger
            Dim v As String = Nothing
            Dim n As UInteger = 0
            If values.TryGetValue(key, v) AndAlso UInteger.TryParse(v, n) Then Return n
            Return fallback
        End Function

        Private Shared Function GetFloat(values As Dictionary(Of String, String), key As String, fallback As Single) As Single
            Dim v As String = Nothing
            Dim n As Single = 0
            If values.TryGetValue(key, v) AndAlso Single.TryParse(v, Globalization.NumberStyles.Float,
                                                                  Globalization.CultureInfo.InvariantCulture, n) Then Return n
            Return fallback
        End Function

    End Class

End Namespace
