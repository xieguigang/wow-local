Imports System
Imports System.IO
Imports System.Linq
Imports System.Net
Imports System.Net.Security
Imports System.Net.Sockets
Imports System.Security.Cryptography.X509Certificates
Imports System.Text
Imports System.Threading
Imports System.Threading.Tasks
Imports Microsoft.VisualBasic.Data.IO.Protobuf.Serialization
Imports WOWForeverBot.Database

Namespace WOWForeverBot.Auth

    ''' <summary>
    ''' bgs.protocol.Header (rpc_types.pb.h fields 1,2,3,5,6,9,11,13).
    ''' </summary>
    <ProtoContract(Name:="bgs.protocol.Header")>
    Public NotInheritable Class RpcHeader
        <ProtoMember(1)> Public Property ServiceId As UInteger
        <ProtoMember(2)> Public Property MethodId As UInteger
        <ProtoMember(3)> Public Property Token As UInteger
        <ProtoMember(5)> Public Property Size As UInteger
        <ProtoMember(6)> Public Property Status As UInteger
        <ProtoMember(9)> Public Property IsResponse As Boolean
        <ProtoMember(11, DataFormat:=ProtoDataFormat.Fixed32)> Public Property ServiceHash As UInteger
        <ProtoMember(13)> Public Property Ciid As String = ""
    End Class

    <ProtoContract(Name:="bgs.protocol.authentication.v1.LogonRequest")>
    Public NotInheritable Class BnetLogonRequest
        <ProtoMember(1)> Public Property Program As String = ""
        <ProtoMember(2)> Public Property Platform As String = ""
        <ProtoMember(3)> Public Property Locale As String = ""
        <ProtoMember(4)> Public Property Email As String = ""
        <ProtoMember(5)> Public Property Version As String = ""
        <ProtoMember(6)> Public Property ApplicationVersion As Integer
        <ProtoMember(7)> Public Property PublicComputer As Boolean
        <ProtoMember(10)> Public Property AllowLogonQueueNotifications As Boolean
        <ProtoMember(12)> Public Property CachedWebCredentials As Byte() = New Byte() {}
        <ProtoMember(14)> Public Property UserAgent As String = ""
        <ProtoMember(15)> Public Property DeviceId As String = ""
        <ProtoMember(16)> Public Property PhoneNumber As String = ""
        <ProtoMember(17)> Public Property AuthPlatform As String = ""
    End Class

    <ProtoContract(Name:="bgs.protocol.authentication.v1.LogonResult")>
    Public NotInheritable Class BnetLogonResult
        <ProtoMember(1, IsRequired:=True)> Public Property ErrorCode As UInteger
        <ProtoMember(4)> Public Property Email As String = ""
        <ProtoMember(7)> Public Property BattleTag As String = ""
        <ProtoMember(9)> Public Property SessionKey As Byte() = New Byte() {}
    End Class

    ''' <summary>
    ''' TLS + protobuf Battle.net RPC probe for the client's real logon port
    ''' (1119 in bnetserver.conf). Uses the sciBASIC# Protobuf toolkit for
    ''' header and LogonRequest/LogonResult serialization.
    ''' </summary>
    Public NotInheritable Class BnetAuthServer

        Public Const AuthenticationServiceHash As UInteger = &HFF5A6AC3UI
        Public Const AuthenticationServiceOriginalHash As UInteger = &HDECFC01UI
        Public Const MethodLogon As UInteger = 1UI
        Public Const MethodVerifyWebCredentials As UInteger = 7UI
        Public Const MethodGenerateWebCredentials As UInteger = 8UI

        Private ReadOnly _cfg As AppConfig
        Private ReadOnly _db As MySqlGateway
        Private _listener As TcpListener
        Private _running As Boolean

        Public Sub New(cfg As AppConfig)
            _cfg = cfg
            _db = New MySqlGateway(cfg)
        End Sub

        Public Sub Start()
            If Not _cfg.BnetAuthEnable Then Return
            If Not File.Exists(_cfg.BnetChainPem) OrElse Not File.Exists(_cfg.BnetKeyPem) Then
                Console.WriteLine("BnetAuth disabled: certificate files not found")
                Return
            End If
            Dim address As IPAddress = If(_cfg.BnetAuthBindAddress = "*" OrElse _cfg.BnetAuthBindAddress = "0.0.0.0",
                                          IPAddress.Any, IPAddress.Parse(_cfg.BnetAuthBindAddress))
            _listener = New TcpListener(address, _cfg.BnetAuthPort)
            _listener.Start()
            _running = True
            Console.WriteLine($"BnetAuth listening on {address}:{_cfg.BnetAuthPort} (TLS)")
            Dim ignored As Task = Task.Run(AddressOf AcceptLoop)
        End Sub

        Public Sub [Stop]()
            _running = False
            If _listener IsNot Nothing Then _listener.Stop()
        End Sub

        Private Async Function AcceptLoop() As Task
            Do While _running
                Try
                    Dim client As TcpClient = Await _listener.AcceptTcpClientAsync()
                    Dim ignored As Task = Task.Run(Sub() HandleClient(client))
                Catch ex As SocketException
                    If _running Then Console.WriteLine("BnetAuth accept error: " & ex.Message)
                    Exit Do
                End Try
            Loop
        End Function

        Private Sub HandleClient(client As TcpClient)
            Dim remote As String = client.Client.RemoteEndPoint.ToString()
            Console.WriteLine($"bnet: connection from {remote}")
            Try
                Using client
                    Dim certificate As X509Certificate2 = X509Certificate2.CreateFromPemFile(_cfg.BnetChainPem, _cfg.BnetKeyPem)
                    Using ssl As New SslStream(client.GetStream(), False)
                        ssl.AuthenticateAsServerAsync(certificate, False,
                                                      System.Security.Authentication.SslProtocols.Tls12 Or
                                                      System.Security.Authentication.SslProtocols.Tls13, False).GetAwaiter().GetResult()
                        Console.WriteLine($"bnet: TLS established with {remote}")

                        Do While _running
                            Dim lengthBytes As Byte() = ReadExactly(ssl, 2)
                            If lengthBytes Is Nothing Then Exit Do
                            Dim headerLength As Integer = (CInt(lengthBytes(0)) << 8) Or CInt(lengthBytes(1))
                            If headerLength < 1 OrElse headerLength > 65535 Then Exit Do
                            Dim headerBytes As Byte() = ReadExactly(ssl, headerLength)
                            If headerBytes Is Nothing Then Exit Do
                            Dim header As RpcHeader = Microsoft.VisualBasic.Data.IO.Protobuf.ProtoSerializer.Deserialize(Of RpcHeader)(headerBytes)
                            Dim body As Byte() = If(header.Size > 0, ReadExactly(ssl, CInt(header.Size)), New Byte() {})
                            If body Is Nothing Then Exit Do

                            Console.WriteLine($"bnet: service_id=0x{header.ServiceId:X8} method={header.MethodId} " &
                                              $"token={header.Token} service_hash=0x{header.ServiceHash:X8} " &
                                              $"size={header.Size} ciid={header.Ciid}")

                            If header.ServiceHash = AuthenticationServiceHash OrElse
                               header.ServiceHash = AuthenticationServiceOriginalHash OrElse
                               header.MethodId = MethodLogon Then
                                Dim logon As BnetLogonRequest = Microsoft.VisualBasic.Data.IO.Protobuf.ProtoSerializer.Deserialize(Of BnetLogonRequest)(body)
                                Console.WriteLine($"bnet: LogonRequest program={logon.Program} platform={logon.Platform} " &
                                                  $"locale={logon.Locale} email={logon.Email} version={logon.Version}")
                                Dim responseBody As Byte() = BuildLogonResult(logon.Email)
                                SendResponse(ssl, header.Token, header.MethodId, responseBody)
                            Else
                                SendResponse(ssl, header.Token, header.MethodId, New Byte() {}, 1UI)
                            End If
                        Loop
                    End Using
                End Using
            Catch ex As Exception
                Console.WriteLine($"bnet: {remote} error: {ex.Message}")
            End Try
        End Sub

        Private Function BuildLogonResult(email As String) As Byte()
            Dim result As New BnetLogonResult() With {.ErrorCode = 0UI, .Email = email, .BattleTag = ""}
            Return Microsoft.VisualBasic.Data.IO.Protobuf.ProtoSerializer.Serialize(result)
        End Function

        Private Shared Sub SendResponse(stream As SslStream, token As UInteger, methodId As UInteger,
                                        body As Byte(), Optional status As UInteger = 0UI)
            Dim header As New RpcHeader() With {
                .ServiceId = &HFEUI,
                .MethodId = methodId,
                .Token = token,
                .Size = CType(body.Length, UInteger),
                .Status = status,
                .IsResponse = True
            }
            Dim headerBytes As Byte() = Microsoft.VisualBasic.Data.IO.Protobuf.ProtoSerializer.Serialize(header)
            Dim lengthBytes As Byte() = {CByte(headerBytes.Length >> 8), CByte(headerBytes.Length And &HFF)}
            stream.Write(lengthBytes, 0, 2)
            stream.Write(headerBytes, 0, headerBytes.Length)
            If body.Length > 0 Then stream.Write(body, 0, body.Length)
            stream.Flush()
        End Sub

        Private Shared Function ReadExactly(stream As Stream, count As Integer) As Byte()
            Dim buffer(count - 1) As Byte
            Dim read As Integer = 0
            Do While read < count
                Dim n As Integer = stream.Read(buffer, read, count - read)
                If n <= 0 Then Return Nothing
                read += n
            Loop
            Return buffer
        End Function

        Public Shared Function Run(cfg As AppConfig) As Integer
            Dim server As New BnetAuthServer(cfg)
            server.Start()
            If Not cfg.BnetAuthEnable Then Return 0
            Console.WriteLine("BnetAuth running; Ctrl+C to stop.")
            Dim cancel As New ManualResetEventSlim(False)
            AddHandler Console.CancelKeyPress, Sub(sender As Object, e As ConsoleCancelEventArgs)
                                                   e.Cancel = True
                                                   cancel.Set()
                                               End Sub
            cancel.Wait()
            server.Stop()
            cancel.Dispose()
            Return 0
        End Function

    End Class

End Namespace
