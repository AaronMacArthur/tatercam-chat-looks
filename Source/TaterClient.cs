using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ChatLooks;

internal sealed record Look(string Id, string Name);
internal sealed record TaterState(List<Look> Looks, string? ActiveId);

internal sealed class TaterException : Exception
{
    public bool PairingError { get; }

    public TaterException(string message, bool pairingError = false) : base(message)
    {
        PairingError = pairingError;
    }
}

internal sealed class TaterClient : IDisposable
{
    private readonly HttpClient client;
    public bool Legacy { get; private set; }
    private sealed class LegacyStatus : Exception { }

    public static string? Normalize(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        Span<char> code = stackalloc char[14];
        int n = 0;
        foreach (char c in input)
        {
            if (c == '-' || char.IsWhiteSpace(c)) continue;
            if (n >= code.Length || !char.IsAsciiHexDigit(c)) return null;
            if (n is 4 or 9) code[n++] = '-';
            code[n++] = char.ToUpperInvariant(c);
        }
        return n == code.Length ? new string(code) : null;
    }

    public TaterClient(string code, HttpMessageHandler? testHandler = null)
    {
        string pairedCode = Normalize(code) ?? throw new TaterException(
            "Copy the pairing code from TaterCam Settings → Stream Deck & API.", true);
        // A pairing code belongs only to TaterCam on this machine.
        client = new HttpClient(testHandler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(3)
        })
        {
            BaseAddress = new Uri("http://127.0.0.1:5179/api/"),
            Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = 256 * 1024
        };
        client.DefaultRequestHeaders.Add("X-TaterCam-Key", pairedCode);
    }

    public async Task<TaterState> StatusAsync(CancellationToken ct)
    {
        using JsonDocument result = await GetLooksAsync(ct).ConfigureAwait(false);
        JsonElement root = result.RootElement;
        if (!root.TryGetProperty("looks", out var items) || items.ValueKind != JsonValueKind.Array
            || items.GetArrayLength() > 100) throw InvalidReply();

        var looks = new List<Look>(items.GetArrayLength());
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) throw InvalidReply();
            string? id = Text(item, "id");
            string? name = Text(item, "name");
            if (string.IsNullOrWhiteSpace(id) || id.Length > 128 || !ids.Add(id)
                || string.IsNullOrWhiteSpace(name) || name.Length > 80) throw InvalidReply();
            looks.Add(new Look(id, name));
        }
        string? activeId = Text(root, "activeLookId");
        return new TaterState(looks, activeId != null && ids.Contains(activeId) ? activeId : null);
    }

    private async Task<JsonDocument> GetLooksAsync(CancellationToken ct)
    {
        if (!Legacy)
        {
            using var status = new HttpRequestMessage(HttpMethod.Get, "v1/looks");
            try { return await SendAsync(status, ct).ConfigureAwait(false); }
            catch (LegacyStatus) { /* A pre-v1 release returns plain text for every unknown route. */ }
        }
        using var old = new HttpRequestMessage(HttpMethod.Get, "streamdeck/status");
        var result = await SendAsync(old, ct).ConfigureAwait(false);
        Legacy = true;
        return result;
    }

    public async Task ApplyAsync(string lookId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(lookId) || lookId.Length > 128)
            throw new TaterException("Choose a saved Look first.");
        using var request = new HttpRequestMessage(HttpMethod.Post, Legacy ? "streamdeck/command" : "v1/looks/apply")
        {
            Content = Legacy ? JsonContent.Create(new { command = "look.apply", lookId }) : JsonContent.Create(new { lookId })
        };
        using JsonDocument result = await SendAsync(request, ct).ConfigureAwait(false);
    }

    private async Task<JsonDocument> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Applying a complex Look can take up to the bridge's 60-second limit.
        // Never replay a command whose result is uncertain.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(request.Method == HttpMethod.Get ? 5 : 65));
        try
        {
            using var reply = await client.SendAsync(request, deadline.Token).ConfigureAwait(false);
            int status = (int)reply.StatusCode;
            if (request.Method == HttpMethod.Get && request.RequestUri?.AbsolutePath == "/api/v1/looks" &&
                status == 403 && reply.Content.Headers.ContentType?.MediaType != "application/json" &&
                await reply.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false) == "Forbidden")
                throw new LegacyStatus();
            if (status != 200) throw Failure(status, null);
            var bytes = await reply.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false);
            JsonDocument doc = JsonDocument.Parse(bytes);
            JsonElement root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("ok", out var ok)
                && ok.ValueKind == JsonValueKind.True) return doc;
            string? error = root.ValueKind == JsonValueKind.Object ? Text(root, "error") : null;
            doc.Dispose();
            throw error == null ? InvalidReply() : Failure(status, error);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw Failure(504, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            ct.ThrowIfCancellationRequested();
            throw new TaterException("Open TaterCam on this PC and try again.");
        }
        catch (JsonException)
        {
            throw InvalidReply();
        }
    }

    private static string? Text(JsonElement item, string key)
    {
        // System.Text.Json validates string escapes lazily, at GetString().
        if (!item.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String) return null;
        try { return value.GetString(); }
        catch (InvalidOperationException) { return null; }
    }

    private static TaterException InvalidReply() => new("Unexpected reply from TaterCam. Try reopening it.");

    private static TaterException Failure(int status, string? error) => (status, error) switch
    {
        (401, _) or (_, "pairing_required") => new("Copy a fresh code from TaterCam Settings → Stream Deck & API.", true),
        (429, _) or (_, "pairing_locked") => new("Pairing is temporarily locked. Wait before trying again.", true),
        (403, _) or (_, "access_locked") => new("Check your account access in TaterCam."),
        (409, _) or (_, "busy") => new("TaterCam is busy. Finish any open edits first."),
        (400, _) or (_, "unknown_look") => new("Look unavailable. Refresh your saved Looks."),
        (422, _) or (_, "apply_failed") => new("TaterCam couldn't apply that Look."),
        (503, _) or (_, "app_not_ready") => new("TaterCam is still starting. Try again shortly."),
        (504, _) or (_, "command_timeout") => new("TaterCam timed out. Check the active Look."),
        _ => InvalidReply()
    };

    public void Dispose() => client.Dispose();
}
