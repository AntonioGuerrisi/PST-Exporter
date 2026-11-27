namespace PstExporter;

internal static class Program
{
    private const string Help = """
        PST Exporter 0.2.0 - CLI headless, .NET 10, senza Outlook.
        --provider imap|gmail|m365 --user EMAIL --output FILE.pst --license FILE.lic
        Esattamente una credenziale:
          --password-file FILE | --password-env NOME | --token-file FILE | --token-env NOME
          Gmail con rinnovo: --refresh-token-file FILE | --refresh-token-env NOME
                            insieme a --oauth-client-file CLIENT.json
        --host HOST --port 993             Solo IMAP generico (TLS implicito)
        --timeout 120 --retries 3          Timeout in secondi; retry limitati
        --folder NOME                     Ripetibile; cartella IMAP/Graph o etichetta Gmail
        --max-size 2G                     Byte oppure K/M/G/T, base 1024
        --gmail-labels categories|folders --gmail-multiple duplicate|first
        --verbose | --quiet               Progresso su stderr; errori sempre visibili
        --progress-interval 5             Intervallo heartbeat in secondi
        --resume                          Riprende OUTPUT.pst.work senza riscaricare messaggi acquisiti
        --keep-work                       Conserva originali MIME e checkpoint anche dopo il successo
        Gmail: API con gmail.readonly. Microsoft 365: Graph con Mail.Read.
        Gmail: rinnovo automatico con refresh token e JSON client OAuth (consenso offline gia ottenuto).
        Con --token-file/env il rinnovo resta esterno; il token e riletto a ogni richiesta.
        Il JSON client da solo non autorizza la casella. Nessun browser aperto dalla CLI.

        Batch CSV nativo:
          pst-exporter batch --csv caselle.csv --parallel 4 --license FILE.lic --max-size 2G
        Le colonne CSV corrispondono agli argomenti, con "_" al posto di "-".
        Colonne obbligatorie: provider,user,output; credenziale per riga, licenza per riga o default.
        """;

    public static async Task<int> Main(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine(Help);
            return 0;
        }
        if (args.Length == 1 && args[0] == "--version")
        {
            Console.WriteLine("0.2.0");
            return 0;
        }
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += handler;
        try
        {
            CheckRuntime();
            if (args.Length > 0 && args[0] == "batch")
                return await Batch.Run(args[1..], cancellation.Token);
            return await Run(Options.Parse(args), Console.Out, Console.Error, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Console.Error.WriteLine("Esportazione annullata; checkpoint conservato.");
            return 130;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(SafeError(error));
            return 1;
        }
        finally { Console.CancelKeyPress -= handler; }
    }

    internal static async Task<int> Run(Options options, TextWriter output, TextWriter error, CancellationToken cancellation,
        Func<Options, Progress, IMailboxSource>? sourceFactory = null, bool requireLicense = true)
    {
        using var progress = new Progress(options, error);
        CheckRuntime();
        progress.Phase("verifica licenza e preparazione lavoro");
        if (requireLicense)
        {
            try { new Aspose.Email.License().SetLicense(options.License); }
            catch { throw new ExportException("Licenza Aspose.Email per .NET non valida o non leggibile. Non verranno esportati messaggi in modalità di valutazione."); }
        }
        long count;
        string[] destinations;
        progress.Phase("preparazione e verifica integrità del checkpoint");
        using (var workspace = new Workspace(options))
        {
            progress.Acquired(workspace.Count, workspace.Bytes);
            var writer = new PstWriter(options, workspace, progress);
            try
            {
                if (!workspace.HasPublication)
                {
                    writer.CheckOutputs();
                    if (!workspace.SourceComplete)
                    {
                        using var source = sourceFactory?.Invoke(options, progress) ?? options.Provider switch
                        {
                            "gmail" => new GmailSource(options, progress),
                            "m365" => new GraphSource(options, progress),
                            _ => (IMailboxSource)new ImapSource(options, progress)
                        };
                        await source.Acquire(workspace, cancellation);
                        if (!workspace.SourceComplete)
                            throw new ExportException("L'acquisizione non è stata completata.");
                    }
                    progress.Acquired(workspace.Count, workspace.Bytes);
                    writer.Build(cancellation);
                }
                destinations = writer.Publish(cancellation);
                count = workspace.Count;
            }
            catch
            {
                error.WriteLine("Lavoro incompleto conservato. Ripetere il comando con --resume; " +
                    "aggiornare il token file se necessario. Nessun risultato globale dichiarato riuscito.");
                throw;
            }
        }
        if (!options.KeepWork)
        {
            try { Directory.Delete(options.WorkDirectory, true); }
            catch (IOException) { error.WriteLine("Esportazione completata; pulizia del lavoro temporaneo non riuscita."); }
            catch (UnauthorizedAccessException) { error.WriteLine("Esportazione completata; pulizia del lavoro temporaneo non riuscita."); }
        }
        progress.Phase("completato");
        output.WriteLine($"Esportati {count} messaggi in {destinations.Length} file:");
        foreach (var path in destinations)
            output.WriteLine(path);
        return 0;
    }

    internal static string SafeError(Exception error) => error switch
    {
        ExportException known => "Errore: " + known.Message,
        TaskCanceledException => "Errore: operazione scaduta dopo i retry; checkpoint conservato.",
        OperationCanceledException => "Esportazione annullata; checkpoint conservato.",
        System.Text.Json.JsonException => "Errore: risposta o checkpoint JSON non valido.",
        TransientHttpException http => $"Errore: provider non disponibile (HTTP {(int)http.Status}" +
            (http.Reason == null ? "" : $"; motivo={http.Reason}") + ") dopo i retry; checkpoint conservato.",
        TimeoutException => "Errore: operazione scaduta dopo i retry; checkpoint conservato.",
        MailKit.Security.AuthenticationException => "Errore: autenticazione IMAP fallita; verificare credenziale e permessi.",
        System.Net.Http.HttpRequestException => "Errore: richiesta HTTPS fallita dopo i retry.",
        IOException => "Errore I/O o connessione interrotta; verificare rete, spazio disco e accesso esclusivo al lavoro.",
        _ => $"Errore: operazione non riuscita ({error.GetType().Name}); dettagli sensibili omessi."
    };

    private static void CheckRuntime()
    {
        var forcedSsl = Environment.GetEnvironmentVariable("CLR_OPENSSL_VERSION_OVERRIDE");
        if (OperatingSystem.IsLinux() && !string.IsNullOrEmpty(forcedSsl) &&
            !forcedSsl.StartsWith("3", StringComparison.Ordinal))
            throw new ExportException("CLR_OPENSSL_VERSION_OVERRIDE non supportato: usare OpenSSL 3 oppure rimuovere l'override.");
    }
}
