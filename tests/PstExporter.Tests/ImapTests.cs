using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MailKit.Net.Imap;
using PstExporter;

internal static class ImapTests
{
    private sealed class Server : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly Task task;
        public X509Certificate2 Certificate { get; }
        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
        public List<string> Commands { get; } = [];
        public int Connections { get; private set; }
        public bool ChangeGenerationOnReconnect { get; init; }
        public bool DropFirstDownload { get; init; } = true;
        public bool AllowRejectedHandshake { get; init; }

        public Server()
        {
            Certificate = CreateCertificate();
            listener.Start();
            task = Serve();
        }

        private static X509Certificate2 CreateCertificate()
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName("localhost");
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
            var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
            if (!OperatingSystem.IsWindows())
                return generated;
            using (generated)
            {
                // Schannel needs a stored key; omit EphemeralKeySet and PersistKeySet so disposal cleans it up.
                var pfx = generated.Export(X509ContentType.Pkcs12);
                try { return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet); }
                finally { CryptographicOperations.ZeroMemory(pfx); }
            }
        }

        private async Task Serve()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    using var connection = await listener.AcceptTcpClientAsync(stop.Token);
                    Connections++;
                    using var tls = new SslStream(connection.GetStream(), false);
                    try
                    {
                        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                        {
                            ServerCertificate = Certificate
                        }, stop.Token);
                    }
                    catch (System.Security.Authentication.AuthenticationException) when (AllowRejectedHandshake) { continue; }
                    catch (IOException) when (AllowRejectedHandshake && !stop.IsCancellationRequested) { continue; }
                    using var reader = new StreamReader(tls, Encoding.ASCII, false, 1024, true);
                    using var writer = new StreamWriter(tls, Encoding.ASCII, 1024, true) { NewLine = "\r\n", AutoFlush = true };
                    const string capabilities = "IMAP4rev1 UIDPLUS NAMESPACE AUTH=PLAIN SASL-IR";
                    await writer.WriteLineAsync("* OK [CAPABILITY " + capabilities + "] synthetic");
                    var inbox = false;
                    while (await reader.ReadLineAsync(stop.Token) is { } line)
                    {
                        var space = line.IndexOf(' ');
                        var tag = line[..space];
                        var command = line[(space + 1)..];
                        Commands.Add(command.Split(' ')[0] == "AUTHENTICATE" ? "AUTHENTICATE" : command);
                        if (command.StartsWith("CAPABILITY"))
                            await writer.WriteLineAsync("* CAPABILITY " + capabilities);
                        else if (command.StartsWith("AUTHENTICATE") || command.StartsWith("LOGIN")) { }
                        else if (command.StartsWith("NAMESPACE"))
                            await writer.WriteLineAsync("* NAMESPACE ((\"\" \"/\")) NIL NIL");
                        else if (command.StartsWith("LIST"))
                        {
                            await writer.WriteLineAsync("* LIST () \"/\" \"INBOX\"");
                            await writer.WriteLineAsync("* LIST () \"/\" \"Empty\"");
                        }
                        else if (command.StartsWith("EXAMINE"))
                        {
                            inbox = command.Contains("INBOX");
                            await writer.WriteLineAsync($"* {(inbox ? 3 : 0)} EXISTS");
                            await writer.WriteLineAsync("* 0 RECENT");
                            await writer.WriteLineAsync("* OK [UIDVALIDITY " +
                                (ChangeGenerationOnReconnect && Connections > 1 ? 8 : 7) + "]");
                            await writer.WriteLineAsync("* OK [UIDNEXT 4]");
                        }
                        else if (command.StartsWith("UID SEARCH"))
                            await writer.WriteLineAsync(inbox ? "* SEARCH 1 2 3" : "* SEARCH");
                        else if (command.StartsWith("UID FETCH"))
                        {
                            if (command.Contains("BODY.PEEK"))
                            {
                                if (DropFirstDownload && Connections == 1) break;
                                var uid = int.Parse(command.Split(' ')[2], System.Globalization.CultureInfo.InvariantCulture);
                                var raw = Tests.Mime();
                                await writer.WriteLineAsync($"* {uid} FETCH (UID {uid} BODY[] {{" + raw.Length + "}");
                                await tls.WriteAsync(raw, stop.Token);
                                await writer.WriteLineAsync(")");
                            }
                            else
                                foreach (var uid in Enumerable.Range(1, 3))
                                    await writer.WriteLineAsync($"* {uid} FETCH (UID {uid} FLAGS (\\Seen) INTERNALDATE \"01-Jan-2026 12:00:00 +0000\")");
                        }
                        else if (command.StartsWith("LOGOUT"))
                            await writer.WriteLineAsync("* BYE synthetic");
                        else if (!command.StartsWith("CLOSE") && !command.StartsWith("NOOP"))
                            throw new Exception("Unexpected IMAP command: " + command);
                        await writer.WriteLineAsync(tag + " OK" + (command.StartsWith("EXAMINE") ? " [READ-ONLY]" : "") + " synthetic");
                        if (command.StartsWith("LOGOUT")) break;
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (IOException) when (stop.IsCancellationRequested) { }
        }

        public async ValueTask DisposeAsync()
        {
            stop.Cancel();
            listener.Stop();
            try { await task; }
            finally
            {
                Certificate.Dispose();
                stop.Dispose();
            }
        }
    }

    public static async Task Run()
    {
        using var temp = new Tests.Temp();
        await using var server = new Server();
        var options = temp.Options("imap") with
        {
            Provider = "imap",
            Host = "localhost",
            Port = server.Port,
            Timeout = 5,
            CredentialOption = "--password-env",
            CredentialValue = "PST_EXPORTER_SYNTHETIC_TOKEN"
        };
        using var progress = new Progress(options with { Quiet = true }, TextWriter.Null);
        using var workspace = new Workspace(options);
        using (var acquired = new MemoryStream(Tests.Mime()))
            await workspace.Store(Tests.Message("INBOX:7:1", [["INBOX"]]), acquired, default);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var source = new ImapSource(options, progress, () => new ImapClient
        {
            ServerCertificateValidationCallback = (_, cert, _, _) => cert?.GetCertHashString() == server.Certificate.GetCertHashString()
        });
        await source.Acquire(workspace, cancellation.Token);
        Tests.Check(workspace.Count == 3 && server.Connections == 2, "Reconnect did not recover interrupted download");
        Tests.Check(server.Commands.Count(command => command.StartsWith("UID FETCH") && !command.Contains("BODY.PEEK")) == 1,
            "IMAP metadata fetched individually instead of in batches");
        Tests.Check(!server.Commands.Any(command => command.StartsWith("UID FETCH 1 ") && command.Contains("BODY.PEEK")),
            "IMAP redownloaded checkpointed UID");
        Tests.Check(server.Commands.Any(command => command.Contains("BODY.PEEK")) &&
            server.Commands.Any(command => command.StartsWith("EXAMINE")) &&
            !server.Commands.Any(command => command.StartsWith("SELECT") || command.Contains("STORE") ||
                command.Contains("EXPUNGE")), "IMAP modified mailbox");
        Tests.Check(workspace.Items().All(item => item.Message.IsRead) && workspace.GetFolders().Any(path => path.SequenceEqual(["Empty"])));
        await using var changed = new Server { ChangeGenerationOnReconnect = true };
        var generationOptions = options with { Output = Path.Combine(temp.Root, "generation.pst"), Port = changed.Port };
        using var generationWork = new Workspace(generationOptions);
        using var generationSource = new ImapSource(generationOptions, progress, () => new ImapClient
        {
            ServerCertificateValidationCallback = (_, cert, _, _) => cert?.GetCertHashString() == changed.Certificate.GetCertHashString()
        });
        await Tests.Throws(() => generationSource.Acquire(generationWork, cancellation.Token));
        Tests.Check(generationWork.Count == 0 && changed.Connections == 2, "Changed UIDVALIDITY accepted after reconnect");
        await using var untrusted = new Server { DropFirstDownload = false, AllowRejectedHandshake = true };
        var strictOptions = options with { Output = Path.Combine(temp.Root, "strict.pst"), Port = untrusted.Port };
        using var strictWork = new Workspace(strictOptions);
        using var strictSource = new ImapSource(strictOptions, progress);
        try
        {
            await strictSource.Acquire(strictWork, cancellation.Token);
            throw new Exception("Production accepted untrusted TLS certificate");
        }
        catch (MailKit.Security.SslHandshakeException) { }
        Tests.Check(strictWork.Count == 0 && !untrusted.Commands.Contains("AUTHENTICATE"), "Credentials sent before TLS verification");
    }
}
