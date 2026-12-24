using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ChatLooks;

internal static class TaterTests
{
    private const string TestCode = "ABCD-EF12-3456";

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => handler(request, ct);
    }

    private static HttpResponseMessage Reply(int status, string body) => new((HttpStatusCode)status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("TaterClient test failed: " + message);
    }

    private static async Task Reject(Func<Task> action, bool pairing, string expected)
    {
        try { await action(); }
        catch (TaterException ex)
        {
            Check(ex.PairingError == pairing, "wrong pairing error flag");
            Check(ex.Message.Contains(expected, StringComparison.OrdinalIgnoreCase), "wrong error message");
            Check(!ex.Message.Contains(TestCode, StringComparison.OrdinalIgnoreCase), "pairing code leaked");
            return;
        }
        throw new InvalidOperationException("TaterClient accepted a failed request.");
    }

    public static async Task Run()
    {
        Check(TaterClient.Normalize("  abcd-ef12 3456\r\n") == TestCode, "formatted code");
        Check(TaterClient.Normalize("aBcDeF123456") == TestCode, "compact code");
        foreach (string invalid in new[] { "", "ABCDEF12345", "ABCDEF1234567", "ABCD-EF12-345G", "ABCD:EF12:3456" })
            Check(TaterClient.Normalize(invalid) == null, "invalid code");

        const string id = "look-01";
        int calls = 0;
        using var client = new TaterClient("abcdef123456", new FakeHandler(async (req, ct) =>
        {
            Check(req.Headers.GetValues("X-TaterCam-Key").Single() == TestCode, "pairing header");
            Check(!req.Headers.Contains("Origin"), "web origin");
            string url = "http://127.0.0.1:5179/api/v1/";
            if (++calls == 1)
            {
                Check(req.Method == HttpMethod.Get && req.RequestUri?.AbsoluteUri == url + "looks", "status endpoint");
                return Reply(200, """{"ok":true,"connected":true,"looks":[{"id":"look-01","name":"Café"}],"activeLookId":"look-01"}""");
            }
            Check(req.Method == HttpMethod.Post && req.RequestUri?.AbsoluteUri == url + "looks/apply", "apply endpoint");
            Check(req.Content?.Headers.ContentType?.MediaType == "application/json", "JSON body");
            using var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
            Check(body.RootElement.GetProperty("lookId").GetString() == id, "Look id");
            Check(body.RootElement.EnumerateObject().Count() == 1, "unexpected body fields");
            return Reply(200, """{"ok":true}""");
        }));
        var state = await client.StatusAsync(default);
        Check(state.Looks.Single() == new Look(id, "Café") && state.ActiveId == id, "Look response");
        await client.ApplyAsync(id, default);
        await Reject(() => client.ApplyAsync("", default), false, "choose");
        Check(calls == 2, "unexpected requests");
        using var legacy = new TaterClient(TestCode, new FakeHandler(async (req,ct) => {
            if(req.RequestUri?.AbsolutePath=="/api/v1/looks")
                return new HttpResponseMessage(HttpStatusCode.Forbidden){Content=new StringContent("Forbidden")};
            if(req.RequestUri?.AbsolutePath=="/api/streamdeck/status")
                return Reply(200,"""{"ok":true,"looks":[{"id":"look-01","name":"Old"}]}""");
            Check(req.RequestUri?.AbsolutePath=="/api/streamdeck/command" &&
                (await req.Content!.ReadAsStringAsync(ct)).Contains("look.apply"),"legacy command");
            return Reply(200,"""{"ok":true}""");
        }));
        await legacy.StatusAsync(default);
        Check(legacy.Legacy,"legacy detection");
        await legacy.ApplyAsync(id,default);

        foreach (var (status, body, pairing, expected) in new[]
        {
            (401, """{"ok":false,"error":"pairing_required"}""", true, "code"),
            (429, "", true, "locked"),
            (409, """{"ok":false,"error":"busy"}""", false, "busy"),
            (403, "", false, "account"),
            (400, "", false, "refresh"),
            (422, "", false, "apply"),
            (503, "", false, "starting"),
            (504, "", false, "timed out"),
            (302, "", false, "unexpected"),
            (200, """{"ok":false,"error":"busy"}""", false, "busy"),
            (200, "not JSON", false, "unexpected"),
            (200, "{}", false, "unexpected")
        })
        {
            int attempts = 0;
            using var failed = new TaterClient(TestCode, new FakeHandler((_, _) =>
            {
                attempts++;
                return Task.FromResult(Reply(status, body));
            }));
            await Reject(() => failed.ApplyAsync(id, default), pairing, expected);
            Check(attempts == 1, "automatic replay after a failure");
        }

        using var malformed = new TaterClient(TestCode, new FakeHandler((_, _) =>
            Task.FromResult(Reply(200, """{"ok":true,"looks":[{"id":1}]}"""))));
        await Reject(() => malformed.StatusAsync(default), false, "unexpected");
        using var offline = new TaterClient(TestCode, new FakeHandler((_, _) => throw new HttpRequestException(TestCode)));
        await Reject(() => offline.StatusAsync(default), false, "open");

        using var cancel = new CancellationTokenSource();
        using var pending = new TaterClient(TestCode, new FakeHandler((_, token) =>
        {
            cancel.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(token);
        }));
        try { await pending.StatusAsync(cancel.Token); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
        throw new InvalidOperationException("Caller cancellation did not propagate.");
    }
}
