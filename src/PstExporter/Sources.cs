using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;

namespace PstExporter;

internal interface IMailboxSource : IDisposable
{
    Task Acquire(Workspace workspace, CancellationToken cancellation);
}

internal sealed class HttpApi : IDisposable
{
    private readonly HttpClient client;
    private readonly string origin;
    private readonly Secret secret;
    private readonly Retry retry;
    private readonly GmailOAuth? oauth;
    private readonly Progress progress;

    public HttpApi(string origin, Options options, Progress progress, HttpMessageHandler? handler = null,
        TimeProvider? clock = null)
    {
        if (options.RefreshOAuth && (options.Provider != "gmail" || origin != "https://gmail.googleapis.com/"))
            throw new ExportException("Il rinnovo OAuth automatico e disponibile soltanto per Gmail API.");
        this.origin = origin;
        this.progress = progress;
        secret = new Secret(options);
        retry = new Retry(options, progress);
        client = handler == null ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) :
            new HttpClient(handler);
        client.Timeout = TimeSpan.FromSeconds(options.Timeout);
        if (options.RefreshOAuth)
            oauth = new GmailOAuth(client, options, progress, clock ?? TimeProvider.System);
    }

    public async Task<JsonDocument> Json(string path, CancellationToken cancellation) =>
        JsonDocument.Parse(await Bytes(path, cancellation));

    public Task<byte[]> Bytes(string path, CancellationToken cancellation)
    {
        var renewedAfterUnauthorized = false;
        return retry.Run(async () =>
        {
            var uri = new Uri(new Uri(origin), path);
            if (uri.Scheme != "https" || uri.Host != new Uri(origin).Host || uri.Port != 443 ||
                uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
                throw new ExportException("Il provider ha restituito un URL non autorizzato.");
            while (true)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
                    oauth == null ? secret.Read() : await oauth.Get(cancellation));
                request.Headers.TryAddWithoutValidation("Prefer", "IdType=\"ImmutableId\"");
                using var response = await client.SendAsync(request, cancellation);
                if (response.StatusCode == HttpStatusCode.Unauthorized && oauth != null && !renewedAfterUnauthorized)
                {
                    progress.Detail("HTTP 401: tentativo di rinnovo OAuth prima di ripetere la richiesta.");
                    renewedAfterUnauthorized = true;
                    oauth.Invalidate();
                    continue;
                }
                var gmailError = !response.IsSuccessStatusCode && origin == "https://gmail.googleapis.com/" ?
                    await GmailApiError.Read(response, cancellation) : null;
                var detail = gmailError == null ? "" : $"; motivo={gmailError.Reason}";
                if (!response.IsSuccessStatusCode)
                    progress.Detail($"Risposta provider: HTTP {(int)response.StatusCode}{detail}");
                if (response.StatusCode == HttpStatusCode.Forbidden && gmailError?.RateLimited == true)
                    throw new TransientHttpException(response.StatusCode, RetryDelay(response), gmailError.Reason);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                    throw new ExportException($"Autenticazione OAuth rifiutata (HTTP 401{detail}): verificare token, scope e consenso, poi usare --resume.");
                if (response.StatusCode == HttpStatusCode.Forbidden)
                    throw new ExportException($"Accesso o quota rifiutati (HTTP 403{detail}): " +
                        (gmailError?.Reason switch
                        {
                            "dailyLimitExceeded" => "verificare la quota giornaliera del progetto Google Cloud.",
                            "domainPolicy" => "verificare le policy Gmail con l'amministratore Workspace.",
                            "insufficientPermissions" or "ACCESS_TOKEN_SCOPE_INSUFFICIENT" => "verificare lo scope gmail.readonly e ottenere un nuovo consenso.",
                            "QUOTA_EXCEEDED" => "verificare le quote del progetto Google Cloud.",
                            _ => "verificare autorizzazioni e quote del provider."
                        }) + " Checkpoint conservato; riprendere con --resume dopo la correzione.");
                ThrowIfTransient(response);
                if (!response.IsSuccessStatusCode)
                    throw new ExportException($"Richiesta al provider fallita (HTTP {(int)response.StatusCode}{detail}); checkpoint conservato.");
                return await response.Content.ReadAsByteArrayAsync(cancellation);
            }
        }, cancellation);
    }

    internal static void ThrowIfTransient(HttpResponseMessage response)
    {
        if ((int)response.StatusCode == 429 || (int)response.StatusCode >= 500)
            throw new TransientHttpException(response.StatusCode, RetryDelay(response));
    }

    private static TimeSpan? RetryDelay(HttpResponseMessage response) =>
        response.Headers.RetryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow :
        response.Headers.RetryAfter?.Delta;

    public void Dispose() => client.Dispose();
}

internal sealed record GmailApiError(string Reason, bool RateLimited)
{
    public static async Task<GmailApiError> Read(HttpResponseMessage response, CancellationToken cancellation)
    {
        const string unknown = "non riconosciuto";
        var body = await response.Content.ReadAsByteArrayAsync(cancellation);
        if (body.Length > 65536)
            return new(unknown, false);
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object)
                return new(unknown, false);
            string SafeReason(JsonElement value) => (value.ValueKind == JsonValueKind.String ? value.GetString() : null) switch
            {
                "rateLimitExceeded" or "userRateLimitExceeded" or "dailyLimitExceeded" or "domainPolicy" or
                "insufficientPermissions" or "authError" or "badRequest" or "notFound" or "backendError" or
                "RATE_LIMIT_EXCEEDED" or "QUOTA_EXCEEDED" or "ACCESS_TOKEN_SCOPE_INSUFFICIENT" or
                "ACCESS_TOKEN_EXPIRED" or "ACCESS_TOKEN_INVALID" or "CREDENTIALS_MISSING" or
                "UNAUTHENTICATED" or "PERMISSION_DENIED" or "RESOURCE_EXHAUSTED" or "INVALID_ARGUMENT" or
                "NOT_FOUND" or "INTERNAL" or "UNAVAILABLE" => value.GetString()!,
                _ => unknown
            };
            var found = new List<string>();
            void Collect(JsonElement entries, bool rpc)
            {
                if (entries.ValueKind != JsonValueKind.Array)
                    return;
                foreach (var entry in entries.EnumerateArray())
                {
                    if (rpc && (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("@type", out var type) ||
                        type.ValueKind != JsonValueKind.String || type.GetString() != "type.googleapis.com/google.rpc.ErrorInfo"))
                        continue;
                    found.Add(entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("reason", out var reason) ?
                        SafeReason(reason) : unknown);
                }
            }
            if (error.TryGetProperty("errors", out var errors))
                Collect(errors, false);
            if (error.TryGetProperty("details", out var details))
                Collect(details, true);
            if (found.Count == 0 && error.TryGetProperty("status", out var status))
                found.Add(SafeReason(status));
            var reasons = found.Distinct(StringComparer.Ordinal).ToArray();
            return reasons.Length == 0 ? new(unknown, false) :
                new(string.Join(',', reasons), reasons.All(reason => reason is "rateLimitExceeded" or "userRateLimitExceeded" or "RATE_LIMIT_EXCEEDED"));
        }
        catch (JsonException) { return new(unknown, false); }
    }
}

internal sealed record GmailLabel(string Id, string Name, bool System);

internal sealed class GmailSource(Options options, Progress progress, HttpMessageHandler? handler = null,
    TimeProvider? clock = null) : IMailboxSource
{
    private readonly HttpApi api = new("https://gmail.googleapis.com/", options, progress, handler, clock);
    private readonly string userPath = "gmail/v1/users/" + Uri.EscapeDataString(options.User);

    internal static (string[][] Folders, string[] Categories) Destinations(
        IEnumerable<GmailLabel> labels, string mode, string multiple)
    {
        var ordered = labels.OrderBy(label => label.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(label => label.Name, StringComparer.Ordinal).ToArray();
        if (mode == "categories")
            return ([["Inbox"]], ordered.Select(label => label.Name).ToArray());
        var custom = ordered.Where(label => !label.System);
        if (multiple == "first")
            custom = custom.Take(1);
        var folders = custom.Select(label => new[] { "Inbox" }.Concat(label.Name.Split('/')).ToArray()).ToArray();
        return (folders.Length == 0 ? [["Inbox"]] : folders, []);
    }

    public async Task Acquire(Workspace workspace, CancellationToken cancellation)
    {
        progress.Phase("elenco etichette Gmail");
        using var labelResponse = await api.Json(userPath + "/labels", cancellation);
        var labels = labelResponse.RootElement.GetProperty("labels").EnumerateArray().Select(label =>
            new GmailLabel(label.GetProperty("id").GetString()!, label.GetProperty("name").GetString()!,
                label.GetProperty("type").GetString() == "system")).ToArray();
        var byId = labels.ToDictionary(label => label.Id, StringComparer.Ordinal);
        var selected = options.Folders.Length == 0 ? [] :
            options.Folders.Select(name => labels.SingleOrDefault(label => label.Name == name || label.Id == name) ??
                throw new ExportException("Un'etichetta Gmail richiesta non esiste.")).ToArray();
        var folderLabels = selected.Length == 0 ? labels : selected;
        workspace.SetFolders(options.GmailLabels == "categories" ? [["Inbox"]] :
            new[] { new[] { "Inbox" } }.Concat(folderLabels.Where(label => !label.System)
                .Select(label => new[] { "Inbox" }.Concat(label.Name.Split('/')).ToArray())).ToArray());
        string?[] filters = selected.Length == 0 ? [null] : selected.Select(label => (string?)label.Id).ToArray();
        foreach (var filter in filters)
        {
            string? page = null;
            var pageTokens = new HashSet<string>();
            do
            {
                progress.Phase("elenco messaggi Gmail");
                var query = userPath + "/messages?maxResults=100&includeSpamTrash=true";
                if (filter != null)
                    query += "&labelIds=" + Uri.EscapeDataString(filter);
                if (page != null)
                    query += "&pageToken=" + Uri.EscapeDataString(page);
                using var response = await api.Json(query, cancellation);
                if (response.RootElement.TryGetProperty("messages", out var messages))
                    foreach (var entry in messages.EnumerateArray())
                    {
                        var id = entry.GetProperty("id").GetString()!;
                        if (workspace.Contains(id))
                            continue;
                        progress.Phase("download messaggio Gmail");
                        using var message = await api.Json(userPath + "/messages/" + Uri.EscapeDataString(id) + "?format=raw", cancellation);
                        var root = message.RootElement;
                        if (root.GetProperty("id").GetString() != id)
                            throw new ExportException("Identificatore Gmail della risposta diverso da quello richiesto.");
                        var ids = root.GetProperty("labelIds").EnumerateArray().Select(label => label.GetString()!).ToArray();
                        if (ids.Any(label => !byId.ContainsKey(label)))
                            throw new ExportException("Le etichette sono cambiate durante l'esportazione; riprendere il lavoro.");
                        var (folders, categories) = Destinations(ids.Select(label => byId[label]), options.GmailLabels, options.GmailMultiple);
                        var encoded = root.GetProperty("raw").GetString()!.Replace('-', '+').Replace('_', '/');
                        var raw = Convert.FromBase64String(encoded.PadRight((encoded.Length + 3) / 4 * 4, '='));
                        var received = DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(root.GetProperty("internalDate").GetString()!,
                            System.Globalization.CultureInfo.InvariantCulture));
                        using var content = new MemoryStream(raw, false);
                        await workspace.Store(new Item(id, folders, categories, !ids.Contains("UNREAD"), ids.Contains("DRAFT"), received),
                            content, cancellation);
                        progress.Acquired(workspace.Count, workspace.Bytes);
                    }
                page = response.RootElement.TryGetProperty("nextPageToken", out var next) ? next.GetString() : null;
                if (page != null && !pageTokens.Add(page))
                    throw new ExportException("Paginazione Gmail non valida.");
            } while (page != null);
        }
        workspace.CompleteSource();
    }

    public void Dispose() => api.Dispose();
}

internal sealed record GraphFolder(string Id, string[] Path);

internal sealed class GraphSource(Options options, Progress progress, HttpMessageHandler? handler = null) : IMailboxSource
{
    private readonly HttpApi api = new("https://graph.microsoft.com/", options, progress, handler);
    private readonly string userPath = "v1.0/users/" + Uri.EscapeDataString(options.User);
    private readonly HashSet<string> folderIds = new(StringComparer.Ordinal);

    private async Task ListFolders(string url, string[] parent, List<GraphFolder> result, CancellationToken cancellation)
    {
        var pages = new HashSet<string>();
        string? page = url;
        while (page != null)
        {
            if (!pages.Add(page))
                throw new ExportException("Paginazione cartelle Microsoft 365 non valida.");
            using var response = await api.Json(page, cancellation);
            foreach (var folder in response.RootElement.GetProperty("value").EnumerateArray())
            {
                var id = folder.GetProperty("id").GetString()!;
                if (!folderIds.Add(id))
                    throw new ExportException("Gerarchia cartelle Microsoft 365 duplicata o ciclica.");
                var path = parent.Append(folder.GetProperty("displayName").GetString()!).ToArray();
                result.Add(new GraphFolder(id, path));
                if (folder.GetProperty("childFolderCount").GetInt32() > 0)
                    await ListFolders(userPath + "/mailFolders/" + Uri.EscapeDataString(id) +
                        "/childFolders?includeHiddenFolders=true&$select=id,displayName,childFolderCount&$top=100",
                        path, result, cancellation);
            }
            page = response.RootElement.TryGetProperty("@odata.nextLink", out var next) ? next.GetString() : null;
        }
    }

    public async Task Acquire(Workspace workspace, CancellationToken cancellation)
    {
        progress.Phase("elenco cartelle Microsoft 365");
        folderIds.Clear();
        var folders = new List<GraphFolder>();
        await ListFolders(userPath + "/mailFolders?includeHiddenFolders=true&$select=id,displayName,childFolderCount&$top=100",
            [], folders, cancellation);
        var selected = options.Folders.Length == 0 ? folders.ToArray() : options.Folders.Select(name =>
            folders.SingleOrDefault(folder => string.Join('/', folder.Path) == name) ??
                throw new ExportException("Una cartella Microsoft 365 richiesta non esiste.")).ToArray();
        workspace.SetFolders(selected.Select(folder => folder.Path).ToArray());
        foreach (var folder in selected)
        {
            var pages = new HashSet<string>();
            string? page = userPath + "/mailFolders/" + Uri.EscapeDataString(folder.Id) +
                "/messages?$select=id,isRead,isDraft,receivedDateTime,categories&$top=100";
            while (page != null)
            {
                if (!pages.Add(page))
                    throw new ExportException("Paginazione Microsoft 365 non valida.");
                progress.Phase("elenco messaggi Microsoft 365");
                using var response = await api.Json(page, cancellation);
                foreach (var message in response.RootElement.GetProperty("value").EnumerateArray())
                {
                    var id = message.GetProperty("id").GetString()!;
                    if (workspace.Contains(id))
                        continue;
                    progress.Phase("download messaggio Microsoft 365");
                    var raw = await api.Bytes(userPath + "/messages/" + Uri.EscapeDataString(id) + "/$value", cancellation);
                    var categories = message.GetProperty("categories").EnumerateArray().Select(value => value.GetString()!).ToArray();
                    var receivedValue = message.GetProperty("receivedDateTime");
                    DateTimeOffset? received = receivedValue.ValueKind == JsonValueKind.Null ? null :
                        DateTimeOffset.Parse(receivedValue.GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                    using var content = new MemoryStream(raw, false);
                    await workspace.Store(new Item(id, [folder.Path], categories, message.GetProperty("isRead").GetBoolean(),
                        message.GetProperty("isDraft").GetBoolean(), received), content, cancellation);
                    progress.Acquired(workspace.Count, workspace.Bytes);
                }
                page = response.RootElement.TryGetProperty("@odata.nextLink", out var next) ? next.GetString() : null;
            }
        }
        workspace.CompleteSource();
    }

    public void Dispose() => api.Dispose();
}

internal sealed class ImapSource(Options options, Progress progress, Func<ImapClient>? clientFactory = null) : IMailboxSource
{
    private ImapClient? client;
    private readonly Retry retry = new(options, progress);
    private readonly Secret secret = new(options);

    private void Reset() { client?.Dispose(); client = null; }

    private async Task<ImapClient> Connected(CancellationToken cancellation)
    {
        if (client?.IsAuthenticated == true)
            return client;
        Reset();
        client = clientFactory?.Invoke() ?? new ImapClient();
        client.Timeout = checked(options.Timeout * 1000);
        await client.ConnectAsync(options.Host!, options.Port, SecureSocketOptions.SslOnConnect, cancellation);
        if (options.OAuth)
            await client.AuthenticateAsync(new SaslMechanismOAuth2(options.User, secret.Read()), cancellation);
        else
            await client.AuthenticateAsync(options.User, secret.Read(), cancellation);
        return client;
    }

    private async Task<IMailFolder> Open(string name, Workspace workspace, CancellationToken cancellation)
    {
        var connection = await Connected(cancellation);
        var folder = await connection.GetFolderAsync(name, cancellation);
        if (!folder.IsOpen)
            await folder.OpenAsync(FolderAccess.ReadOnly, cancellation);
        workspace.Generation(name, folder.UidValidity.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return folder;
    }

    public async Task Acquire(Workspace workspace, CancellationToken cancellation)
    {
        progress.Phase("connessione IMAP e elenco cartelle");
        var all = await retry.Run(async () =>
        {
            var connection = await Connected(cancellation);
            var result = new List<(string Name, string[] Path)>();
            foreach (var ns in connection.PersonalNamespaces)
                foreach (var folder in await connection.GetFoldersAsync(ns, false, cancellation))
                    if ((folder.Attributes & (FolderAttributes.NoSelect | FolderAttributes.NonExistent)) == 0)
                        result.Add((folder.FullName, folder.DirectorySeparator == '\0' ? [folder.FullName] :
                            folder.FullName.Split(folder.DirectorySeparator)));
            return result;
        }, cancellation, Reset);
        var selected = options.Folders.Length == 0 ? all.ToArray() : options.Folders.Select(name =>
            all.SingleOrDefault(folder => folder.Name == name) is var match && match.Name != null ? match :
                throw new ExportException("Una cartella IMAP richiesta non esiste.")).ToArray();
        workspace.SetFolders(selected.Select(folder => folder.Path).ToArray());
        foreach (var description in selected)
        {
            progress.Phase("elenco UID IMAP");
            var listing = await retry.Run(async () =>
            {
                var folder = await Open(description.Name, workspace, cancellation);
                var uids = await folder.SearchAsync(SearchQuery.All, cancellation);
                return (Validity: folder.UidValidity, Uids: uids);
            }, cancellation, Reset);
            string Id(UniqueId uid) => description.Name + ":" + listing.Validity + ":" + uid.Id;
            foreach (var batch in listing.Uids.Where(uid => !workspace.Contains(Id(uid))).Chunk(100))
            {
                progress.Phase("lettura metadati IMAP");
                var summaries = await retry.Run(async () =>
                {
                    var current = await Open(description.Name, workspace, cancellation);
                    return await current.FetchAsync(batch, MessageSummaryItems.Flags | MessageSummaryItems.InternalDate, cancellation);
                }, cancellation, Reset);
                var metadata = summaries.Where(summary => summary.UniqueId.IsValid).GroupBy(summary => summary.UniqueId.Id)
                    .ToDictionary(group => group.Key, group => group.Last());
                if (batch.Any(uid => !metadata.ContainsKey(uid.Id)))
                    throw new ExportException("Un messaggio IMAP non è più disponibile.");
                foreach (var uid in batch)
                {
                    progress.Phase("download messaggio IMAP");
                    await retry.Run(async () =>
                    {
                        var current = await Open(description.Name, workspace, cancellation);
                        var summary = metadata[uid.Id];
                        using var content = await current.GetStreamAsync(uid, cancellation);
                        await workspace.Store(new Item(Id(uid), [description.Path], [],
                            (summary.Flags.GetValueOrDefault() & MessageFlags.Seen) != 0,
                            (summary.Flags.GetValueOrDefault() & MessageFlags.Draft) != 0, summary.InternalDate), content, cancellation);
                        return true;
                    }, cancellation, Reset);
                    progress.Acquired(workspace.Count, workspace.Bytes);
                }
            }
        }
        workspace.CompleteSource();
    }

    public void Dispose() => Reset();
}
