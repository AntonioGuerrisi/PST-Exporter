using System.Net;
using System.Text;
using System.Text.Json;
using Aspose.Email.Mapi;
using Aspose.Email.Storage.Pst;
using PstExporter;

internal static class Tests
{
    private static readonly DateTimeOffset Received = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    internal static byte[] Mime(int bodySize = 0) => Encoding.UTF8.GetBytes(
        "From: Alice <alice@example.invalid>\r\nTo: Bob <bob@example.invalid>\r\n" +
        "Subject: =?utf-8?B?U3ludGhldGljIMOg?=\r\nDate: Thu, 1 Jan 2026 12:00:00 +0000\r\n" +
        "Message-ID: <synthetic@example.invalid>\r\nMIME-Version: 1.0\r\n" +
        "Content-Type: multipart/mixed; boundary=synthetic\r\n\r\n" +
        "--synthetic\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nHello synthetic.\r\n" +
        new string('x', bodySize) + "\r\n--synthetic\r\nContent-Type: application/octet-stream\r\n" +
        "Content-Disposition: attachment; filename=test.bin\r\nContent-Transfer-Encoding: base64\r\n\r\n" +
        "AAECAwQF\r\n--synthetic--\r\n");

    internal static Item Message(string id, string[][]? folders = null) =>
        new(id, folders ?? [["Inbox"]], ["Synthetic", "Categoria \u00e8"], true, false, Received);

    internal static void Check(bool value, string message = "Assertion failed")
    {
        if (!value) throw new Exception(message);
    }

    internal static async Task Throws(Func<Task> operation)
    {
        try { await operation(); }
        catch (Exception error) when (error is ExportException or IOException or OperationCanceledException) { return; }
        throw new Exception("Expected safe failure");
    }

    internal sealed class Temp : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "pst-test-" + Guid.NewGuid().ToString("N"));
        public Temp() => PrivateFiles.Directory(Root);
        public Options Options(string name = "result", params string[] extra) => PstExporter.Options.Parse(
            new[] { "--provider", "gmail", "--user", "synthetic@example.invalid", "--output",
                Path.Combine(Root, name + ".pst"), "--license", Path.Combine(Root, "test.lic"),
                "--token-env", "PST_EXPORTER_SYNTHETIC_TOKEN" }.Concat(extra).ToArray());
        public void Dispose() => Directory.Delete(Root, true);
    }

    private sealed class FakeSource(int total, int failAfter = -1) : IMailboxSource
    {
        public int Downloads { get; private set; }
        public async Task Acquire(Workspace workspace, CancellationToken cancellation)
        {
            workspace.SetFolders([["Inbox"], ["Inbox", "Empty"], ["Archivio", "Caff\u00e8"]]);
            for (var i = 0; i < total; i++)
            {
                if (i == failAfter) throw new IOException("synthetic private server error");
                if (workspace.Contains(i.ToString())) continue;
                using var raw = new MemoryStream(Mime());
                await workspace.Store(Message(i.ToString()) with { IsRead = i % 2 == 0, IsDraft = i % 2 != 0 }, raw, cancellation);
                Downloads++;
            }
            workspace.CompleteSource();
        }
        public void Dispose() { }
    }

    internal sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Requests++;
            Check(request.Method == HttpMethod.Get, "Requests must be read-only");
            return Task.FromResult(response(request));
        }
    }

    internal static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(value)) };

    private static async Task NativeFidelity()
    {
        using var temp = new Temp();
        var options = temp.Options("fidelity", "--keep-work", "--verbose");
        var logs = new StringWriter();
        await PstExporter.Program.Run(options, new StringWriter(), logs, default,
            (_, _) => new FakeSource(2), requireLicense: false);
        using var pst = PersonalStorage.FromFile(options.Output, false);
        var inbox = pst.RootFolder.GetSubFolder("Inbox");
        Check(inbox.ContentCount == 2 && inbox.GetSubFolder("Empty") != null, "Content and empty folders");
        using var message = pst.ExtractMessage(inbox.GetContents()[0]);
        Check(message.Subject.Contains("Synthetic") && message.Body.Contains("Hello synthetic."), "MIME content");
        Check(message.Attachments.Count == 1 && message.Attachments[0].BinaryData.SequenceEqual(new byte[] { 0, 1, 2, 3, 4, 5 }), "Attachment fidelity");
        Check(FollowUpManager.GetCategories(message).Contains("Synthetic"), "Categories");
        Check(FollowUpManager.GetCategories(message).Contains("Categoria \u00e8") &&
            pst.RootFolder.GetSubFolder("Archivio").GetSubFolder("Caff\u00e8") != null, "Unicode categories and folders");
        Check((message.Flags & MapiMessageFlags.MSGFLAG_READ) != 0 &&
            (message.Flags & MapiMessageFlags.MSGFLAG_UNSENT) == 0, "Read/draft flags");
        Check(message.DeliveryTime.ToUniversalTime() == Received.UtcDateTime, "Received date");
        Check(message.Subject.Contains('\u00e0') && message.Recipients[0].EmailAddress == "bob@example.invalid" &&
            message.SenderEmailAddress == "alice@example.invalid", "Unicode and recipients");
        using var draft = pst.ExtractMessage(inbox.GetContents()[1]);
        Check((draft.Flags & MapiMessageFlags.MSGFLAG_READ) == 0 &&
            (draft.Flags & MapiMessageFlags.MSGFLAG_UNSENT) != 0, "Unread draft fidelity");
        Check(!logs.ToString().Contains("alice@example") && !logs.ToString().Contains("synthetic@example") &&
            logs.ToString().Contains("acquisiti=2"), "Safe useful progress");
        using var workspace = new Workspace(options with { Resume = true });
        Check(File.ReadAllBytes(workspace.PathFor(workspace.Items().First())).SequenceEqual(Mime()), "Original MIME unchanged");
        if (!OperatingSystem.IsWindows())
        {
            Check((File.GetUnixFileMode(options.WorkDirectory) & (UnixFileMode.GroupRead | UnixFileMode.OtherRead)) == 0);
            Check(File.GetUnixFileMode(options.Output) == (UnixFileMode.UserRead | UnixFileMode.UserWrite));
        }
    }

    private static Task Parser()
    {
        using var temp = new Temp();
        var options = temp.Options("args", "--max-size=2G", "--folder", "A", "--folder=B", "--retries", "0");
        Check(options.MaxSize == 2L * 1024 * 1024 * 1024 && options.Folders.SequenceEqual(["A", "B"]));
        foreach (var value in new[] { "0", "-1", "1GB", "999999999999999999999999T" })
        {
            try { Options.ParseSize(value); throw new Exception("Invalid size accepted"); }
            catch (ExportException) { }
        }
        foreach (var extras in new[] { new[] { "--quiet", "--verbose" }, new[] { "--retries", "-1" },
            new[] { "--unknown", "x" }, new[] { "--token-file", "x" }, new[] { "--provider", "imap" },
            new[] { "--folder" } })
        {
            try { temp.Options("bad", extras); throw new Exception("Invalid options accepted"); }
            catch (ExportException) { }
        }
        return Task.CompletedTask;
    }

    private static async Task ResumeAndIntegrity()
    {
        using var temp = new Temp();
        var options = temp.Options();
        await Throws(() => PstExporter.Program.Run(options, new StringWriter(), new StringWriter(), default,
            (_, _) => new FakeSource(3, 2), false));
        File.AppendAllText(Path.Combine(options.WorkDirectory, "index.jsonl"), "{\"Message\":");
        var continuation = new FakeSource(3);
        await PstExporter.Program.Run(options with { Resume = true, KeepWork = true }, new StringWriter(), new StringWriter(),
            default, (_, _) => continuation, false);
        Check(continuation.Downloads == 1, "Resume redownloaded completed messages");
        using (var pst = PersonalStorage.FromFile(options.Output, false))
            Check(pst.RootFolder.GetSubFolder("Inbox").ContentCount == 3);
        using (var workspace = new Workspace(options with { Resume = true }))
        {
            await Throws(() => Task.Run(() => { using var other = new Workspace(options with { Resume = true }); }));
            workspace.Generation("Inbox", "7");
            await Throws(() => Task.Run(() => workspace.Generation("Inbox", "8")));
            File.AppendAllText(workspace.PathFor(workspace.Items().First()), "corrupt");
        }
        await Throws(() => Task.Run(() => { using var broken = new Workspace(options with { Resume = true }); }));
        await Throws(() => Task.Run(() => { using var wrong = new Workspace(options with { Resume = true, User = "different@example.invalid" }); }));
    }

    private static async Task SplitAndPublication()
    {
        using var temp = new Temp();
        var probe = temp.Options("probe");
        using var progress = new Progress(probe with { Quiet = true }, TextWriter.Null);
        long size;
        using (var workspace = new Workspace(probe))
        {
            workspace.SetFolders([["Inbox"]]);
            using var raw = new MemoryStream(Mime(100000));
            await workspace.Store(Message("probe"), raw, default);
            var writer = new PstWriter(probe, workspace, progress);
            writer.Build(default);
            size = workspace.GetPublication().Parts[0].Length;
        }
        var options = temp.Options("split") with { MaxSize = size };
        string firstDestination;
        using (var workspace = new Workspace(options))
        {
            workspace.SetFolders([["Inbox"]]);
            for (var i = 0; i < 3; i++)
            {
                using var raw = new MemoryStream(Mime(100000));
                await workspace.Store(Message(i.ToString()), raw, default);
            }
            workspace.CompleteSource();
            var writer = new PstWriter(options, workspace, progress);
            writer.Build(default);
            Check(writer.Rebuilds == 2, "Rebuild only at rollover");
            var plan = workspace.GetPublication();
            Check(plan.Parts.Length == 3 && plan.Parts.All(part => part.Length <= size), "Actual PST cap");
            firstDestination = plan.Parts[0].Destination;
            File.Move(plan.Parts[0].Source, firstDestination);
        }
        await PstExporter.Program.Run(options with { Resume = true }, new StringWriter(), new StringWriter(), default,
            (_, _) => throw new Exception("Publication resume accessed network"), false);
        Check(File.Exists(firstDestination) && !Directory.Exists(options.WorkDirectory));
        foreach (var path in Directory.GetFiles(temp.Root, "split.part*.pst"))
        {
            Check(new FileInfo(path).Length <= size);
            using var pst = PersonalStorage.FromFile(path, false);
            Check(pst.RootFolder.GetSubFolder("Inbox").ContentCount == 1);
        }
        var oversized = temp.Options("oversized") with { MaxSize = size / 2 };
        using (var workspace = new Workspace(oversized))
        {
            workspace.SetFolders([["Inbox"]]);
            using var raw = new MemoryStream(Mime(100000));
            await workspace.Store(Message("large"), raw, default);
            workspace.CompleteSource();
            await Throws(() => Task.Run(() => new PstWriter(oversized, workspace, progress).Build(default)));
        }
        await PstExporter.Program.Run(oversized with { Resume = true, MaxSize = size * 2 }, new StringWriter(),
            new StringWriter(), default, (_, _) => throw new Exception("Redownloaded oversized original"), false);
        Check(Directory.GetFiles(temp.Root, "oversized.part*.pst").Length == 1);
        var collision = temp.Options("collision");
        File.WriteAllText(collision.Output, "sentinel");
        await Throws(() => PstExporter.Program.Run(collision, TextWriter.Null, TextWriter.Null, default,
            (_, _) => throw new Exception("Downloaded despite collision"), false));
        Check(File.ReadAllText(collision.Output) == "sentinel");
    }

    private static async Task LargeAppend()
    {
        using var temp = new Temp();
        var options = temp.Options("large") with { MaxSize = 16 * 1024 * 1024 };
        using var progress = new Progress(options with { Quiet = true }, TextWriter.Null);
        using var workspace = new Workspace(options);
        workspace.SetFolders([["Inbox"], ["Empty", "Nested"]]);
        for (var i = 0; i < 1000; i++)
        {
            using var raw = new MemoryStream(Mime());
            await workspace.Store(Message(i.ToString()), raw, default);
        }
        var writer = new PstWriter(options, workspace, progress);
        writer.Build(default);
        Check(writer.Rebuilds == 0, "Whole-PST copies while appending");
        var paths = writer.Publish(default);
        using var pst = PersonalStorage.FromFile(paths.Single(), false);
        Check(pst.RootFolder.GetSubFolder("Inbox").ContentCount == 1000);
        Check(pst.RootFolder.GetSubFolder("Empty").GetSubFolder("Nested") != null);
    }

    private static async Task GmailApi()
    {
        using var temp = new Temp();
        var options = temp.Options("gmail", "--gmail-labels", "folders");
        var raw = Convert.ToBase64String(Mime()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var handler = new Handler(request =>
        {
            Check(request.Headers.Authorization?.Parameter == "synthetic-token");
            var url = request.RequestUri!.PathAndQuery;
            if (url.EndsWith("/labels"))
                return Json(new
                {
                    labels = new[] {
                    new { id = "INBOX", name = "INBOX", type = "system" },
                    new { id = "UNREAD", name = "UNREAD", type = "system" },
                    new { id = "a", name = "A/Nested", type = "user" },
                    new { id = "b", name = "B", type = "user" } }
                });
            if (url.Contains("format=raw"))
                return Json(new { id = "one", raw, internalDate = "1767268800000", labelIds = new[] { "INBOX", "UNREAD", "a", "b" } });
            Check(url.Contains("includeSpamTrash=true"));
            return url.Contains("pageToken") ? Json(new { messages = new[] { new { id = "one" } } }) :
                Json(new { messages = new[] { new { id = "one" } }, nextPageToken = "page2" });
        });
        using var progress = new Progress(options with { Quiet = true }, TextWriter.Null);
        using var workspace = new Workspace(options);
        using var source = new GmailSource(options, progress, handler);
        await source.Acquire(workspace, default);
        var item = workspace.Items().Single();
        Check(handler.Requests == 4 && !item.Message.IsRead && item.Message.Folders.Length == 2);
        Check(File.ReadAllBytes(workspace.PathFor(item)).SequenceEqual(Mime()));
        var labels = new[] { new GmailLabel("1", "B", false), new GmailLabel("2", "A", false), new GmailLabel("3", "INBOX", true) };
        Check(GmailSource.Destinations(labels, "folders", "first").Folders.Single().SequenceEqual(["Inbox", "A"]));
        Check(GmailSource.Destinations(labels, "categories", "duplicate").Categories.Length == 3);
    }

    private static async Task GraphApi()
    {
        using var temp = new Temp();
        var options = temp.Options("graph") with { Provider = "m365" };
        var handler = new Handler(request =>
        {
            Check(request.Headers.GetValues("Prefer").Single().Contains("ImmutableId"));
            var url = request.RequestUri!.PathAndQuery;
            if (url.EndsWith("/$value"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Mime()) };
            if (url.Contains("/messages?"))
                return Json(new
                {
                    value = new[] { new { id = "immutable", isRead = false, isDraft = true,
                    receivedDateTime = (string?)null, categories = new[] { "Graph category" } } }
                });
            if (url.Contains("childFolders"))
                return Json(new { value = new[] { new { id = "child", displayName = "Empty", childFolderCount = 0 } } });
            return Json(new { value = new[] { new { id = "inbox", displayName = "Inbox", childFolderCount = 1 } } });
        });
        using var progress = new Progress(options with { Quiet = true }, TextWriter.Null);
        using var workspace = new Workspace(options);
        using var source = new GraphSource(options, progress, handler);
        await source.Acquire(workspace, default);
        Check(workspace.Count == 1 && handler.Requests == 5, "Immutable ID deduplication");
        var item = workspace.Items().Single();
        Check(item.Message.IsDraft && !item.Message.IsRead && item.Message.Received == null &&
            item.Message.Categories.Single() == "Graph category");
        Check(workspace.GetFolders().Any(path => path.SequenceEqual(["Inbox", "Empty"])));
        var bad = temp.Options("badgraph") with { Provider = "m365" };
        var malicious = new Handler(_ => Json(new Dictionary<string, object>
        {
            ["value"] = Array.Empty<object>(),
            ["@odata.nextLink"] = "https://evil.invalid/steal"
        }));
        using var badWorkspace = new Workspace(bad);
        using var badSource = new GraphSource(bad, progress, malicious);
        await Throws(() => badSource.Acquire(badWorkspace, default));
        Check(malicious.Requests == 1, "Bearer sent to untrusted pagination origin");
    }

    private static async Task RetryAndSecrets()
    {
        using var temp = new Temp();
        var options = temp.Options();
        var logs = new StringWriter();
        using var progress = new Progress(options, logs);
        var calls = 0;
        var transient = new Handler(_ =>
        {
            if (++calls == 1) throw new TaskCanceledException("private timeout details");
            return Json(new { ok = true });
        });
        using (var api = new HttpApi("https://gmail.googleapis.com/", options, progress, transient))
        using (await api.Json("/test", default)) { }
        Check(calls == 2, "Original timeout is retryable");
        calls = 0;
        var limited = new Handler(_ =>
        {
            var response = Json(new { ok = true }, ++calls == 1 ? (HttpStatusCode)429 : HttpStatusCode.OK);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
            return response;
        });
        using (var api = new HttpApi("https://gmail.googleapis.com/", options, progress, limited))
        using (await api.Json("/test", default)) { }
        Check(calls == 2);
        var unauthorized = new Handler(_ => Json(new { secret = "synthetic-token" }, HttpStatusCode.Unauthorized));
        using (var api = new HttpApi("https://gmail.googleapis.com/", options, progress, unauthorized))
            await Throws(() => api.Bytes("/test", default));
        Check(unauthorized.Requests == 1 && !logs.ToString().Contains("synthetic-token"));
        var credential = Path.Combine(temp.Root, "token");
        File.WriteAllText(credential, "first\n");
        var secret = new Secret(options with { CredentialOption = "--token-file", CredentialValue = credential });
        Check(secret.Read() == "first");
        File.WriteAllText(credential, "second");
        Check(secret.Read() == "second");
        File.WriteAllText(credential, "first");
        var refreshCalls = 0;
        var refresh = new Handler(request =>
        {
            Check(request.Headers.Authorization?.Parameter == (++refreshCalls == 1 ? "first" : "second"));
            File.WriteAllText(credential, "second");
            return Json(new { ok = true });
        });
        using (var api = new HttpApi("https://gmail.googleapis.com/", options with
        {
            CredentialOption = "--token-file",
            CredentialValue = credential
        }, progress, refresh))
        {
            using (await api.Json("/first", default)) { }
            using (await api.Json("/second", default)) { }
        }
        Check(refreshCalls == 2, "Bearer not refreshed per request");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Throws(() => new Retry(options, progress).Run<bool>(() => throw new Exception("Executed despite cancellation"), cancellation.Token));
    }

    private static async Task Heartbeat()
    {
        using var temp = new Temp();
        var options = temp.Options() with { ProgressInterval = 1 };
        var output = new StringWriter();
        using (var progress = new Progress(options, output))
        {
            progress.Phase("attesa sintetica");
            await Task.Delay(1250);
        }
        Check(output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length >= 2, "Missing idle heartbeat");
        var quiet = new StringWriter();
        using (var progress = new Progress(options with { Quiet = true }, quiet))
        {
            progress.Phase("hidden");
            progress.Acquired(1, 1);
        }
        Check(quiet.ToString().Length == 0);
        var normal = new StringWriter();
        using (var progress = new Progress(options with { ProgressInterval = 3600 }, normal))
            for (var i = 0; i < 100; i++)
            {
                progress.Phase("download");
                progress.Acquired(i, i);
            }
        Check(normal.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 1,
            "Default logging is as noisy as verbose");
        Check(!PstExporter.Program.SafeError(new IOException("synthetic-token")).Contains("synthetic-token"));
        await Throws(() => PstExporter.Program.Run(options, TextWriter.Null, TextWriter.Null, default));
        Check(!Directory.Exists(options.WorkDirectory), "Invalid license contacted mailbox or created state");
        if (OperatingSystem.IsLinux())
        {
            var previous = Environment.GetEnvironmentVariable("CLR_OPENSSL_VERSION_OVERRIDE");
            try
            {
                Environment.SetEnvironmentVariable("CLR_OPENSSL_VERSION_OVERRIDE", "1.1");
                await Throws(() => PstExporter.Program.Run(options, TextWriter.Null, TextWriter.Null, default,
                    (_, _) => throw new Exception("Unsupported OpenSSL forced into export"), false));
                Check(!Directory.Exists(options.WorkDirectory), "Unsupported OpenSSL override was not rejected before export");
            }
            finally { Environment.SetEnvironmentVariable("CLR_OPENSSL_VERSION_OVERRIDE", previous); }
        }
    }

    private static HttpResponseMessage GmailFailure(HttpStatusCode status, string reason, bool rpc = false) =>
        rpc ? Json(new
        {
            error = new
            {
                code = (int)status,
                message = "private-provider-detail",
                details = new[] { new Dictionary<string, object> {
                    ["@type"] = "type.googleapis.com/google.rpc.ErrorInfo", ["reason"] = reason,
                    ["metadata"] = new { private_detail = "synthetic-token" } } }
            }
        }, status) : Json(new
        {
            error = new
            {
                code = (int)status,
                message = "private-provider-detail",
                errors = new[] { new { reason, message = "synthetic-token" } }
            }
        }, status);

    private static async Task GmailErrors()
    {
        using var temp = new Temp();
        var options = temp.Options("gmail-errors", "--verbose", "--retries", "1", "--progress-interval", "3600");
        var logs = new StringWriter();
        using var progress = new Progress(options, logs);
        foreach (var reason in new[] { "rateLimitExceeded", "userRateLimitExceeded", "RATE_LIMIT_EXCEEDED" })
        {
            var calls = 0;
            var handler = new Handler(_ => ++calls == 1 ?
                GmailFailure(HttpStatusCode.Forbidden, reason, reason == "RATE_LIMIT_EXCEEDED") : Json(new { ok = true }));
            using var api = new HttpApi("https://gmail.googleapis.com/", options, progress, handler);
            await api.Bytes("/transient-quota", default);
            Check(calls == 2 && logs.ToString().Contains("HTTP 403") && logs.ToString().Contains(reason),
                "Gmail 403 quota did not retry with useful diagnostics");
        }
        foreach (var reason in new[] { "dailyLimitExceeded", "domainPolicy", "insufficientPermissions",
            "ACCESS_TOKEN_SCOPE_INSUFFICIENT", "private-provider-detail" })
        {
            var handler = new Handler(_ => GmailFailure(HttpStatusCode.Forbidden, reason,
                reason == "ACCESS_TOKEN_SCOPE_INSUFFICIENT"));
            using var api = new HttpApi("https://gmail.googleapis.com/", options, progress, handler);
            try { await api.Bytes("/permanent-quota-or-permission", default); throw new Exception("Expected HTTP 403"); }
            catch (ExportException error)
            {
                Check(error.Message.Contains("HTTP 403") &&
                    error.Message.Contains(reason == "private-provider-detail" ? "non riconosciuto" : reason));
                Check(!error.Message.Contains("private-provider-detail") && !error.Message.Contains("synthetic-token"));
            }
            Check(handler.Requests == 1, "Permanent or unknown Gmail 403 was retried");
        }
        var forbidden = new Handler(_ => GmailFailure(HttpStatusCode.Forbidden, "rateLimitExceeded"));
        using (var api = new HttpApi("https://graph.microsoft.com/", options with { Provider = "m365" }, progress, forbidden))
            await Throws(() => api.Bytes("/not-gmail", default));
        Check(forbidden.Requests == 1, "Gmail-specific quota rules leaked into Graph");
        foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.NotFound })
        {
            var handler = new Handler(_ => GmailFailure(status, status == HttpStatusCode.Unauthorized ? "authError" : "notFound"));
            using var api = new HttpApi("https://gmail.googleapis.com/", options, progress, handler);
            try { await api.Bytes("/permanent-status", default); throw new Exception("Expected permanent error"); }
            catch (ExportException error) { Check(error.Message.Contains($"HTTP {(int)status}")); }
            Check(handler.Requests == 1);
        }
        var exhausted = new Handler(_ => GmailFailure(HttpStatusCode.Forbidden, "userRateLimitExceeded"));
        using (var api = new HttpApi("https://gmail.googleapis.com/", options, progress, exhausted))
        {
            try { await api.Bytes("/exhausted", default); throw new Exception("Expected exhausted retries"); }
            catch (TransientHttpException error)
            {
                Check(PstExporter.Program.SafeError(error).Contains("HTTP 403; motivo=userRateLimitExceeded"));
            }
        }
        Check(exhausted.Requests == options.Retries + 1, "Gmail retry budget was not respected");
        var malformed = new Handler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        { Content = new StringContent("private-provider-detail not JSON") });
        using (var api = new HttpApi("https://gmail.googleapis.com/", options, progress, malformed))
            await Throws(() => api.Bytes("/malformed-error", default));
        Check(malformed.Requests == 1 && !logs.ToString().Contains("private-provider-detail") &&
            !logs.ToString().Contains("synthetic-token"), "Error payload leaked to logs or malformed 403 was retried");

        var firstDownloads = 0;
        var secondDownloads = 0;
        var raw = Convert.ToBase64String(Mime());
        var mailbox = new Handler(request =>
        {
            var path = request.RequestUri!.PathAndQuery;
            if (path.EndsWith("/labels"))
                return Json(new { labels = new[] { new { id = "INBOX", name = "INBOX", type = "system" } } });
            if (!path.Contains("format=raw"))
                return Json(new { messages = new[] { new { id = "one" }, new { id = "two" } } });
            var first = path.Contains("/one?");
            if (first) firstDownloads++;
            else if (++secondDownloads == 1) return GmailFailure(HttpStatusCode.Forbidden, "userRateLimitExceeded");
            return Json(new
            {
                id = first ? "one" : "two",
                raw,
                internalDate = "1767268800000",
                labelIds = new[] { "INBOX" }
            });
        });
        using var workspace = new Workspace(options);
        using var source = new GmailSource(options, progress, mailbox);
        await source.Acquire(workspace, default);
        Check(workspace.SourceComplete && workspace.Count == 2 && firstDownloads == 1 && secondDownloads == 2,
            "Gmail acquisition required a restart or redownloaded earlier messages after a quota error");
    }

    private static async Task InvalidPublicationAndCancellation()
    {
        using var temp = new Temp();
        var options = temp.Options("publication");
        using var progress = new Progress(options with { Quiet = true }, TextWriter.Null);
        using (var workspace = new Workspace(options))
        {
            workspace.SetFolders([["Inbox"]]);
            using var raw = new MemoryStream(Mime());
            await workspace.Store(Message("one"), raw, default);
            var writer = new PstWriter(options, workspace, progress);
            writer.Build(default);
            File.WriteAllText(options.Output, "sentinel");
            await Throws(() => Task.Run(() => writer.Publish(default)));
            Check(File.ReadAllText(options.Output) == "sentinel", "Publication overwrote mismatching result");
            var plan = workspace.GetPublication();
            workspace.SetPublication(plan with { Parts = [plan.Parts[0] with { Destination = Path.Combine(temp.Root, "outside.pst") }] });
            await Throws(() => Task.Run(() => writer.Publish(default)));
            Check(!File.Exists(Path.Combine(temp.Root, "outside.pst")), "Publication path traversal");
        }
        var cancelled = temp.Options("cancel") with { Quiet = true };
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var errors = new StringWriter();
        await Throws(() => PstExporter.Program.Run(cancelled, TextWriter.Null, errors, cancellation.Token,
            (_, _) => new FakeSource(1), false));
        Check(!File.Exists(cancelled.Output) && errors.ToString().Contains("Lavoro incompleto"), "Quiet hid cancellation/errors");
        await PstExporter.Program.Run(cancelled with { Resume = true }, TextWriter.Null, TextWriter.Null, default,
            (_, _) => new FakeSource(1), false);
        Check(File.Exists(cancelled.Output));
        if (!OperatingSystem.IsWindows())
        {
            var linked = temp.Options("link");
            Directory.CreateSymbolicLink(linked.WorkDirectory, temp.Root);
            await Throws(() => Task.Run(() => { using var workspace = new Workspace(linked); }));
            Directory.Delete(linked.WorkDirectory);
            Check(Directory.Exists(temp.Root), "Symlink target modified");
        }
    }

    private static async Task CsvBatch()
    {
        var parsed = Batch.ParseCsv("a,b\r\n\"one,two\",\"a\"\"b\"\r\n\"line\nbreak\",tail\r\n");
        Check(parsed.Count == 3 && parsed[1].SequenceEqual(["one,two", "a\"b"]) && parsed[2][0] == "line\nbreak");
        foreach (var invalid in new[] { "a\n\"unfinished", "a\nx\"oops", "a\n\"x\"oops" })
            await Throws(() => Task.Run(() => Batch.ParseCsv(invalid)));
        using var temp = new Temp();
        string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        var csv = Path.Combine(temp.Root, "jobs.csv");
        var output = Path.Combine(temp.Root, "quoted,name.pst");
        File.WriteAllText(csv, "provider,user,output,token_env,quiet,folders_json\r\n" +
            "gmail,synthetic@example.invalid," + Quote(output) + ",PST_EXPORTER_SYNTHETIC_TOKEN,false," +
            Quote("[\"A\",\"--B\"]") + "\r\n");
        var plan = Batch.Prepare(["--csv", csv, "--parallel", "2", "--license", "synthetic.lic", "--quiet"]);
        var options = Options.Parse(plan.Commands.Single());
        Check(plan.Parallel == 2 && options.Output == output && !options.Quiet && options.Folders.SequenceEqual(["A", "--B"]));
        File.AppendAllText(csv, "gmail,synthetic@example.invalid," + Quote(output) + ",PST_EXPORTER_SYNTHETIC_TOKEN,,[]\r\n");
        await Throws(() => Task.Run(() => Batch.Prepare(["--csv", csv, "--license", "synthetic.lic"])));
        File.WriteAllText(csv, "provider,user,output,password\n");
        await Throws(() => Task.Run(() => Batch.Prepare(["--csv", csv])));
    }

    public static async Task<int> Main()
    {
        Environment.SetEnvironmentVariable("PST_EXPORTER_SYNTHETIC_TOKEN", "synthetic-token");
        var tests = new (string Name, Func<Task> Test)[] {
            ("CLI parser", Parser), ("Native MIME/PST fidelity", NativeFidelity),
            ("Checkpoint, lock and integrity", ResumeAndIntegrity), ("Exact splitting and crash publication", SplitAndPublication),
            ("1000 messages without whole-PST copying", LargeAppend), ("Gmail API", GmailApi),
            ("Graph API and trusted pagination", GraphApi), ("Retries and refreshed secrets", RetryAndSecrets),
            ("Gmail OAuth automatic renewal", OAuthTests.Run),
            ("Gmail 403 recovery and private diagnostics", GmailErrors),
            ("Heartbeat, quiet and mandatory license", Heartbeat), ("Read-only TLS IMAP and reconnect", ImapTests.Run),
            ("Publication collisions, paths and cancellation", InvalidPublicationAndCancellation), ("CSV batch preflight", CsvBatch) };
        var failed = 0;
        foreach (var test in tests)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try { await test.Test(); Console.WriteLine($"PASS {test.Name} ({clock.Elapsed.TotalSeconds:F2}s)"); }
            catch (Exception error) { failed++; Console.Error.WriteLine($"FAIL {test.Name}: {error}"); }
        }
        Environment.SetEnvironmentVariable("PST_EXPORTER_SYNTHETIC_TOKEN", null);
        return failed == 0 ? 0 : 1;
    }
}
