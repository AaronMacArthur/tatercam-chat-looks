using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ChatLooks;

internal sealed record ChannelInfo(string Id, string Handle, string Name, string? VideoId = null, string? VideoTitle = null);

internal static class Discovery
{
    private const string Origin = "https://www.youtube.com";
    private const string InvalidChannel = "Enter a YouTube livestream link, @handle, channel link or channel ID.";
    private const string InvalidVideo = "Paste a valid YouTube livestream link.";
    private const string VideoMismatch = "YouTube returned a different video. Check the livestream link.";
    private const string ChannelMismatch = "YouTube returned a different channel. Check the handle or channel ID.";
    private const string Consent = "YouTube requires consent before it can show this page.";
    private const string Unavailable = "Couldn't verify this public YouTube page.";
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { MaxResponseContentBufferSize = 12 * 1024 * 1024 };

    private static readonly Regex Watch = new(
        @"\Ahttps://www\.youtube\.com/watch\?v=([A-Za-z0-9_-]{11})\z");
    private static readonly Regex CanonicalLink = new(
        """<link\s[^>]{0,1000}?\brel=["']canonical["'][^>]{0,1000}>""",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Regex Structured = new(
        """<script\b[^>]{0,1024}\btype=['"]application/ld\+json['"][^>]{0,1024}>\s*(?=\{)""",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Regex Player = Assignment("ytInitialPlayerResponse");
    private static readonly Regex ChannelData = Assignment("ytInitialData");
    private static Regex Assignment(string key) => new(
        """<script\b[^>]{0,2048}>\s*(?:(?:var|let|const)\s+)?(?:KEY|window\[['"]KEY['"]\])\s*=\s*(?=\{)""".Replace("KEY", key),
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static bool ValidId(string? value) => value is { Length: 24 } && Regex.IsMatch(value, @"\AUC[A-Za-z0-9_-]{22}\z");
    public static bool ValidVideoId(string? value) => value is { Length: 11 } && Regex.IsMatch(value, @"\A[A-Za-z0-9_-]{11}\z");

    private static string Handle(string text)
    {
        var handle = text.Normalize();
        if (!Regex.IsMatch(handle, @"\A@[\p{L}\p{M}\p{Nd}._·-]{1,64}\z") ||
            !Regex.IsMatch(handle, @"[\p{L}\p{Nd}]")) throw new InvalidDataException(InvalidChannel);
        return handle;
    }

    // Reduce pasted links to a single channel identity. User-supplied hosts,
    // query parameters and paths never become outbound request targets.
    private static string Identity(string input)
    {
        var text = input?.Trim() ?? "";
        if (text.Length is 0 or > 2048 || text.Contains('\\') || Regex.IsMatch(text, @"[\p{Cc}\p{Cs}]"))
            throw new InvalidDataException(InvalidChannel);
        if (ValidId(text)) return text;
        if (!text.Contains('/') && !text.Contains(':'))
            return Handle(text.StartsWith('@') ? text : "@" + text);

        if (!text.Contains("://")) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https")
            || !url.IsDefaultPort || url.UserInfo.Length > 0 || url.Host is not ("youtube.com" or "www.youtube.com" or "m.youtube.com"))
            throw new InvalidDataException(InvalidChannel);
        var parts = url.AbsolutePath.Split('/');
        string first = Uri.UnescapeDataString(parts[1]);
        if (first.StartsWith('@')) return Handle(first);
        if (first == "channel" && parts.Length > 2 && ValidId(parts[2])) return parts[2];
        throw new InvalidDataException(InvalidChannel);
    }

    private static string PathFor(string identity) => ValidId(identity)
        ? "/channel/" + identity : "/@" + Uri.EscapeDataString(Handle(identity)[1..]);

    private static string? VideoLink(string input)
    {
        string text = input?.Trim() ?? "";
        if (!text.Contains('/')) return null;
        if (text.Length > 2048 || text.Contains('\\') || Regex.IsMatch(text, @"[\p{Cc}\p{Cs}]"))
            throw new InvalidDataException(InvalidVideo);
        if (!text.Contains("://")) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || !url.IsDefaultPort || url.UserInfo.Length != 0
            || url.Host is not ("youtube.com" or "www.youtube.com" or "m.youtube.com" or "youtu.be" or "www.youtu.be"))
            throw new InvalidDataException(InvalidChannel);
        string path = url.AbsolutePath.TrimEnd('/');
        string? id = null;
        if (url.Host is "youtu.be" or "www.youtu.be") id = path.TrimStart('/');
        else if (path.StartsWith("/live/", StringComparison.Ordinal)) id = path[6..];
        else if (path is not ("/watch" or "/live_chat")) return null;
        if (url.Scheme != "https") throw new InvalidDataException(InvalidVideo);
        foreach (string pair in url.Query.TrimStart('?').Split('&'))
        {
            string[] parts = pair.Split('=', 2);
            if (Uri.UnescapeDataString(parts[0]) != "v") continue;
            if (id != null || parts.Length != 2) throw new InvalidDataException(InvalidVideo);
            id = Uri.UnescapeDataString(parts[1]);
        }
        if (!ValidVideoId(id)) throw new InvalidDataException(InvalidVideo);
        return id;
    }

    public static async Task<ChannelInfo> ResolveAsync(string input, CancellationToken token)
    {
        if (VideoLink(input) is { } videoId)
        {
            var video = ParseVideo(await LoadAsync("/watch?v=" + videoId, token).ConfigureAwait(false), videoId);
            if (!video.Live) throw new InvalidDataException("That video isn't live. Paste a current livestream link.");
            if (video.Title.Length == 0) throw new InvalidDataException(Unavailable);
            // Resolve the owner from its stable ID, independent of any handle
            // or playlist parameters in the submitted link.
            string profile = await LoadAsync(PathFor(video.OwnerId), token).ConfigureAwait(false);
            return Resolve(profile, video.OwnerId) with { VideoId = videoId, VideoTitle = video.Title };
        }
        string requested = Identity(input);
        string html = await LoadAsync(PathFor(requested), token).ConfigureAwait(false);
        return Resolve(html, requested);
    }

    public static async Task<string?> LiveVideoAsync(ChannelInfo channel, CancellationToken token)
    {
        if (!ValidId(channel.Id)) throw new InvalidDataException(InvalidChannel);
        if (channel.VideoId is { } selected)
        {
            if (!ValidVideoId(selected)) throw new InvalidDataException(InvalidVideo);
            string page = await LoadAsync("/watch?v=" + selected, token).ConfigureAwait(false);
            return ParseVideo(page, selected, channel.Id).Live ? selected : null;
        }
        // Handles can change ownership. Always look up the saved immutable ID.
        string html = await LoadAsync("/channel/" + channel.Id + "/live", token).ConfigureAwait(false);
        return ParseLive(html, channel.Id);
    }

    private static async Task<string> LoadAsync(string path, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var url = new Uri(Origin + path);
        try
        {
            for (int hop = 0; hop < 4; ++hop)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.AcceptLanguage.ParseAdd("en-US");
                request.Headers.Accept.ParseAdd("text/html");
                using var response = await Client.SendAsync(request, deadline.Token).ConfigureAwait(false);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    if (response.Headers.Location is not { } next || !Uri.TryCreate(url, next, out var target))
                        throw new InvalidDataException(Unavailable);
                    if (target.Host is "consent.youtube.com" or "consent.google.com")
                        throw new InvalidDataException(Consent);
                    // A pinned chat must never follow a redirect to another broadcast.
                    if (path.StartsWith("/watch?", StringComparison.Ordinal)) throw new InvalidDataException(VideoMismatch);
                    if (target.Scheme != "https" || target.Host != "www.youtube.com" || !target.IsDefaultPort
                        || target.UserInfo.Length != 0) throw new InvalidDataException(Unavailable);
                    if (target.AbsolutePath != "/watch")
                    {
                        string identity = Identity(target.AbsoluteUri);
                        var suffix = target.AbsolutePath.TrimEnd('/').EndsWith("/live", StringComparison.Ordinal) ? "/live" : "";
                        target = new Uri(Origin + PathFor(identity) + suffix);
                    }
                    url = target;
                    continue;
                }
                if (response.StatusCode == HttpStatusCode.NotFound)
                    throw new InvalidDataException(path.StartsWith("/watch?", StringComparison.Ordinal)
                        ? "Video not found. Check the livestream link." : "Channel not found. Check the handle or channel ID.");
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                    throw new InvalidDataException("YouTube is rate limiting checks. Try again later.");
                if (!response.IsSuccessStatusCode)
                    throw new InvalidDataException($"YouTube returned HTTP {(int)response.StatusCode}.");
                return await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
            }
            throw new InvalidDataException(Unavailable);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("YouTube's channel check timed out.");
        }
        catch (HttpRequestException e)
        {
            throw new IOException("Couldn't load the public YouTube page.", e);
        }
    }

    private static string Canonical(string html)
    {
        // YouTube's desktop channel page may put its canonical link in the
        // metadata block after </head>, alongside the public profile schema.
        string tag = CanonicalLink.Match(html).Value;
        var href = Regex.Match(tag, """\shref=["']([^'"]+)["']""", RegexOptions.IgnoreCase);
        if (href.Success) return WebUtility.HtmlDecode(href.Groups[1].Value);
        if (html.Contains("consent.youtube.com", StringComparison.OrdinalIgnoreCase)
            || html.Contains("Before you continue to YouTube", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Consent);
        throw new InvalidDataException(Unavailable);
    }

    private static JsonElement Field(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static string Text(JsonElement element, string name)
    {
        var value = Field(element, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
    }

    private static JsonDocument ReadScript(string html, Match script)
    {
        if (!script.Success) throw new InvalidDataException(Unavailable);
        int start = script.Index + script.Length;
        int end = html.IndexOf("</script>", start, StringComparison.OrdinalIgnoreCase);
        if (end < 0) throw new InvalidDataException(Unavailable);
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(html[start..end]), new JsonReaderOptions { MaxDepth = 128 });
            return JsonDocument.ParseValue(ref reader);
        }
        catch (JsonException e) { throw new InvalidDataException(Unavailable, e); }
    }

    private static ChannelInfo Resolve(string html, string requested)
    {
        var canonical = Identity(Canonical(html));
        foreach (Match script in Structured.Matches(html))
        {
            using var data = ReadScript(html, script);
            var root = data.RootElement;
            if (Text(root, "@type") != "ProfilePage") continue;
            var profile = Field(root, "mainEntity");
            return Verified(Identity(Text(profile, "url")), Text(profile, "alternateName"), Text(profile, "name"));
        }
        // Some channel pages only include YouTube's top-level channel metadata.
        using var initial = ReadScript(html, ChannelData.Match(html));
        var meta = Field(Field(initial.RootElement, "metadata"), "channelMetadataRenderer");
        return Verified(Text(meta, "externalId"), Identity(Text(meta, "vanityChannelUrl")), Text(meta, "title"));

        ChannelInfo Verified(string id, string handle, string name)
        {
            if (!ValidId(id) || !handle.StartsWith('@')) throw new InvalidDataException(Unavailable);
            handle = Handle(handle);
            foreach (string reference in new[] { requested, canonical })
                if (ValidId(reference) ? reference != id : !reference.Equals(handle, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(ChannelMismatch);
            name = Regex.Replace(name, @"[\p{Cc}\p{Cf}]+", " ").Trim();
            return new ChannelInfo(id, handle, name.Length is > 0 and <= 160 ? name : handle);
        }
    }

    private static string? ParseLive(string html, string channelId)
    {
        string canonical = Canonical(html);
        var watch = Watch.Match(canonical);
        if (!watch.Success)
        {
            string channel = Identity(canonical);
            if (ValidId(channel))
            {
                if (channel != channelId) throw new InvalidDataException(ChannelMismatch);
            }
            else Resolve(html, channelId);
            return null;
        }
        string id = watch.Groups[1].Value;
        return ParseVideo(html, id, channelId, canonical).Live ? id : null;
    }

    private sealed record Video(string OwnerId, string Title, bool Live);

    private static Video ParseVideo(string html, string id, string? channelId = null, string? canonical = null)
    {
        if (!ValidVideoId(id) || (canonical ?? Canonical(html)) != Origin + "/watch?v=" + id)
            throw new InvalidDataException(VideoMismatch);
        // Only the top-level player identifies the owner and state of the live
        // video. Ignore live flags from recommendations and channel shelves.
        using var data = ReadScript(html, Player.Match(html));
        var video = Field(data.RootElement, "videoDetails");
        var meta = Field(Field(data.RootElement, "microformat"), "playerMicroformatRenderer");
        var owner = Field(meta, "externalChannelId");
        string ownerId = Text(video, "channelId");
        if (Text(video, "videoId") != id) throw new InvalidDataException(VideoMismatch);
        if (!ValidId(ownerId) || (channelId != null && ownerId != channelId)
            || (owner.ValueKind != JsonValueKind.Undefined && Text(meta, "externalChannelId") != ownerId))
            throw new InvalidDataException(ChannelMismatch);
        var broadcast = Field(meta, "liveBroadcastDetails");
        var now = Field(broadcast, "isLiveNow").ValueKind;
        // Public player responses sometimes omit microformat altogether.
        // isLiveContent alone also describes recordings and scheduled events.
        bool live = Field(video, "isLive").ValueKind == JsonValueKind.True
            && (now == JsonValueKind.True || (now == JsonValueKind.Undefined
                && Field(video, "isLiveContent").ValueKind == JsonValueKind.True))
            && Field(video, "isUpcoming").ValueKind != JsonValueKind.True
            && Field(broadcast, "endTimestamp").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null;
        string title = Regex.Replace(Text(video, "title"), @"[\p{Cc}\u202A-\u202E\u2066-\u2069]+", " ").Trim();
        return new Video(ownerId, title, live);
    }

    public static void Test()
    {
        const string channel = "UC0123456789012345678901";
        const string other = "UC1123456789012345678901";
        const string id = "abc_123-XYZ";
        const string profile = $$$"""
            <head><link href="https://www.youtube.com/channel/{{{channel}}}" rel="canonical"></head>
            <script type="application/ld+json">{"@type":"ProfilePage","mainEntity":{
              "name":"My Channel","url":"https://www.youtube.com/channel/{{{channel}}}","alternateName":"@Test.Name"} }</script>
            """;
        const string page = $$$"""
            <head><link href="https://www.youtube.com/watch?v={{{id}}}" rel="canonical"></head>
            <script nonce="abc">var ytInitialPlayerResponse = {
              "videoDetails":{"videoId":"{{{id}}}","channelId":"{{{channel}}}","title":"Test stream","isLive":true,"isLiveContent":true},
              "microformat":{"playerMicroformatRenderer":{"externalChannelId":"{{{channel}}}",
                "liveBroadcastDetails":{"isLiveNow":true} } }
            };</script><script>var unrelated = {"isLive":true,"isLiveNow":true};</script>
            """;
        foreach (string input in new[] { channel, "test.name", "@Test.Name", Origin + "/@Test.Name/live?x=1",
                     "m.youtube.com/%40Test.Name/videos", Origin + "/channel/" + channel + "/streams" })
            if (Resolve(profile, Identity(input)) != new ChannelInfo(channel, "@Test.Name", "My Channel"))
                throw new Exception("YouTube channel lookup failed.");
        if (ParseLive(page, channel) != id || ParseLive(profile, channel) != null
            || ParseLive(page.Replace("microformat", "unused"), channel) != id
            || ParseLive(page.Replace("\"isLive\":true", "\"isLive\":false"), channel) != null
            || ParseLive(page.Replace("\"isLiveNow\":true", "\"isLiveNow\":false"), channel) != null
            || ValidId(null) || ValidId("UCbad") || ValidId(channel + "/"))
            throw new Exception("YouTube live detection test failed.");
        foreach (string input in new[] { "https://example.com/@Test.Name", "https://youtube.com.evil.example/@Test.Name",
                     "https://user@youtube.com/@Test.Name", Origin + "/channel/UCbad", Origin + "/watch?v=" + id, "@bad/handle" })
            Reject(() => Identity(input));
        Reject(() => Resolve(profile, "@different"));
        Reject(() => Resolve(profile, other));
        Reject(() => Resolve(profile.Replace("ProfilePage", "VideoObject"), "@Test.Name"));
        Reject(() => ParseLive(page, other));
        Reject(() => ParseLive(page.Replace("v=" + id, "v=00000000000"), channel));
        Reject(() => ParseLive(page.Replace("youtube.com", "example.com"), channel));
        Reject(() => ParseLive("Before you continue to YouTube", channel));
        Reject(() => ParseLive(page.Replace("ytInitialPlayerResponse", "recommendations"), channel));

        foreach (string link in new[] { Origin + "/watch?v=" + id + "&list=test&t=123",
                     "https://m.youtube.com/watch?feature=share&v=" + id, "https://youtube.com/live/" + id + "?si=xyz",
                     "https://youtu.be/" + id + "#time", "youtu.be/" + id + "?si=abc", Origin + "/live_chat?is_popout=1&v=" + id })
            if (VideoLink(link) != id) throw new Exception("YouTube livestream link failed.");
        if (VideoLink(Origin + "/@Test.Name/live") != null || VideoLink("Test.Name") != null
            || ValidVideoId("short") || ValidVideoId(null) || ValidVideoId(id + "/")
            || ParseVideo(page, id, channel) != new Video(channel, "Test stream", true)
            || ParseVideo(page.Replace("\"isLive\":true", "\"isLive\":false"), id, channel).Live
            || ParseVideo(page.Replace("\"isLiveNow\":true", "\"isLiveNow\":true,\"endTimestamp\":\"2020-01-01\""), id, channel).Live)
            throw new Exception("YouTube exact livestream verification failed.");
        foreach (string link in new[] { "https://youtube.com.evil.example/watch?v=" + id, "https://user@youtu.be/" + id,
                     "https://youtu.be/abc", "https://example.com/live/" + id, Origin + "/watch?v=" + id + "&v=" + id,
                     Origin + "/live/" + id + "/more", Origin + "/watch?list=wrong", Origin + "/live_chat?v=bad" })
            Reject(() => VideoLink(link));
        Reject(() => ParseVideo(page, id, other));
        Reject(() => ParseVideo(page.Replace("v=" + id, "v=00000000000"), id));
        Reject(() => ParseVideo(page.Replace("\"videoId\":\"" + id, "\"videoId\":\"00000000000"), id));
        Reject(() => ParseVideo(page.Replace("\"externalChannelId\":\"" + channel, "\"externalChannelId\":\"" + other), id));
        Reject(() => ParseVideo(page, "00000000000", channel));
        Reject(() => ParseVideo(profile, id, channel));

        static void Reject(Action test)
        {
            try { test(); }
            catch (InvalidDataException) { return; }
            throw new Exception("YouTube discovery accepted an unverified stream.");
        }
    }
}
