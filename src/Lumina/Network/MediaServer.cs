using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Lumina.Library;
using Lumina.Windows;

namespace Lumina.Network;

public enum ServerKind { Jellyfin, Emby }

/// <summary>Why talking to a server failed, in words the user can act on.</summary>
public enum ServerProblem { NotAServer, Unreachable, Timeout, BadCertificate, WrongLogin, QuickConnectOff }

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
