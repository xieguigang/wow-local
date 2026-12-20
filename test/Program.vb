Imports System
Imports System.IO
Imports test.WOWForeverBot
Imports WOWForeverBot

Module Program

    Function Main(args As String()) As Integer
        Dim configPath As String = AppConfig.FindConfigPath(AppContext.BaseDirectory)
        Dim reportPath As String = Path.Combine(AppContext.BaseDirectory, "TestReport.json")

        For i As Integer = 0 To args.Length - 1
            If args(i).Equals("--config", StringComparison.OrdinalIgnoreCase) AndAlso i + 1 < args.Length Then
                configPath = args(i + 1)
            ElseIf args(i).Equals("--report", StringComparison.OrdinalIgnoreCase) AndAlso i + 1 < args.Length Then
                reportPath = args(i + 1)
            End If
        Next

        If Not File.Exists(configPath) Then
            Console.Error.WriteLine($"Configuration not found: {configPath}")
            Return 2
        End If

        Console.WriteLine($"Config: {configPath}")
        Return TestRunner.Run(AppConfig.Load(configPath), reportPath)
    End Function

End Module
