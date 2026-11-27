using System.Text.Json;

namespace PstExporter;

internal sealed class GmailOAuth(HttpClient client, Options options, Progress progress, TimeProvider clock)
{
    private readonly Secret refreshToken = new(options);
    private string? accessToken;
    private long acquiredAt;
    private TimeSpan refreshAfter;

    public void Invalidate() => accessToken = null;

    public async Task<string> Get(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (accessToken != null && clock.GetElapsedTime(acquiredAt) < refreshAfter)
            return accessToken;
        Invalidate();
        var credentials = ReadClient();
        var refresh = refreshToken.Read();
        if (!Valid(refresh))
            throw new ExportException("Refresh token Gmail assente o non valido.");
        progress.Detail("rinnovo automatico del token OAuth Gmail");
        var started = clock.GetTimestamp();
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = credentials.Id,
                ["client_secret"] = credentials.Secret,
                ["refresh_token"] = refresh,
                ["grant_type"] = "refresh_token"
            })
        };
        using var response = await client.SendAsync(request, cancellation);
        HttpApi.ThrowIfTransient(response);
        var body = await response.Content.ReadAsStringAsync(cancellation);
        if (body.Length > 65536)
            throw new ExportException("Risposta OAuth Gmail troppo grande.");
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (!response.IsSuccessStatusCode)
            {
                var error = root.TryGetProperty("error", out var value) && value.ValueKind == JsonValueKind.String ?
                    value.GetString() : null;
                throw new ExportException(error switch
                {
                    "invalid_grant" => "Refresh token Gmail scaduto, revocato o non valido: ottenere un nuovo consenso offline, aggiornare la credenziale e usare --resume.",
                    "invalid_client" => "Client OAuth Gmail non valido: verificare il JSON del client e la corrispondenza con il refresh token.",
                    _ => $"Rinnovo OAuth Gmail fallito (HTTP {(int)response.StatusCode}); checkpoint conservato."
                });
            }
            var token = root.GetProperty("access_token").GetString();
            var type = root.GetProperty("token_type").GetString();
            var seconds = root.GetProperty("expires_in").GetInt32();
            if (!Valid(token) || !string.Equals(type, "Bearer", StringComparison.OrdinalIgnoreCase) || seconds <= 0)
                throw new ExportException("Risposta OAuth Gmail priva di un token Bearer valido o della sua scadenza.");
            acquiredAt = started;
            refreshAfter = TimeSpan.FromSeconds(seconds - Math.Min(60, seconds / 10.0));
            accessToken = token;
            return token!;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or
            KeyNotFoundException or FormatException)
        {
            throw new ExportException("Risposta OAuth Gmail non valida; dettagli sensibili omessi.");
        }
    }

    private (string Id, string Secret) ReadClient()
    {
        try
        {
            if (new FileInfo(options.OAuthClientFile!).Length > 65536)
                throw new ExportException("Il JSON del client OAuth Gmail e troppo grande.");
            using var json = JsonDocument.Parse(File.ReadAllText(options.OAuthClientFile!));
            var root = json.RootElement;
            var hasWeb = root.TryGetProperty("web", out var web);
            var hasInstalled = root.TryGetProperty("installed", out var installed);
            if (hasWeb == hasInstalled)
                throw new ExportException("Usare il JSON di un client OAuth Google web o installed, non di un service account.");
            var config = hasWeb ? web : installed;
            var id = config.GetProperty("client_id").GetString();
            var secret = config.GetProperty("client_secret").GetString();
            if (!Valid(id) || !Valid(secret))
                throw new ExportException("Il JSON del client OAuth Gmail non contiene client_id e client_secret validi.");
            return (id!, secret!);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new ExportException("JSON del client OAuth Gmail non valido; dettagli sensibili omessi.");
        }
    }

    private static bool Valid(string? value) => !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 65536 && !value.Contains('\r') && !value.Contains('\n');
}
