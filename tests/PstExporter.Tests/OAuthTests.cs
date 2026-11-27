using System.Net;
using System.Text.Json;
using PstExporter;
using static Tests;

internal static class OAuthTests
{
    private const string ClientSecret = "private-client+secret&=";
    private const string RefreshToken = "private-refresh+token&=";

    private sealed class Clock : TimeProvider
    {
        private long timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => timestamp;
        public void Advance(TimeSpan duration) => timestamp += duration.Ticks;
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Grants { get; private set; }
        public int Gets { get; private set; }
        public string ExpectedRefresh { get; set; } = RefreshToken;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            if (request.Method == HttpMethod.Post)
            {
                Grants++;
                Check(request.RequestUri!.AbsoluteUri == "https://oauth2.googleapis.com/token",
                    "Refresh token sent outside the fixed Google endpoint");
                Check(request.Headers.Authorization == null, "Bearer leaked to token endpoint");
                var encoded = await request.Content!.ReadAsStringAsync(cancellation);
                var fields = encoded.Split('&').Select(field => field.Split('=', 2)).ToDictionary(
                    pair => Uri.UnescapeDataString(pair[0].Replace('+', ' ')),
                    pair => Uri.UnescapeDataString(pair[1].Replace('+', ' ')));
                Check(fields["grant_type"] == "refresh_token" && fields["client_id"] == "synthetic-client");
                Check(fields["client_secret"] == ClientSecret && fields["refresh_token"] == ExpectedRefresh,
                    "Secrets not correctly form encoded");
            }
            else
            {
                Gets++;
                Check(request.Method == HttpMethod.Get && request.RequestUri!.Host == "gmail.googleapis.com",
                    "Mailbox requests must remain read-only at the approved origin");
            }
            return await respond(request);
        }
    }

    private static Options Configure(Temp temp, string shape = "web")
    {
        var client = Path.Combine(temp.Root, "client.json");
        File.WriteAllText(client, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            [shape] = new
            {
                client_id = "synthetic-client",
                client_secret = ClientSecret,
                token_uri = "https://evil.invalid/steal"
            }
        }));
        var refresh = Path.Combine(temp.Root, "refresh");
        File.WriteAllText(refresh, RefreshToken + "\n");
        return Options.Parse(["--provider", "gmail", "--user", "synthetic@example.invalid",
            "--output", Path.Combine(temp.Root, "result.pst"), "--license", "synthetic.lic",
            "--oauth-client-file", client, "--refresh-token-file", refresh, "--verbose", "--retries", "1"]);
    }

    private static HttpResponseMessage Token(string token = "access-one", int seconds = 3600) =>
        Json(new { access_token = token, token_type = "Bearer", expires_in = seconds });

    private static async Task AssertSafeFailure(Func<Task> operation)
    {
        try { await operation(); }
        catch (ExportException error)
        {
            var safe = PstExporter.Program.SafeError(error);
            Check(!safe.Contains(ClientSecret) && !safe.Contains(RefreshToken) && !safe.Contains("private-response"));
            return;
        }
        throw new Exception("Expected permanent OAuth failure");
    }

    private static async Task Configuration()
    {
        using var temp = new Temp();
        var options = Configure(temp);
        var args = new[] { "--provider", "gmail", "--user", options.User, "--output", options.Output,
            "--license", options.License, "--oauth-client-file", options.OAuthClientFile!,
            "--refresh-token-env", "SYNTHETIC_REFRESH" };
        Check(Options.Parse(args).RefreshOAuth);
        Check(options.Fingerprint() == temp.Options().Fingerprint(), "Auth change invalidated mailbox resume identity");
        foreach (var invalid in new[]
        {
            args.Concat(new[] { "--token-env", "OTHER" }).ToArray(),
            args.Where(value => value != "--oauth-client-file" && value != options.OAuthClientFile).ToArray(),
            args.Select(value => value == "gmail" ? "m365" : value).ToArray(),
            args.Select(value => value == "gmail" ? "imap" : value).Concat(new[] { "--host", "imap.invalid" }).ToArray(),
            args.Select(value => value == "--refresh-token-env" ? "--token-env" : value).ToArray()
        })
            await Throws(() => Task.Run(() => Options.Parse(invalid)));
        var csv = Path.Combine(temp.Root, "jobs.csv");
        string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        File.WriteAllText(csv, "provider,user,output,refresh_token_file\n" +
            $"gmail,{options.User},{Quote(options.Output)},{Quote(options.CredentialValue)}\n");
        var plan = Batch.Prepare(["--csv", csv, "--license", options.License,
            "--oauth-client-file", options.OAuthClientFile!]);
        Check(Options.Parse(plan.Commands.Single()).RefreshOAuth, "CSV lost refresh credentials");
        Check(!string.Join(' ', plan.Commands.Single()).Contains(RefreshToken), "CSV child arguments contain secrets");
    }

    private static async Task ExpiryAndCache()
    {
        using var temp = new Temp();
        var options = Configure(temp, "installed");
        var clock = new Clock();
        var logs = new StringWriter();
        var grants = 0;
        var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Post)
                return Task.FromResult(Token("access-" + ++grants));
            Check(request.Headers.Authorization?.Parameter == "access-" + grants);
            return Task.FromResult(Json(new { ok = true }));
        });
        using var progress = new Progress(options, logs);
        using var api = new HttpApi("https://gmail.googleapis.com/", options, progress, handler, clock);
        await api.Bytes("/first", default);
        clock.Advance(TimeSpan.FromSeconds(3500));
        await api.Bytes("/cached", default);
        Check(grants == 1, "Cached token renewed on every request");
        clock.Advance(TimeSpan.FromSeconds(40));
        await api.Bytes("/early-renewal", default);
        Check(grants == 2, "Token not renewed before its one-hour expiry");
        handler.ExpectedRefresh = "private-rotated-refresh";
        File.WriteAllText(options.CredentialValue, handler.ExpectedRefresh);
        clock.Advance(TimeSpan.FromDays(3));
        await api.Bytes("/days-later", default);
        Check(grants == 3 && handler.Gets == 4, "Multi-day renewal failed");
        Check(logs.ToString().Contains("rinnovo automatico") && !logs.ToString().Contains(ClientSecret) &&
            !logs.ToString().Contains(RefreshToken) && !logs.ToString().Contains(handler.ExpectedRefresh) &&
            !logs.ToString().Contains("access-"));
        File.WriteAllText(options.OAuthClientFile!, "{\"installed\":{}}");
        clock.Advance(TimeSpan.FromHours(1));
        await AssertSafeFailure(() => api.Bytes("/changed-client", default));
        Check(grants == 3, "Changed client file not revalidated on renewal");
    }

    private static async Task UnauthorizedAndLimits()
    {
        using var temp = new Temp();
        var options = Configure(temp);
        using var progress = new Progress(options, TextWriter.Null);
        foreach (var status in new[] { HttpStatusCode.OK, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden })
        {
            var gets = 0;
            var handler = new Handler(request => Task.FromResult(request.Method == HttpMethod.Post ? Token() :
                Json(new { ok = true }, ++gets == 1 ? (status == HttpStatusCode.Forbidden ? status :
                    HttpStatusCode.Unauthorized) : status)));
            using var api = new HttpApi("https://gmail.googleapis.com/", options, progress, handler);
            if (status == HttpStatusCode.OK)
                await api.Bytes("/recover-401", default);
            else
                await AssertSafeFailure(() => api.Bytes("/no-loop", default));
            Check(handler.Grants == (status == HttpStatusCode.Forbidden ? 1 : 2),
                "401 renewal loop or forbidden request incorrectly retried");
            Check(gets == (status == HttpStatusCode.Forbidden ? 1 : 2));
        }
    }

    private static async Task FailuresAndRetries()
    {
        using var temp = new Temp();
        var options = Configure(temp);
        using var progress = new Progress(options, TextWriter.Null);
        foreach (var status in new[] { (HttpStatusCode)429, HttpStatusCode.ServiceUnavailable })
        {
            var grants = 0;
            var handler = new Handler(request =>
            {
                if (request.Method != HttpMethod.Post) return Task.FromResult(Json(new { ok = true }));
                if (++grants != 1) return Task.FromResult(Token());
                var response = Json(new { error = "private-response" }, status);
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                return Task.FromResult(response);
            });
            using var api = new HttpApi("https://gmail.googleapis.com/", options, progress, handler);
            await api.Bytes("/retry-grant", default);
            Check(grants == 2 && handler.Gets == 1, "Token endpoint failure did not use bounded retries");
        }
        foreach (var error in new[] { "invalid_grant", "invalid_client", "private-response" })
        {
            var handler = new Handler(_ => Task.FromResult(Json(new { error, error_description = RefreshToken },
                HttpStatusCode.BadRequest)));
            using var api = new HttpApi("https://gmail.googleapis.com/", options, progress, handler);
            await AssertSafeFailure(() => api.Bytes("/revoked", default));
            Check(handler.Grants == 1 && handler.Gets == 0, "Permanent grant failure retried or contacted mailbox");
        }
        var unavailable = new Handler(_ =>
        {
            var response = Json(new { error = "private-response" }, HttpStatusCode.ServiceUnavailable);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
            return Task.FromResult(response);
        });
        using (var api = new HttpApi("https://gmail.googleapis.com/", options, progress, unavailable))
        {
            try { await api.Bytes("/exhausted-grant", default); throw new Exception("Retry limit ignored"); }
            catch (TransientHttpException) { }
        }
        Check(unavailable.Grants == options.Retries + 1 && unavailable.Gets == 0, "Nested token retries exceeded the budget");
        foreach (var response in new Func<HttpResponseMessage>[]
        {
            () => Json(new { access_token = RefreshToken, token_type = "Bearer", expires_in = 0 }),
            () => Json(new { access_token = RefreshToken, token_type = "unexpected", expires_in = 3600 }),
            () => Json(new { access_token = RefreshToken }),
            () => new(HttpStatusCode.OK) { Content = new StringContent("private-response") },
            () => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://evil.invalid/steal") },
                Content = new StringContent("{}") }
        })
        {
            var handler = new Handler(_ => Task.FromResult(response()));
            using var api = new HttpApi("https://gmail.googleapis.com/", options, progress, handler);
            await AssertSafeFailure(() => api.Bytes("/invalid-token-response", default));
            Check(handler.Grants == 1 && handler.Gets == 0);
        }
        File.WriteAllText(options.OAuthClientFile!, "{\"private-response\": \"secret\"}");
        var untouched = new Handler(_ => throw new Exception("Invalid client reached network"));
        using (var api = new HttpApi("https://gmail.googleapis.com/", options, progress, untouched))
            await AssertSafeFailure(() => api.Bytes("/bad-client", default));
        Check(untouched.Grants == 0 && untouched.Gets == 0);
    }

    private static async Task EnvironmentAndCancellation()
    {
        using var temp = new Temp();
        var options = Configure(temp);
        var name = "PST_EXPORTER_TEST_REFRESH_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(name, RefreshToken);
        try
        {
            var handler = new Handler(request => Task.FromResult(request.Method == HttpMethod.Post ? Token() : Json(new { ok = true })));
            using var progress = new Progress(options, TextWriter.Null);
            using var api = new HttpApi("https://gmail.googleapis.com/",
                options with { CredentialOption = "--refresh-token-env", CredentialValue = name }, progress, handler);
            await api.Bytes("/from-env", default);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Throws(() => api.Bytes("/cancelled", cancellation.Token));
            Check(handler.Grants == 1 && handler.Gets == 1, "Cancellation reached the token endpoint");
        }
        finally { Environment.SetEnvironmentVariable(name, null); }
    }

    private static async Task Acquisition()
    {
        using var temp = new Temp();
        var options = Configure(temp);
        var clock = new Clock();
        var raw = Convert.ToBase64String(Mime());
        var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Post) return Task.FromResult(Token());
            var url = request.RequestUri!.PathAndQuery;
            if (url.EndsWith("/labels"))
                return Task.FromResult(Json(new { labels = new[] { new { id = "INBOX", name = "INBOX", type = "system" } } }));
            if (url.Contains("format=raw"))
            {
                clock.Advance(TimeSpan.FromHours(2));
                return Task.FromResult(Json(new
                {
                    id = url.Contains("/one?") ? "one" : "two",
                    raw,
                    internalDate = "1767268800000",
                    labelIds = new[] { "INBOX" }
                }));
            }
            return Task.FromResult(Json(new { messages = new[] { new { id = "one" }, new { id = "two" } } }));
        });
        using var progress = new Progress(options, TextWriter.Null);
        using var workspace = new Workspace(options);
        using var source = new GmailSource(options, progress, handler, clock);
        await source.Acquire(workspace, default);
        Check(workspace.Count == 2 && workspace.SourceComplete && handler.Grants == 2,
            "Mailbox acquisition did not continue across token expiry");
    }

    public static async Task Run()
    {
        await Configuration();
        await ExpiryAndCache();
        await UnauthorizedAndLimits();
        await FailuresAndRetries();
        await EnvironmentAndCancellation();
        await Acquisition();
    }
}
