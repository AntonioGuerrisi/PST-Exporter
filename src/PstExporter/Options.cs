using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PstExporter;

internal sealed record Options
{
    public required string Provider { get; init; }
    public required string User { get; init; }
    public required string Output { get; init; }
    public required string License { get; init; }
    public string? Host { get; init; }
    public int Port { get; init; } = 993;
    public int Timeout { get; init; } = 120;
    public int Retries { get; init; } = 3;
    public string[] Folders { get; init; } = [];
    public string GmailLabels { get; init; } = "categories";
    public string GmailMultiple { get; init; } = "duplicate";
    public string CredentialOption { get; init; } = "";
    public string CredentialValue { get; init; } = "";
    public string? OAuthClientFile { get; init; }
    public bool RefreshOAuth => CredentialOption.StartsWith("--refresh-token-", StringComparison.Ordinal);
    public bool OAuth => RefreshOAuth || CredentialOption.StartsWith("--token-", StringComparison.Ordinal);
    public long? MaxSize { get; init; }
    public bool Verbose { get; init; }
    public bool Quiet { get; init; }
    public bool Resume { get; init; }
    public bool KeepWork { get; init; }
    public int ProgressInterval { get; init; } = 5;
    public string WorkDirectory => Path.GetFullPath(Output) + ".work";

    public static Options Parse(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var flags = new HashSet<string>(StringComparer.Ordinal);
        var folders = new List<string>();
        string[] booleans = ["--verbose", "--quiet", "--resume", "--keep-work"];
        string[] named = ["--provider", "--user", "--output", "--license", "--host", "--port",
            "--timeout", "--retries", "--folder", "--gmail-labels", "--gmail-multiple",
            "--password-env", "--password-file", "--token-env", "--token-file", "--max-size",
            "--oauth-client-file", "--refresh-token-file", "--refresh-token-env",
            "--progress-interval"];
        for (var i = 0; i < args.Length; i++)
        {
            var parts = args[i].Split('=', 2);
            var name = parts[0];
            if (booleans.Contains(name))
            {
                if (parts.Length != 1 || !flags.Add(name))
                    throw new ExportException("Opzione booleana ripetuta o non valida.");
                continue;
            }
            if (!named.Contains(name))
                throw new ExportException("Argomento non riconosciuto; consultare --help.");
            var value = parts.Length == 2 ? parts[1] :
                ++i < args.Length && !args[i].StartsWith("--", StringComparison.Ordinal) ? args[i] :
                throw new ExportException("Manca il valore di un argomento.");
            if (string.IsNullOrEmpty(value))
                throw new ExportException("Il valore di un argomento è vuoto.");
            if (name == "--folder")
                folders.Add(value);
            else if (!values.TryAdd(name, value))
                throw new ExportException("Un argomento è stato specificato più volte.");
        }
        string Required(string key) => values.GetValueOrDefault(key) ??
            throw new ExportException($"Argomento obbligatorio: {key}.");
        int Integer(string key, int fallback, int min, int max) =>
            !values.TryGetValue(key, out var value) ? fallback :
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result) &&
            result >= min && result <= max ? result :
            throw new ExportException($"Valore non valido per {key}.");
        var credentials = values.Keys.Where(key => key.StartsWith("--token-", StringComparison.Ordinal) ||
            key.StartsWith("--refresh-token-", StringComparison.Ordinal) ||
            key.StartsWith("--password-", StringComparison.Ordinal)).ToArray();
        if (credentials.Length != 1)
            throw new ExportException("Specificare esattamente una credenziale tramite file o ambiente.");
        var options = new Options
        {
            Provider = Required("--provider"),
            User = Required("--user"),
            Output = Path.GetFullPath(Required("--output")),
            License = Required("--license"),
            Host = values.GetValueOrDefault("--host"),
            Port = Integer("--port", 993, 1, 65535),
            Timeout = Integer("--timeout", 120, 1, 86400),
            Retries = Integer("--retries", 3, 0, 10),
            ProgressInterval = Integer("--progress-interval", 5, 1, 3600),
            Folders = folders.Distinct(StringComparer.Ordinal).ToArray(),
            GmailLabels = values.GetValueOrDefault("--gmail-labels", "categories"),
            GmailMultiple = values.GetValueOrDefault("--gmail-multiple", "duplicate"),
            CredentialOption = credentials[0],
            CredentialValue = values[credentials[0]],
            OAuthClientFile = values.GetValueOrDefault("--oauth-client-file"),
            MaxSize = values.TryGetValue("--max-size", out var size) ? ParseSize(size) : null,
            Verbose = flags.Contains("--verbose"),
            Quiet = flags.Contains("--quiet"),
            Resume = flags.Contains("--resume"),
            KeepWork = flags.Contains("--keep-work")
        };
        if (options.Provider is not ("imap" or "gmail" or "m365"))
            throw new ExportException("Provider non valido.");
        if (options.RefreshOAuth && (options.Provider != "gmail" || options.OAuthClientFile == null))
            throw new ExportException("Il rinnovo automatico richiede --provider gmail e --oauth-client-file.");
        if (!options.RefreshOAuth && options.OAuthClientFile != null)
            throw new ExportException("--oauth-client-file richiede --refresh-token-file oppure --refresh-token-env.");
        if (options.Provider != "imap" && (!options.OAuth || options.Host != null || values.ContainsKey("--port")))
            throw new ExportException("Gmail e Microsoft 365 usano API HTTPS e richiedono un token OAuth; host/port sono solo IMAP.");
        if (options.Provider == "imap" && string.IsNullOrWhiteSpace(options.Host))
            throw new ExportException("--host è obbligatorio per IMAP.");
        if (string.IsNullOrWhiteSpace(options.User))
            throw new ExportException("--user non può essere vuoto.");
        if (options.GmailLabels is not ("categories" or "folders") ||
            options.GmailMultiple is not ("duplicate" or "first"))
            throw new ExportException("Modalità delle etichette Gmail non valida.");
        if (options.Quiet && options.Verbose)
            throw new ExportException("--quiet e --verbose sono mutuamente esclusivi.");
        if (!Path.GetExtension(options.Output).Equals(".pst", StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(Path.GetDirectoryName(options.Output)))
            throw new ExportException("Specificare un percorso .pst in una directory già esistente.");
        return options;
    }

    public static long ParseSize(string value)
    {
        var match = Regex.Match(value.ToUpperInvariant(), @"^([1-9][0-9]*)([BKMGT]?)$");
        try
        {
            if (match.Success)
            {
                var size = long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                var suffix = match.Groups[2].Value;
                for (var i = 0; i < (suffix.Length == 0 ? 0 : "BKMGT".IndexOf(suffix, StringComparison.Ordinal)); i++)
                    size = checked(size * 1024);
                return size;
            }
        }
        catch (Exception error) when (error is OverflowException or FormatException) { }
        throw new ExportException("Dimensione non valida: usare byte oppure K/M/G/T, base 1024.");
    }

    public string Fingerprint() => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        JsonSerializer.Serialize(new { Provider, User, Output, Host, Port, Folders, GmailLabels, GmailMultiple }))));
}

internal sealed class Secret(Options options)
{
    public string Read()
    {
        string? value;
        if (options.CredentialOption.EndsWith("-env", StringComparison.Ordinal))
            value = Environment.GetEnvironmentVariable(options.CredentialValue);
        else
        {
            if (new FileInfo(options.CredentialValue).Length > 65536)
                throw new ExportException("Il file della credenziale è troppo grande.");
            value = File.ReadAllText(options.CredentialValue).TrimEnd('\r', '\n');
        }
        if (string.IsNullOrEmpty(value) || value.Contains('\r') || value.Contains('\n'))
            throw new ExportException("Credenziale assente o non valida.");
        return value;
    }
}

internal sealed class ExportException(string message) : Exception(message);
