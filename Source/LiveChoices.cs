using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ChatLooks;

internal sealed record LiveChoice(string Id, string Title);

// A chooser hint only. Verify the selected video and owner before opening chat.
internal static class LiveChoices
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 12 * 1024 * 1024 };

    public static async Task<List<LiveChoice>> ListAsync(ChannelInfo channel, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Discovery.ValidId(channel.Id)) return [];
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "https://www.youtube.com/channel/" + channel.Id + "/streams");
            request.Headers.AcceptLanguage.ParseAdd("en-US");
            request.Headers.Accept.ParseAdd("text/html");
            using var response = await Client.SendAsync(request, token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK) return [];
            string html = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return Parse(html, channel.Id);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return []; }
        catch (Exception e) when (e is HttpRequestException or JsonException or RegexMatchTimeoutException
            or InvalidOperationException or System.IO.IOException) { return []; }
    }

    private static JsonElement At(JsonElement item, params string[] path)
    {
        foreach (string key in path)
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(key, out item)) return default;
        return item;
    }

    private static string Text(JsonElement item) => item.ValueKind == JsonValueKind.String ? item.GetString()! : "";
    private static IEnumerable<JsonElement> Items(JsonElement item) =>
        item.ValueKind == JsonValueKind.Array ? item.EnumerateArray() : Enumerable.Empty<JsonElement>();

    private static bool HasLiveBadge(JsonElement card)
    {
        foreach (var overlay in Items(At(card, "contentImage", "thumbnailViewModel", "overlays")))
        foreach (var badge in Items(At(overlay, "thumbnailBottomOverlayViewModel", "badges")))
        {
            var label = At(badge, "thumbnailBadgeViewModel");
            string style = Text(At(label, "badgeStyle"));
            if (style == "THUMBNAIL_OVERLAY_BADGE_STYLE_LIVE" ||
                (style.Length == 0 && Text(At(label, "text")) == "LIVE")) return true;
        }
        return false;
    }

    private static List<LiveChoice> Parse(string html, string channelId)
    {
        var start = Regex.Match(html,
            """<script\b[^>]{0,2048}>\s*(?:(?:var|let|const)\s+)?(?:ytInitialData|window\[['"]ytInitialData['"]\])\s*=\s*(?=\{)""",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if (!start.Success) return [];
        int offset = start.Index + start.Length;
        int end = html.IndexOf("</script>", offset, StringComparison.OrdinalIgnoreCase);
        if (end < 0) return [];
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(html[offset..end]), new JsonReaderOptions { MaxDepth = 128 });
        using var data = JsonDocument.ParseValue(ref reader);
        var root = data.RootElement;
        string owner = Text(At(root, "metadata", "channelMetadataRenderer", "externalId"));
        if (owner.Length > 0 && owner != channelId) return [];
        var tabs = Items(At(root, "contents", "twoColumnBrowseResultsRenderer", "tabs"));
        var selected = tabs.Select(t => At(t, "tabRenderer")).FirstOrDefault(t => At(t, "selected").ValueKind == JsonValueKind.True);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var results = new List<LiveChoice>();
        foreach (var item in Items(At(selected, "content", "richGridRenderer", "contents")))
        {
            var card = At(item, "richItemRenderer", "content", "lockupViewModel");
            string id = Text(At(card, "contentId"));
            if (id.Length != 11 || !Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{11}\z") || !HasLiveBadge(card) || !seen.Add(id)) continue;
            string title = Text(At(card, "metadata", "lockupMetadataViewModel", "title", "content"));
            title = title.Length > 512 ? "" : Regex.Replace(title, @"[\p{Cc}\p{Cf}]+", " ").Trim();
            results.Add(new LiveChoice(id, title.Length == 0 ? id : title));
            if (results.Count == 100) break;
        }
        return results;
    }

    public static void Test()
    {
        const string channel = "UC0123456789012345678901", id = "abc-123_XYZ";
        static object Card(string contentId, string text) => new { richItemRenderer = new { content = new {
            lockupViewModel = new {
                contentId, metadata = new { lockupMetadataViewModel = new { title = new { content = "Jazz\nCafé" } } },
                contentImage = new { thumbnailViewModel = new { overlays = new[] {
                    new { thumbnailBottomOverlayViewModel = new { badges = new[] { new { thumbnailBadgeViewModel = new { text } } } } }
                } } }
            } } } };
        static object Tab(bool selected, params object[] contents) =>
            new { tabRenderer = new { selected, content = new { richGridRenderer = new { contents } } } };
        var page = new {
            metadata = new { channelMetadataRenderer = new { externalId = channel } },
            contents = new { twoColumnBrowseResultsRenderer = new { tabs = new[] {
                Tab(false, Card("notselected", "LIVE")),
                Tab(true, Card("oldrecorded", "1:23"), Card(id, "LIVE"), Card(id, "LIVE"), Card("bad", "LIVE"))
            } } }
        };
        string html = "<script>var ytInitialData = " + JsonSerializer.Serialize(page) + ";</script>";
        if (!Parse(html, channel).SequenceEqual([new LiveChoice(id, "Jazz Café")])
            || Parse(html, channel + "x").Count != 0 || Parse("", channel).Count != 0)
            throw new InvalidOperationException("Live stream selection failed.");
    }
}
