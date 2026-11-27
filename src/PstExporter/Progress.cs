using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace PstExporter;

internal sealed class Progress : IDisposable
{
    private readonly object gate = new();
    private readonly TextWriter writer;
    private readonly Options options;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Timer timer;
    private string phase = "inizializzazione";
    private long phaseStarted;
    private long messages;
    private long bytes;
    private long copies;
    private int part;
    private readonly string job = Guid.NewGuid().ToString("N")[..8];

    public Progress(Options options, TextWriter writer)
    {
        this.options = options;
        this.writer = writer;
        timer = new Timer(_ => Report(), null,
            TimeSpan.FromSeconds(options.ProgressInterval), TimeSpan.FromSeconds(options.ProgressInterval));
    }

    public void Phase(string value)
    {
        lock (gate)
        {
            if (phase == value)
                return;
            phase = value;
            phaseStarted = clock.ElapsedMilliseconds;
            ReportLocked();
        }
    }

    public void Acquired(long count, long totalBytes)
    {
        lock (gate)
        {
            messages = count;
            bytes = totalBytes;
            if (options.Verbose)
                ReportLocked();
        }
    }

    public void Written(long count, int currentPart)
    {
        lock (gate)
        {
            copies = count;
            part = currentPart;
            if (options.Verbose)
                ReportLocked();
        }
    }

    public void Detail(string safeMessage)
    {
        lock (gate)
            if (options.Verbose && !options.Quiet)
                writer.WriteLine($"[{job}] {safeMessage}");
    }

    private void Report()
    {
        lock (gate)
            ReportLocked();
    }

    private void ReportLocked()
    {
        if (!options.Quiet)
        {
            writer.WriteLine($"[{job}] {phase}; acquisiti={messages}; byte={bytes}; copie={copies}; " +
                $"PST={part}; trascorsi={clock.Elapsed:hh\\:mm\\:ss}; fase={(clock.ElapsedMilliseconds - phaseStarted) / 1000}s");
            writer.Flush();
        }
    }

    public void Dispose() => timer.Dispose();
}

internal sealed class Retry(Options options, Progress progress)
{
    public async Task<T> Run<T>(Func<Task<T>> operation, CancellationToken cancellation,
        Action? reset = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            cancellation.ThrowIfCancellationRequested();
            try { return await operation(); }
            catch (Exception error) when (!cancellation.IsCancellationRequested && IsTransient(error) &&
                attempt < options.Retries)
            {
                reset?.Invoke();
                var seconds = Math.Min(30, Math.Pow(2, attempt));
                if (error is TransientHttpException http && http.Delay != null)
                    seconds = Math.Clamp(http.Delay.Value.TotalSeconds, 0, 60);
                if (error is TransientHttpException { Reason: not null })
                    seconds = Math.Max(1, seconds);
                progress.Phase($"attesa retry {attempt + 1}/{options.Retries}");
                var cause = error is TransientHttpException response ?
                    $"HTTP {(int)response.Status}" + (response.Reason == null ? "" : $"; motivo={response.Reason}") :
                    error.GetType().Name;
                progress.Detail($"nuovo tentativo fra {seconds:0.0}s; causa={cause}");
                await Task.Delay(TimeSpan.FromSeconds(seconds + Random.Shared.NextDouble() / 4), cancellation);
                progress.Phase("ripresa operazione di rete");
            }
        }
    }

    private static bool IsTransient(Exception error) => error is IOException or SocketException or
        HttpRequestException or TaskCanceledException or TransientHttpException or TimeoutException or
        MailKit.Net.Imap.ImapProtocolException;
}

internal sealed class TransientHttpException(HttpStatusCode status, TimeSpan? delay, string? reason = null) : Exception
{
    public HttpStatusCode Status { get; } = status;
    public TimeSpan? Delay { get; } = delay;
    public string? Reason { get; } = reason;
}
