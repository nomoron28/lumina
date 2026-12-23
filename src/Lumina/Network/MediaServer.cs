using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Lumina.Library;
using Lumina.Windows;

namespace Lumina.Network;

public enum ServerKind { Jellyfin, Emby }

/// <summary>Why talking to a server failed, in words the user can act on.</summary>
public enum ServerProblem { NotAServer, Unreachable, Timeout, BadCertificate, WrongLogin, QuickConnectOff, NotSignedIn }

public sealed class ServerException(ServerProblem problem, string message) : Exception(message)
{
    public ServerProblem Problem { get; } = problem;
}

public sealed record ServerInfo(string Id, ServerKind Kind, string Name, string Version, Uri Address)
{
    /// <summary>Emby serves its API under /emby; Jellyfin at the root.</summary>
    public string ApiPrefix => Kind == ServerKind.Emby ? "emby/" : "";
}

public sealed record ServerSession(ServerInfo Server, string UserId, string UserName, string Token);

public sealed record QuickConnectCode(string Secret, string Code);

/// <summary>One film or episode a server holds. Kind is "movie" or "show" as in the library; Title is the show's name for an episode.</summary>
public sealed record ServerItem(string Path, string Kind, string Title, int? Year, int? Season, int? Episode, double? Duration, long Size, double Position, bool Watched, long PlayedAt);

/// <summary>
/// A Jellyfin or Emby server: find out what it is, sign in with a password (both) or Quick Connect (Jellyfin), and the header
/// that carries the token afterwards. The calls and fields follow Jellyfin's OpenAPI spec and Emby's REST docs.
/// </summary>
public sealed class MediaServerClient : IDisposable
{
    readonly HttpClient _http;
    readonly string _deviceId;

    public MediaServerClient(string? deviceId = null, HttpMessageHandler? handler = null, string? proxy = null, bool verifyTls = true, TimeSpan? timeout = null)
    {
        _deviceId = deviceId ?? DeviceId();
        _http = new HttpClient(handler ?? StreamProbe.MakeHandler(proxy, verifyTls), disposeHandler: handler == null) { Timeout = timeout ?? TimeSpan.FromSeconds(10) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Lumina/" + AppInfo.VersionText);
    }

    public void Dispose() => _http.Dispose();

    /// <summary>One id per install, so each server lists Lumina as one device.</summary>
    public static string DeviceId()
    {
        var id = Db.KvGet("server.deviceId");
        if (id == null) Db.KvSet("server.deviceId", id = Guid.NewGuid().ToString("N"));
        return id;
    }

    /// <summary>What the user typed made into a base address: http:// is assumed, a path such as /jellyfin is kept, and it ends in a slash.</summary>
    public static Uri? Normalize(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (!text.Contains("://")) text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || string.IsNullOrEmpty(u.Host)) return null;
        var b = new UriBuilder(u) { Query = "", Fragment = "" };
        if (!b.Path.EndsWith('/')) b.Path += "/";
        return b.Uri;
    }

    /// <summary>Header name and value that carry a token on every call after signing in. Neither holds a comma, so mpv can send it as one header.</summary>
    public static (string Name, string Value) TokenHeader(ServerKind kind, string token) =>
        kind == ServerKind.Emby ? ("X-Emby-Token", token) : ("Authorization", $"MediaBrowser Token=\"{token}\"");

    string Client(ServerKind kind) =>
        $"Client=\"Lumina\", Device=\"{Environment.MachineName}\", DeviceId=\"{_deviceId}\", Version=\"{AppInfo.VersionText}\"";

    // ---- what is at this address? ----

    public async Task<ServerInfo> ProbeAsync(Uri address, CancellationToken ct = default)
    {
        foreach (var prefix in new[] { "", "emby/" })
        {
            using var resp = await SendAsync(HttpMethod.Get, new Uri(address, prefix + "System/Info/Public"), null, ct);
            if (resp.StatusCode == HttpStatusCode.NotFound) continue;
            var j = await ReadJsonAsync(resp, ct);
            if (j.ValueKind != JsonValueKind.Object || Str(j, "Id") is not { Length: > 0 } id || Str(j, "ServerName") is not { } name) throw NotAServer(address);
            var kind = Str(j, "ProductName")?.Contains("Jellyfin", StringComparison.OrdinalIgnoreCase) == true ? ServerKind.Jellyfin : ServerKind.Emby;
            return new ServerInfo(id, kind, name, Str(j, "Version") ?? "", address);
        }
        throw NotAServer(address);
    }

    static ServerException NotAServer(Uri a) => new(ServerProblem.NotAServer, a.Authority + " does not look like a Jellyfin or Emby server. Check the address and the port.");

    // ---- sign in ----

    public async Task<ServerSession> SignInAsync(ServerInfo server, string user, string password, CancellationToken ct = default)
    {
        var body = Body(new { Username = user, Pw = password });
        using var resp = await SendAsync(HttpMethod.Post, Url(server, "Users/AuthenticateByName"), body, ct, AuthHeader(server.Kind));
        if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest)
            throw new ServerException(ServerProblem.WrongLogin, "The server did not accept that user name and password.");
        return Session(server, await ReadJsonAsync(resp, ct));
    }

    /// <summary>Quick Connect is Jellyfin's: the server shows a code, the user types it into a signed-in Jellyfin app.</summary>
    public async Task<bool> QuickConnectAvailableAsync(ServerInfo server, CancellationToken ct = default)
    {
        if (server.Kind != ServerKind.Jellyfin) return false;
        try
        {
            using var resp = await SendAsync(HttpMethod.Get, Url(server, "QuickConnect/Enabled"), null, ct);
            return resp.IsSuccessStatusCode && (await resp.Content.ReadAsStringAsync(ct)).Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
        }
        catch (ServerException) { return false; }
    }

    public async Task<QuickConnectCode> StartQuickConnectAsync(ServerInfo server, CancellationToken ct = default)
    {
        using var resp = await SendAsync(HttpMethod.Post, Url(server, "QuickConnect/Initiate"), null, ct, AuthHeader(server.Kind));
        if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw new ServerException(ServerProblem.QuickConnectOff, "Quick Connect is turned off on this server.");
        var j = await ReadJsonAsync(resp, ct);
        if (Str(j, "Secret") is not { Length: > 0 } secret || Str(j, "Code") is not { Length: > 0 } code) throw NotAServer(server.Address);
        return new QuickConnectCode(secret, code);
    }

    /// <summary>Null while the code has not been approved yet; the session once it has.</summary>
    public async Task<ServerSession?> PollQuickConnectAsync(ServerInfo server, QuickConnectCode code, CancellationToken ct = default)
    {
        using (var resp = await SendAsync(HttpMethod.Get, Url(server, "QuickConnect/Connect?secret=" + Uri.EscapeDataString(code.Secret)), null, ct))
        {
            if (resp.StatusCode == HttpStatusCode.NotFound) throw new ServerException(ServerProblem.QuickConnectOff, "That code ran out. Start again.");
            var j = await ReadJsonAsync(resp, ct);
            if (!(j.ValueKind == JsonValueKind.Object && j.TryGetProperty("Authenticated", out var a) && a.ValueKind == JsonValueKind.True)) return null;
        }
        using var auth = await SendAsync(HttpMethod.Post, Url(server, "Users/AuthenticateWithQuickConnect"), Body(new { code.Secret }), ct, AuthHeader(server.Kind));
        return Session(server, await ReadJsonAsync(auth, ct));
    }

    // ---- what the server holds ----

    const int PageSize = 500;

    /// <summary>Every film and episode the signed-in user can see, with their watch state. Pages are read to the end before anything is returned, so a failure half way never looks like a smaller library.</summary>
    public async Task<List<ServerItem>> ListItemsAsync(ServerSession s, CancellationToken ct = default)
    {
        var server = s.Server;
        var all = new List<ServerItem>();
        var (hn, hv) = TokenHeader(server.Kind, s.Token);
        for (var start = 0; ; )
        {
            var query = $"Recursive=true&IncludeItemTypes=Movie,Episode&Fields=MediaSources&EnableUserData=true&StartIndex={start}&Limit={PageSize}";
            var path = server.Kind == ServerKind.Emby ? $"Users/{s.UserId}/Items?{query}" : $"Items?userId={s.UserId}&{query}";
            using var resp = await SendAsync(HttpMethod.Get, Url(server, path), null, ct, (hn, hv));
            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new ServerException(ServerProblem.WrongLogin, $"{server.Name} signed Lumina out. Remove the server and add it again.");
            var j = await ReadJsonAsync(resp, ct);
            if (!j.TryGetProperty("Items", out var items) || items.ValueKind != JsonValueKind.Array) throw NotAServer(server.Address);
            var n = 0;
            foreach (var i in items.EnumerateArray())
            {
                n++;
                if (ToItem(server, i) is { } item) all.Add(item);
            }
            start += n;
            if (n == 0 || j.TryGetProperty("TotalRecordCount", out var total) && total.TryGetInt32(out var t) && start >= t) return all;
        }
    }

    static ServerItem? ToItem(ServerInfo server, JsonElement i)
    {
        if (Str(i, "Id") is not { Length: > 0 } id) return null;
        var type = Str(i, "Type");
        var episode = type == "Episode";
        if (!episode && type != "Movie") return null;
        var title = episode ? Str(i, "SeriesName") : Str(i, "Name");
        if (string.IsNullOrWhiteSpace(title)) return null;
        long size = 0;
        if (i.TryGetProperty("MediaSources", out var ms) && ms.ValueKind == JsonValueKind.Array && ms.GetArrayLength() > 0 && ms[0].TryGetProperty("Size", out var sz) && sz.TryGetInt64(out var bytes)) size = bytes;
        double? duration = i.TryGetProperty("RunTimeTicks", out var rt) && rt.TryGetInt64(out var ticks) && ticks > 0 ? ticks / 1e7 : null;
        double position = 0; var watched = false; long played = 0;
        if (i.TryGetProperty("UserData", out var u) && u.ValueKind == JsonValueKind.Object)
        {
            if (u.TryGetProperty("PlaybackPositionTicks", out var pt) && pt.TryGetInt64(out var p)) position = p / 1e7;
            watched = u.TryGetProperty("Played", out var pl) && pl.ValueKind == JsonValueKind.True;
            if (Str(u, "LastPlayedDate") is { } d && DateTimeOffset.TryParse(d, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var when)) played = when.ToUnixTimeSeconds();
        }
        return new ServerItem(ServerItemPath.Make(server.Kind, server.Id, id), episode ? "show" : "movie", title.Trim(),
            Int(i, "ProductionYear"), episode ? Int(i, "ParentIndexNumber") ?? 1 : null, episode ? Int(i, "IndexNumber") : null, duration, size, position, watched, played);
    }

    static int? Int(JsonElement j, string name) => j.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

    // ---- plumbing ----

    // The documented field names are PascalCase; send them exactly so, whatever the server's own leniency.
    static JsonContent Body(object o) => JsonContent.Create(o, options: new JsonSerializerOptions { PropertyNamingPolicy = null });

    static Uri Url(ServerInfo s, string path) => new(s.Address, s.ApiPrefix + path);

    (string, string) AuthHeader(ServerKind kind) => kind == ServerKind.Emby ? ("X-Emby-Authorization", "Emby " + Client(kind)) : ("Authorization", "MediaBrowser " + Client(kind));

    static ServerSession Session(ServerInfo server, JsonElement j)
    {
        if (j.ValueKind != JsonValueKind.Object || Str(j, "AccessToken") is not { Length: > 0 } token
            || !j.TryGetProperty("User", out var u) || Str(u, "Id") is not { Length: > 0 } id) throw NotAServer(server.Address);
        return new ServerSession(server, id, Str(u, "Name") ?? "", token);
    }

    static string? Str(JsonElement j, string name) => j.ValueKind == JsonValueKind.Object && j.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    async Task<JsonElement> ReadJsonAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        if (!resp.IsSuccessStatusCode) throw new ServerException(ServerProblem.NotAServer, $"The server answered {(int)resp.StatusCode} {resp.ReasonPhrase}.");
        try { return (await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct)).RootElement.Clone(); }
        catch (JsonException) { throw new ServerException(ServerProblem.NotAServer, "That address answered, but not like a Jellyfin or Emby server."); }
    }

    async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri url, HttpContent? body, CancellationToken ct, (string Name, string Value)? header = null)
    {
        using var req = new HttpRequestMessage(method, url) { Content = body };
        if (header is { } h) req.Headers.TryAddWithoutValidation(h.Name, h.Value);
        try { return await _http.SendAsync(req, ct); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ServerException(ServerProblem.Timeout, $"{url.Authority} did not answer in time."); }
        catch (HttpRequestException e) when (e.InnerException is System.Security.Authentication.AuthenticationException)
        {
            throw new ServerException(ServerProblem.BadCertificate, $"{url.Authority} has a certificate Windows does not trust. If you know the server, turn off \"Check HTTPS certificates\" in Settings, Network.");
        }
        catch (HttpRequestException) { throw new ServerException(ServerProblem.Unreachable, $"Could not reach {url.Authority}. Check the address, the port and that the server is running."); }
    }
}

/// <summary>The stable name a server's title has in the library: jellyfin://&lt;server id&gt;/&lt;item id&gt;. Never a stream address and never holds a token.</summary>
public static class ServerItemPath
{
    public static string Make(ServerKind kind, string serverId, string itemId) => $"{kind.ToString().ToLowerInvariant()}://{serverId}/{itemId}";

    public static bool TryParse(string? path, out ServerKind kind, out string serverId, out string itemId)
    {
        kind = default; serverId = itemId = "";
        if (path == null) return false;
        var i = path.IndexOf("://", StringComparison.Ordinal);
        if (i < 0 || !Enum.TryParse(path[..i], true, out kind)) return false;
        var rest = path[(i + 3)..].Split('/');
        if (rest.Length != 2 || rest[0].Length == 0 || rest[1].Length == 0) return false;
        (serverId, itemId) = (rest[0], rest[1]);
        return true;
    }

    public static bool Is(string? path) => TryParse(path, out _, out _, out _);

    /// <summary>The key a server login is filed under in Credential Manager. It cannot collide with a Basic login for the same host.</summary>
    public static string CredentialTarget(string serverId, string userId) => CredentialPrefix + serverId + ":" + userId;

    public const string CredentialPrefix = "server:";
}

/// <summary>Brings every saved server's titles into the library. A server that cannot be reached keeps what it had, so going offline never empties the library.</summary>
public static class ServerSync
{
    /// <summary>Returns a short note for the status line, or "" when all went well.</summary>
    public static async Task<string> RefreshAllAsync(string? proxy = null, bool verifyTls = true, CancellationToken ct = default)
    {
        var notes = new List<string>();
        var store = new CredentialStore();
        foreach (var row in Db.Servers())
        {
            try
            {
                var login = store.Load(ServerItemPath.CredentialTarget(row.Id, row.UserId));
                if (login == null) { notes.Add($"{row.Name}: sign-in key missing. Remove the server and add it again."); continue; }
                var kind = Enum.Parse<ServerKind>(row.Kind, true);
                var info = new ServerInfo(row.Id, kind, row.Name, "", new Uri(row.Address));
                using var client = new MediaServerClient(proxy: proxy, verifyTls: verifyTls);
                Db.SyncServerItems(row.Id, await client.ListItemsAsync(new ServerSession(info, row.UserId, row.UserName, login.Password), ct));
            }
            catch (ServerException e) { notes.Add(e.Message); }
        }
        return string.Join(" ", notes);
    }
}

/// <summary>Turns a server title's stable path into the address mpv opens and the one header that signs it in. The token is read from Credential Manager here and goes nowhere else.</summary>
public static class ServerPlay
{
    public static (string Url, string Header) Resolve(string path, CredentialStore? store = null)
    {
        if (!ServerItemPath.TryParse(path, out var kind, out var serverId, out var itemId)) throw new ArgumentException("not a server title", nameof(path));
        var row = Db.Servers().FirstOrDefault(s => s.Id == serverId)
            ?? throw new ServerException(ServerProblem.NotSignedIn, "That server is no longer in Lumina. Add it again in Settings, Network, Media servers.");
        var login = (store ?? new CredentialStore()).Load(ServerItemPath.CredentialTarget(serverId, row.UserId))
            ?? throw new ServerException(ServerProblem.NotSignedIn, $"Lumina has no sign-in key for {row.Name}. Remove the server and add it again.");
        var info = new ServerInfo(serverId, kind, row.Name, "", new Uri(row.Address));
        var id = Uri.EscapeDataString(itemId);
        // static=true plays the file as it is. Emby also wants a play session id; Jellyfin ignores it.
        var query = $"static=true&MediaSourceId={id}&PlaySessionId={Guid.NewGuid():N}";
        var url = new Uri(info.Address, $"{info.ApiPrefix}Videos/{id}/stream?{query}").ToString();
        var (name, value) = MediaServerClient.TokenHeader(kind, login.Password);
        return (url, $"{name}: {value}");
    }
}
