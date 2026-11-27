using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PstExporter;

internal static class Batch
{
    private static readonly string[] Flags = ["verbose", "quiet", "resume", "keep_work"];
    private static readonly string[] Columns = ["provider", "user", "output", "license", "host", "port",
        "timeout", "retries", "folder", "folders_json", "gmail_labels", "gmail_multiple", "password_env",
        "password_file", "token_env", "token_file", "oauth_client_file", "refresh_token_file",
        "refresh_token_env", "max_size", "progress_interval", .. Flags];
    private static readonly string[] Defaults = ["license", "max_size", "timeout", "retries", "progress_interval",
        "oauth_client_file", .. Flags];

    internal sealed record Plan(int Parallel, List<string[]> Commands);

    internal static Plan Prepare(string[] args)
    {
        var defaults = new Dictionary<string, string>();
        string? csv = null;
        var parallel = 4;
        var seen = new HashSet<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var option = args[i].Split('=', 2);
            var name = option[0].StartsWith("--", StringComparison.Ordinal) ? option[0][2..].Replace('-', '_') : "";
            if (!option[0].StartsWith("--", StringComparison.Ordinal) || !seen.Add(name) ||
                name is not ("csv" or "parallel") && !Defaults.Contains(name))
                throw new ExportException("Argomento batch non valido o ripetuto; consultare --help.");
            var isFlag = Flags.Contains(name);
            if (isFlag && option.Length != 1)
                throw new ExportException("Le opzioni booleane batch non accettano un valore.");
            var value = isFlag ? "true" : option.Length == 2 ? option[1] :
                ++i < args.Length && !args[i].StartsWith("--", StringComparison.Ordinal) ? args[i] :
                throw new ExportException("Manca il valore di un argomento batch.");
            if (name == "csv") csv = value;
            else if (name == "parallel")
            {
                if (!int.TryParse(value, out parallel) || parallel is < 1 or > 64)
                    throw new ExportException("--parallel deve essere compreso tra 1 e 64.");
            }
            else defaults.Add(name, value);
        }
        if (string.IsNullOrEmpty(csv))
            throw new ExportException("--csv è obbligatorio per batch.");
        using var reader = new StreamReader(csv, new UTF8Encoding(false, true), true);
        var rows = ParseCsv(reader.ReadToEnd());
        if (rows.Count < 2)
            throw new ExportException("Il CSV deve contenere intestazione e almeno un lavoro.");
        var headers = rows[0].Select(header => header.Trim()).ToArray();
        if (headers.Distinct(StringComparer.Ordinal).Count() != headers.Length || headers.Any(header => !Columns.Contains(header)))
            throw new ExportException("Intestazioni CSV sconosciute o duplicate; non inserire credenziali in chiaro.");
        var commands = new List<string[]>();
        var destinations = new List<Options>();
        var outputs = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var row in rows.Skip(1))
        {
            if (row.Length != headers.Length)
                throw new ExportException("Una riga CSV ha un numero di colonne diverso dall'intestazione.");
            var values = new Dictionary<string, string>(defaults);
            for (var column = 0; column < headers.Length; column++)
                if (row[column].Length != 0)
                    values[headers[column]] = row[column];
            var command = new List<string>();
            foreach (var (name, value) in values)
            {
                if (Flags.Contains(name))
                {
                    if (value is "true" or "1") command.Add("--" + name.Replace('_', '-'));
                    else if (value is not ("false" or "0"))
                        throw new ExportException("Un valore booleano CSV non è true/false oppure 1/0.");
                }
                else if (name == "folders_json")
                {
                    var folders = JsonSerializer.Deserialize<string[]>(value) ??
                        throw new ExportException("folders_json deve essere un array JSON di nomi.");
                    foreach (var folder in folders)
                    {
                        if (string.IsNullOrEmpty(folder)) throw new ExportException("Un nome in folders_json è vuoto.");
                        command.Add("--folder=" + folder);
                    }
                }
                else command.Add("--" + name.Replace('_', '-') + "=" + value);
            }
            var options = Options.Parse(command.ToArray());
            if (!outputs.Add(options.Output))
                throw new ExportException("I lavori CSV devono avere destinazioni diverse.");
            foreach (var other in destinations)
            {
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (!string.Equals(Path.GetDirectoryName(options.Output), Path.GetDirectoryName(other.Output), comparison)) continue;
                var regexOptions = RegexOptions.CultureInvariant |
                    (OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None);
                bool IsPart(string output, string candidate) => Regex.IsMatch(Path.GetFileName(candidate),
                    "^" + Regex.Escape(Path.GetFileNameWithoutExtension(output)) + @"\.part[0-9]{3,}\.pst$", regexOptions);
                if (IsPart(options.Output, other.Output) || IsPart(other.Output, options.Output) ||
                    options.MaxSize != null && other.MaxSize != null &&
                    string.Equals(Path.GetFileNameWithoutExtension(options.Output), Path.GetFileNameWithoutExtension(other.Output), comparison))
                    throw new ExportException("I nomi base dei PST nel CSV si sovrappongono alle parti di un altro lavoro.");
            }
            destinations.Add(options);
            commands.Add(command.ToArray());
        }
        return new Plan(parallel, commands);
    }

    public static async Task<int> Run(string[] args, CancellationToken cancellation)
    {
        var plan = Prepare(args);
        using var available = new SemaphoreSlim(plan.Parallel);
        var codes = await Task.WhenAll(plan.Commands.Select(async command =>
        {
            await available.WaitAsync(cancellation);
            try
            {
                using var process = new Process { StartInfo = StartInfo(command) };
                process.Start();
                try { await process.WaitForExitAsync(cancellation); }
                catch (OperationCanceledException)
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) when (process.HasExited) { }
                    await process.WaitForExitAsync(CancellationToken.None);
                    throw;
                }
                return process.ExitCode;
            }
            finally { available.Release(); }
        }));
        Console.WriteLine($"Batch: lavori={codes.Length}; riusciti={codes.Count(code => code == 0)}; falliti={codes.Count(code => code != 0)}.");
        return codes.All(code => code == 0) ? 0 : 1;
    }

    [UnconditionalSuppressMessage("SingleFile", "IL3000",
        Justification = "Assembly.Location is used only with the dotnet DLL host, not a single-file executable.")]
    private static ProcessStartInfo StartInfo(string[] command)
    {
        var executable = Environment.ProcessPath ?? throw new ExportException("Percorso del processo CLI non disponibile.");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        foreach (var argument in command) start.ArgumentList.Add(argument);
        return start;
    }

    internal static List<string[]> ParseCsv(string text)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var closed = false;
        void EndField() { row.Add(field.ToString()); field.Clear(); closed = false; }
        void EndRow()
        {
            EndField();
            if (row.Count != 1 || row[0].Length != 0) rows.Add(row.ToArray());
            row.Clear();
        }
        for (var i = 0; i < text.Length; i++)
        {
            var character = text[i];
            if (quoted)
            {
                if (character == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else { quoted = false; closed = true; }
                }
                else field.Append(character);
            }
            else if (character == ',') EndField();
            else if (character is '\n' or '\r')
            {
                if (character == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                EndRow();
            }
            else if (character == '"' && field.Length == 0 && !closed) quoted = true;
            else if (character == '"' || closed)
                throw new ExportException("Virgolette CSV non valide.");
            else field.Append(character);
        }
        if (quoted) throw new ExportException("Campo CSV tra virgolette non terminato.");
        if (field.Length > 0 || row.Count > 0 || closed) EndRow();
        return rows;
    }
}
