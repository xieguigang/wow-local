Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Net
Imports System.Net.Sockets
Imports System.Numerics
Imports System.Security.Cryptography
Imports System.Text
Imports System.Threading
Imports System.Threading.Tasks
Imports MySql.Data.MySqlClient
Imports WOWForeverBot.Database

Namespace WOWForeverBot.Auth

    ''' <summary>
    ''' Classic logon service (CMD_AUTH_LOGON_CHALLENGE / PROOF / REALM_LIST)
    ''' reconstructed from LoginDatabase.cpp and the SRP6 algorithm used by
    ''' TrinityCore. The supplied C++ tree does not contain authserver sources;
    ''' battlenet_accounts are not handled here.
    ''' </summary>
    Public NotInheritable Class AuthServer

        Private Shared ReadOnly N As BigInteger = ParseHex("894B645E89E1535BBDAD5B8B290650530801B18EBFBF5E8FAB3C82872A3E9BB7")
        Private Shared ReadOnly NBytes As Byte() = ToBytes(N, 32, True)
        Private Shared ReadOnly G As New BigInteger(7)
        Private Shared ReadOnly K As New BigInteger(3)
        Private Shared ReadOnly VersionChallenge As Byte() = {
            &HBAUI, &HA3UI, &H1EUI, &H99UI, &HA0UI, &H0BUI, &H21UI, &H57UI,
            &HFCUI, &H37UI, &H3FUI, &HB3UI, &H69UI, &HCDUI, &HD2UI, &HF1UI
        }.Select(Function(v) CByte(v)).ToArray()

        Private ReadOnly _cfg As AppConfig
        Private ReadOnly _db As MySqlGateway
        Private _listener As TcpListener
        Private _running As Boolean

        Public Sub New(cfg As AppConfig)
            _cfg = cfg
            _db = New MySqlGateway(cfg)
        End Sub

        Public Shared Function ParseHex(hex As String) As BigInteger
            Return BigInteger.Parse("0" & hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture)
        End Function

        Private Shared Function ToInt(bytes As Byte(), littleEndian As Boolean) As BigInteger
            Dim b As Byte() = CType(bytes.Clone(), Byte())
            If Not littleEndian Then Array.Reverse(b)
            ' BigInteger(Byte()) expects little-endian two's complement; the
            ' trailing zero keeps values with a high bit set positive.
            Dim tmp(b.Length) As Byte
            Array.Copy(b, 0, tmp, 0, b.Length)
            Return New BigInteger(tmp)
        End Function

        Private Shared Function ToBytes(value As BigInteger, length As Integer, littleEndian As Boolean) As Byte()
            Dim signed As Byte() = value.ToByteArray()
            Dim result(length - 1) As Byte
            Array.Copy(signed, 0, result, 0, Math.Min(signed.Length, length))
            If Not littleEndian Then Array.Reverse(result)
            Return result
        End Function

        Private Shared Function Sha1(ParamArray parts As Byte()()) As Byte()
            Using ms As New MemoryStream()
                For Each part As Byte() In parts
                    ms.Write(part, 0, part.Length)
                Next
                Return System.Security.Cryptography.SHA1.HashData(ms.ToArray())
            End Using
        End Function

        Public Sub Start()
            If Not _cfg.AuthEnable Then Return
            Dim address As IPAddress = If(_cfg.AuthBindAddress = "*" OrElse _cfg.AuthBindAddress = "0.0.0.0",
                                          IPAddress.Any, IPAddress.Parse(_cfg.AuthBindAddress))
            _listener = New TcpListener(address, _cfg.AuthPort)
            _listener.Start()
            _running = True
            Console.WriteLine($"AuthServer listening on {address}:{_cfg.AuthPort}")
            Dim acceptTask As Task = Task.Run(AddressOf AcceptLoop)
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
                    If _running Then Console.WriteLine("AuthServer accept error: " & ex.Message)
                    Exit Do
                End Try
            Loop
        End Function

        Private Sub HandleClient(client As TcpClient)
            Dim remote As String = client.Client.RemoteEndPoint.ToString()
            Console.WriteLine($"auth: connection from {remote}")
            Try
                Using client
                    Dim stream As NetworkStream = client.GetStream()
                    Dim challenge As Byte() = ReadChallenge(stream)
                    If challenge Is Nothing Then Return
                    Dim account As String = Encoding.UTF8.GetString(challenge).TrimEnd(ControlChars.NullChar).ToUpperInvariant()
                    Dim accountRow As AccountRow = LoadAccount(account)
                    If accountRow Is Nothing Then
                        Console.WriteLine($"auth: unknown account {account}")
                        Write(stream, New Byte() {0UI, 0UI, 3UI})
                        Return
                    End If

                    Dim b As Byte() = RandomNumberGenerator.GetBytes(19)
                    Dim bInt As BigInteger = ToInt(b, True)
                    Dim v As BigInteger = ToInt(accountRow.Verifier, True)
                    Dim bPublic As BigInteger = (BigInteger.ModPow(G, bInt, N) + K * v) Mod N
                    Dim bBytes As Byte() = ToBytes(bPublic, 32, True)

                    Dim response As New List(Of Byte) From {0UI, 0UI, 0UI}
                    response.AddRange(bBytes)
                    response.Add(1UI)
                    response.Add(CByte(G))
                    response.Add(32UI)
                    response.AddRange(NBytes)
                    response.AddRange(accountRow.Salt)
                    response.AddRange(VersionChallenge)
                    response.Add(0UI)
                    Write(stream, response.ToArray())

                    Dim proof As Byte() = ReadExactly(stream, 75)
                    If proof Is Nothing Then Return
                    Dim aBytes As Byte() = proof.Skip(1).Take(32).ToArray()
                    Dim clientM As Byte() = proof.Skip(33).Take(20).ToArray()
                    Dim u As BigInteger = ToInt(Sha1(aBytes, bBytes), True)
                    Dim aInt As BigInteger = ToInt(aBytes, True)
                    Dim sInt As BigInteger = BigInteger.ModPow(v, u, N)
                    Dim sValue As BigInteger = BigInteger.ModPow((aInt * sInt) Mod N, bInt, N)
                    Dim sBytes As Byte() = ToBytes(sValue, 32, True)
                    Dim sessionKey As Byte() = InterleaveSha1(sBytes)

                    Dim nHash As Byte() = Sha1(NBytes)
                    Dim gHash As Byte() = Sha1(New Byte() {CByte(G)})
                    Dim xorHash(19) As Byte
                    For i As Integer = 0 To 19
                        xorHash(i) = CByte(nHash(i) Xor gHash(i))
                    Next
                    Dim iHash As Byte() = Sha1(Encoding.UTF8.GetBytes(account))
                    Dim ourM As Byte() = Sha1(xorHash, iHash, accountRow.Salt, aBytes, bBytes, sessionKey)
                    If Not ourM.SequenceEqual(clientM) Then
                        Console.WriteLine($"auth: bad password for {account}")
                        Write(stream, New Byte() {1UI, 3UI, 0UI, 0UI})
                        Return
                    End If

                    Dim m2 As Byte() = Sha1(aBytes, clientM, sessionKey)
                    Dim proofResponse As New List(Of Byte) From {1UI, 0UI}
                    proofResponse.AddRange(m2)
                    proofResponse.AddRange(BitConverter.GetBytes(0UI))
                    Write(stream, proofResponse.ToArray())
                    SaveSessionKey(account, sessionKey)
                    Console.WriteLine($"auth: {account} authenticated")

                    Dim realmRequest As Byte() = ReadExactly(stream, 5)
                    If realmRequest IsNot Nothing AndAlso realmRequest(0) = &H10UI Then
                        Write(stream, BuildRealmList(accountRow.Id))
                        Console.WriteLine($"auth: realm list sent to {account}")
                    End If
                End Using
            Catch ex As Exception
                Console.WriteLine($"auth: {remote} error: {ex.Message}")
            End Try
        End Sub

        Private Shared Function InterleaveSha1(sBytes As Byte()) As Byte()
            Dim even(15) As Byte
            Dim odd(15) As Byte
            For i As Integer = 0 To 15
                even(i) = sBytes(i * 2)
                odd(i) = sBytes(i * 2 + 1)
            Next
            Dim h0 As Byte() = Sha1(even)
            Dim h1 As Byte() = Sha1(odd)
            Dim key(39) As Byte
            For i As Integer = 0 To 19
                key(i * 2) = h0(i)
                key(i * 2 + 1) = h1(i)
            Next
            Return key
        End Function

        Private Shared Function ReadChallenge(stream As NetworkStream) As Byte()
            Dim header As Byte() = ReadExactly(stream, 4)
            If header Is Nothing OrElse header(0) <> 0UI Then Return Nothing
            Dim length As Integer = (CInt(header(2)) << 8) Or CInt(header(3))
            If length < 1 OrElse length > 256 Then Return Nothing
            Dim body As Byte() = ReadExactly(stream, length)
            If body Is Nothing Then Return Nothing
            Return body
        End Function

        Private Shared Function ReadExactly(stream As NetworkStream, count As Integer) As Byte()
            Dim buffer(count - 1) As Byte
            Dim read As Integer = 0
            Do While read < count
                Dim n As Integer = stream.Read(buffer, read, count - read)
                If n <= 0 Then Return Nothing
                read += n
            Loop
            Return buffer
        End Function

        Private Shared Sub Write(stream As NetworkStream, bytes As Byte())
            stream.Write(bytes, 0, bytes.Length)
            stream.Flush()
        End Sub

        Private NotInheritable Class AccountRow
            Public Property Id As UInteger
            Public Property Salt As Byte() = New Byte(31) {}
            Public Property Verifier As Byte() = New Byte(31) {}
        End Class

        Private Function LoadAccount(username As String) As AccountRow
            Using c As MySqlConnection = _db.Open(_cfg.AuthDatabase)
                Using cmd As MySqlCommand = c.CreateCommand()
                    cmd.CommandText = "SELECT id, salt, verifier FROM account WHERE username=@u"
                    cmd.Parameters.AddWithValue("@u", username)
                    Using r As MySqlDataReader = cmd.ExecuteReader()
                        If Not r.Read() Then Return Nothing
                        Dim row As New AccountRow() With {.Id = CUInt(r.GetValue(0))}
                        r.GetBytes(1, 0, row.Salt, 0, 32)
                        r.GetBytes(2, 0, row.Verifier, 0, 32)
                        Return row
                    End Using
                End Using
            End Using
        End Function

        Private Sub SaveSessionKey(username As String, key As Byte())
            Using c As MySqlConnection = _db.Open(_cfg.AuthDatabase)
                Using cmd As MySqlCommand = c.CreateCommand()
                    cmd.CommandText = "UPDATE account SET session_key_auth=@k WHERE username=@u"
                    cmd.Parameters.AddWithValue("@k", key)
                    cmd.Parameters.AddWithValue("@u", username)
                    cmd.ExecuteNonQuery()
                End Using
            End Using
        End Sub

        Private Function BuildRealmList(accountId As UInteger) As Byte()
            Dim realms As New List(Of Byte())()
            For Each row As String() In _db.Query(
                "SELECT id, name, address, port, icon, flag, timezone, population, gamebuild FROM realmlist " &
                "WHERE flag<>3 ORDER BY name", _cfg.AuthDatabase)
                If row.Length < 9 Then Continue For
                Dim entry As New List(Of Byte)()
                entry.Add(CByte(ParseByte(row(4))))
                entry.Add(CByte(ParseByte(row(5))))
                entry.AddRange(Encoding.UTF8.GetBytes(row(1)))
                entry.Add(0UI)
                Dim address As String = row(2)
                If Not address.Contains(":") Then address &= ":" & row(3)
                entry.AddRange(Encoding.UTF8.GetBytes(address))
                entry.Add(0UI)
                Dim population As Single = 0F
                Single.TryParse(row(7), NumberStyles.Float, CultureInfo.InvariantCulture, population)
                entry.AddRange(BitConverter.GetBytes(population))
                entry.Add(0UI)  ' character count
                entry.Add(CByte(ParseByte(row(6))))
                realms.Add(entry.ToArray())
            Next

            Dim payload As New List(Of Byte)()
            payload.AddRange(BitConverter.GetBytes(0UI))
            payload.Add(CByte(realms.Count))
            For Each realm As Byte() In realms
                payload.AddRange(realm)
            Next
            Dim result As New List(Of Byte) From {&H10UI}
            result.AddRange(BitConverter.GetBytes(CUShort(payload.Count)))
            result.AddRange(payload)
            Return result.ToArray()
        End Function

        Private Shared Function ParseByte(text As String) As Byte
            Dim v As Byte = 0
            Byte.TryParse(text, v)
            Return v
        End Function

        ''' <summary>In-memory SRP6 round-trip used by the console test project.</summary>
        Public Shared Function VerifySrp6SelfTest() As Boolean
            Dim username As String = "TEST"
            Dim password As String = "password"
            Dim salt As Byte() = RandomNumberGenerator.GetBytes(32)
            Dim x As BigInteger = ToInt(Sha1(salt, Sha1(Encoding.UTF8.GetBytes(username & ":" & password))), True)
            Dim v As BigInteger = BigInteger.ModPow(G, x, N)

            Dim b As BigInteger = ToInt(RandomNumberGenerator.GetBytes(19), True)
            Dim bBytes As Byte() = ToBytes(b, 32, True)
            Dim bPublic As BigInteger = (BigInteger.ModPow(G, b, N) + K * v) Mod N
            Dim bPubBytes As Byte() = ToBytes(bPublic, 32, True)

            Dim a As BigInteger = ToInt(RandomNumberGenerator.GetBytes(19), True)
            Dim aBytes As Byte() = ToBytes(BigInteger.ModPow(G, a, N), 32, True)
            Dim u As BigInteger = ToInt(Sha1(aBytes, bPubBytes), True)

            Dim clientBase As BigInteger = (bPublic - K * v) Mod N
            If clientBase < 0 Then clientBase += N
            Dim clientS As BigInteger = BigInteger.ModPow(clientBase, (a + u * x) Mod N, N)
            Dim serverS As BigInteger = BigInteger.ModPow((ToInt(aBytes, True) * BigInteger.ModPow(v, u, N)) Mod N, b, N)
            If clientS <> serverS Then Return False

            Dim sessionKey As Byte() = InterleaveSha1(ToBytes(serverS, 32, True))
            Dim nHash As Byte() = Sha1(NBytes)
            Dim gHash As Byte() = Sha1(New Byte() {CByte(G)})
            Dim xorHash(19) As Byte
            For i As Integer = 0 To 19
                xorHash(i) = CByte(nHash(i) Xor gHash(i))
            Next
            Dim m1 As Byte() = Sha1(xorHash, Sha1(Encoding.UTF8.GetBytes(username)), salt,
                                    aBytes, bPubBytes, sessionKey)
            Dim m2 As Byte() = Sha1(aBytes, m1, sessionKey)
            Return m2.Length = 20 AndAlso sessionKey.Length = 40 AndAlso bBytes.Length = 32
        End Function

        Public Shared Function Run(cfg As AppConfig) As Integer
            Dim server As New AuthServer(cfg)
            server.Start()
            If Not cfg.AuthEnable Then Return 0
            Console.WriteLine("AuthServer running; Ctrl+C to stop.")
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
