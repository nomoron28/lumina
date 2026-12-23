using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using Lumina.Library;
using Lumina.Network;
using Xunit;

namespace Lumina.Tests;

/// <summary>A small Jellyfin (or Emby) built from the documented request and response shapes. It checks what a real server checks: the password, the secret and the device header.</summary>
sealed class FakeMediaServer : IDisposable
{
    readonly HttpListener _l;
    public string Base { get; }
    public bool Emby { get; init; }
    public bool QuickConnect { get; init; } = true;
    public int PollsUntilApproved { get; init; } = 2;
    public List<string> Seen { get; } = new();
    int _polls;
    public string Token => "tok-123";

    public FakeMediaServer(bool emby = false, bool quickConnect = true)
    {
        Emby = emby; QuickConnect = quickConnect;
        (_l, Base) = TestNet.StartListener();
        _ = Task.Run(Loop);
    }

    async Task Loop()
    {
        while (_l.IsListening)
        {
            HttpListenerContext c;
            try { c = await _l.GetContextAsync(); } catch { return; }
            try { Handle(c); } catch { c.Response.StatusCode = 500; }
            try { c.Response.Close(); } catch { }
        }
    }

    static void Json(HttpListenerContext c, string json, int status = 200)
    {
        var b = Encoding.UTF8.GetBytes(json);
        c.Response.StatusCode = status; c.Response.ContentType = "application/json"; c.Response.OutputStream.Write(b);
    }

    void Handle(HttpListenerContext c)
    {
        var path = c.Request.Url!.AbsolutePath;
        var m = c.Request.HttpMethod;
        var auth = c.Request.Headers[Emby ? "X-Emby-Authorization" : "Authorization"] ?? "";
        Seen.Add($"{m} {path} {auth}");
        if (Emby) { if (!path.StartsWith("/emby/")) { c.Response.StatusCode = 404; return; } path = path[5..]; }
        string Body() { using var r = new StreamReader(c.Request.InputStream); return r.ReadToEnd(); }
        switch (m + " " + path)
        {
            case "GET /System/Info/Public":
                Json(c, Emby ? """{"ServerName":"Den","Version":"4.8.0.0","Id":"abc123"}""" : """{"ServerName":"Den","Version":"10.10.3","ProductName":"Jellyfin Server","Id":"abc123"}""");
                break;
            case "POST /Users/AuthenticateByName":
            {
                var j = JsonDocument.Parse(Body()).RootElement;
                if (!auth.Contains("DeviceId=\"") || j.GetProperty("Username").GetString() != "ann" || j.GetProperty("Pw").GetString() != "pw") { c.Response.StatusCode = 401; break; }
                Json(c, $$"""{"User":{"Id":"u1","Name":"ann"},"AccessToken":"{{Token}}","ServerId":"abc123"}""");
                break;
            }
            case "GET /QuickConnect/Enabled": Json(c, QuickConnect ? "true" : "false"); break;
            case "POST /QuickConnect/Initiate":
                if (!QuickConnect) c.Response.StatusCode = 401; else Json(c, """{"Authenticated":false,"Secret":"sec1","Code":"123456"}""");
                break;
            case "GET /QuickConnect/Connect":
                if (c.Request.QueryString["secret"] != "sec1") { c.Response.StatusCode = 404; break; }
                Json(c, $$"""{"Authenticated":{{(++_polls >= PollsUntilApproved ? "true" : "false")}},"Secret":"sec1","Code":"123456"}""");
                break;
            case "POST /Users/AuthenticateWithQuickConnect":
                if (JsonDocument.Parse(Body()).RootElement.GetProperty("Secret").GetString() != "sec1") { c.Response.StatusCode = 400; break; }
                Json(c, $$"""{"User":{"Id":"u1","Name":"ann"},"AccessToken":"{{Token}}","ServerId":"abc123"}""");
                break;
            case "GET /Items":
            case "GET /Users/u1/Items":
            {
                var tok = Emby ? c.Request.Headers["X-Emby-Token"] : c.Request.Headers["Authorization"];
                if (!SignedOut && tok?.Contains(Token) == true) { }
                else { c.Response.StatusCode = 401; break; }
                if (Offline) { c.Response.StatusCode = 503; break; }
                var start = int.Parse(c.Request.QueryString["StartIndex"] ?? "0");
                var page = Library.Skip(start).Take(2).ToList();   // a server may return fewer than asked
                Json(c, "{\"Items\":[" + string.Join(",", page) + "],\"TotalRecordCount\":" + Library.Count + "}");
                break;
            }
            default: c.Response.StatusCode = 404; break;
        }
    }

    public bool SignedOut { get; set; }
    public bool Offline { get; set; }
    public List<string> Library { get; } = new()
    {
        """{"Id":"m1","Type":"Movie","Name":"Heat","ProductionYear":1995,"RunTimeTicks":102000000000,"MediaSources":[{"Size":123456}],"UserData":{"PlaybackPositionTicks":600000000,"Played":false,"LastPlayedDate":"2026-12-01T10:00:00.0000000Z"}}""",
        """{"Id":"e1","Type":"Episode","Name":"Pilot","SeriesName":"Dark","ParentIndexNumber":1,"IndexNumber":1,"UserData":{"Played":true,"LastPlayedDate":"2026-12-02T10:00:00Z"}}""",
        """{"Id":"e2","Type":"Episode","Name":"Two","SeriesName":"Dark","ParentIndexNumber":1,"IndexNumber":2,"UserData":{"Played":false}}""",
        """{"Id":"b1","Type":"BoxSet","Name":"Collection"}""",
    };

    public void Dispose() { _l.Stop(); _l.Close(); }
}

[Collection("db")]
public class MediaServerTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "lumina-srv-" + Guid.NewGuid().ToString("N"));

    public MediaServerTests()
    {
        Directory.CreateDirectory(_dir);
        Environment.SetEnvironmentVariable("LUMINA_DB", Path.Combine(_dir, "t.db"));
        Environment.SetEnvironmentVariable("LUMINA_CRED_PREFIX", "LuminaTest." + Guid.NewGuid().ToString("N") + ":");
        Db.Init();
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    static MediaServerClient Client(TimeSpan? timeout = null) => new("dev1", timeout: timeout);

    [Theory]
    [InlineData("nas:8096", "http://nas:8096/")]
    [InlineData("  https://media.example.com/jellyfin  ", "https://media.example.com/jellyfin/")]
    [InlineData("http://10.0.0.5:8096/?x=1#y", "http://10.0.0.5:8096/")]
    public void AddressesAreTidied(string typed, string want) => Assert.Equal(want, MediaServerClient.Normalize(typed)!.ToString());

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ftp://nas/x")]
    [InlineData("http://")]
    public void BadAddressesAreRefused(string typed) => Assert.Null(MediaServerClient.Normalize(typed));

    [Fact]
    public async Task JellyfinIsRecognisedAndSignsIn()
    {
        using var s = new FakeMediaServer();
        using var c = Client();
        var info = await c.ProbeAsync(new Uri(s.Base));
        Assert.Equal((ServerKind.Jellyfin, "Den", "abc123"), (info.Kind, info.Name, info.Id));
        var session = await c.SignInAsync(info, "ann", "pw");
        Assert.Equal(("u1", "tok-123"), (session.UserId, session.Token));
        Assert.Contains(s.Seen, x => x.StartsWith("POST /Users/AuthenticateByName MediaBrowser Client=\"Lumina\"") && x.Contains("DeviceId=\"dev1\""));
    }

    [Fact]
    public async Task EmbyIsFoundUnderItsPrefixAndSignsInWithItsOwnHeader()
    {
        using var s = new FakeMediaServer(emby: true);
        using var c = Client();
        var info = await c.ProbeAsync(new Uri(s.Base));
        Assert.Equal(ServerKind.Emby, info.Kind);
        var session = await c.SignInAsync(info, "ann", "pw");
        Assert.Equal("u1", session.UserId);
        Assert.Contains(s.Seen, x => x.Contains("/emby/Users/AuthenticateByName Emby Client="));
        Assert.False(await c.QuickConnectAvailableAsync(info));   // Emby has no Quick Connect
    }

    [Fact]
    public async Task AWrongPasswordSaysSo()
    {
        using var s = new FakeMediaServer();
        using var c = Client();
        var info = await c.ProbeAsync(new Uri(s.Base));
        var e = await Assert.ThrowsAsync<ServerException>(() => c.SignInAsync(info, "ann", "nope"));
        Assert.Equal(ServerProblem.WrongLogin, e.Problem);
    }

    [Fact]
    public async Task QuickConnectWaitsForApprovalThenSignsIn()
    {
        using var s = new FakeMediaServer();
        using var c = Client();
        var info = await c.ProbeAsync(new Uri(s.Base));
        Assert.True(await c.QuickConnectAvailableAsync(info));
        var code = await c.StartQuickConnectAsync(info);
        Assert.Equal("123456", code.Code);
        Assert.Null(await c.PollQuickConnectAsync(info, code));
        var session = await c.PollQuickConnectAsync(info, code);
        Assert.Equal("tok-123", session!.Token);
    }

    [Fact]
    public async Task QuickConnectSwitchedOffIsReportedAndNotOffered()
    {
        using var s = new FakeMediaServer(quickConnect: false);
        using var c = Client();
        var info = await c.ProbeAsync(new Uri(s.Base));
        Assert.False(await c.QuickConnectAvailableAsync(info));
        var e = await Assert.ThrowsAsync<ServerException>(() => c.StartQuickConnectAsync(info));
        Assert.Equal(ServerProblem.QuickConnectOff, e.Problem);
    }

    [Fact]
    public async Task AWebPageThatIsNotAServerIsNotMistakenForOne()
    {
        var (l, b) = TestNet.StartListener();
        _ = Task.Run(async () => { while (l.IsListening) { try { var x = await l.GetContextAsync(); x.Response.OutputStream.Write("<html>hello</html>"u8); x.Response.Close(); } catch { return; } } });
        try
        {
            using var c = Client();
            var e = await Assert.ThrowsAsync<ServerException>(() => c.ProbeAsync(new Uri(b)));
            Assert.Equal(ServerProblem.NotAServer, e.Problem);
        }
        finally { l.Stop(); }
    }

    [Fact]
    public async Task ANothingAtTheAddressIsUnreachable()
    {
        using var c = Client();
        var e = await Assert.ThrowsAsync<ServerException>(() => c.ProbeAsync(new Uri($"http://127.0.0.1:{TestNet.FreePort()}/")));
        Assert.Equal(ServerProblem.Unreachable, e.Problem);
    }

    [Fact]
    public async Task AServerThatNeverAnswersTimesOut()
    {
        var (l, b) = TestNet.StartListener();
        _ = Task.Run(async () => { try { await l.GetContextAsync(); await Task.Delay(5000); } catch { } });
        try
        {
            using var c = Client(TimeSpan.FromMilliseconds(300));
            var e = await Assert.ThrowsAsync<ServerException>(() => c.ProbeAsync(new Uri(b)));
            Assert.Equal(ServerProblem.Timeout, e.Problem);
        }
        finally { l.Abort(); }
    }

    [Fact]
    public void TheTokenHeaderHasNoCommaSoMpvCanSendItAsOneField()
    {
        foreach (var k in Enum.GetValues<ServerKind>())
        {
            var (n, v) = MediaServerClient.TokenHeader(k, "abc");
            Assert.DoesNotContain(',', n + v);
            Assert.Contains("abc", v);
        }
    }

    [Fact]
    public void ServerPathsRoundTripAndNeverLookLikeAFile()
    {
        var p = ServerItemPath.Make(ServerKind.Jellyfin, "abc123", "item9");
        Assert.Equal("jellyfin://abc123/item9", p);
        Assert.True(ServerItemPath.TryParse(p, out var k, out var s, out var i));
        Assert.Equal((ServerKind.Jellyfin, "abc123", "item9"), (k, s, i));
        Assert.False(ServerItemPath.Is(@"C:\Movies\a.mkv"));
        Assert.False(ServerItemPath.Is("https://nas/a.mkv"));
        Assert.False(ServerItemPath.Is("jellyfin://only-server"));
    }

    [Fact]
    public void TheDeviceIdIsMadeOnceAndKept() => Assert.Equal(MediaServerClient.DeviceId(), MediaServerClient.DeviceId());

    [Fact]
    public void ServerTitlesSurviveARescanAndAFolderBeingRemovedAndLeaveWithTheServer()
    {
        var folder = Path.Combine(_dir, "movies"); Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "Local Film (2020).mkv"), new byte[10]);
        Db.AddRoot(folder);
        Db.SaveServer(new Db.ServerRow("abc123", "jellyfin", "Den", "http://nas:8096/", "u1", "ann"));
        Db.SyncServerItems("abc123", new[] { new ServerItem(ServerItemPath.Make(ServerKind.Jellyfin, "abc123", "i1"), "movie", "Remote Film", 2021, null, null, 100, 100, 0, false, 0) });
        Scanner.ScanAll();
        Assert.Equal(1, Db.ServerItemCount("abc123"));
        Db.RemoveRoot(folder);
        Assert.Equal(1, Db.ServerItemCount("abc123"));
        Assert.Single(Db.Servers());
        Db.RemoveServer("abc123");
        Assert.Equal(0, Db.ServerItemCount("abc123"));
        Assert.Empty(Db.Servers());
    }

    static ServerSession Session(FakeMediaServer s, ServerInfo info, string token = "tok-123") => new(info, "u1", "ann", token);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListsFilmsAndEpisodesAcrossPagesWithWatchState(bool emby)
    {
        using var s = new FakeMediaServer(emby);
        using var c = Client();
        var info = await c.ProbeAsync(new Uri(s.Base));
        var items = await c.ListItemsAsync(Session(s, info));
        Assert.Equal(3, items.Count);                                  // the box set is skipped, three pages of two were read
        var film = items[0];
        Assert.Equal(("movie", "Heat", 1995, 10200.0, 123456L, 60.0), (film.Kind, film.Title, film.Year, film.Duration, film.Size, film.Position));
        Assert.Equal($"{(emby ? "emby" : "jellyfin")}://abc123/m1", film.Path);
        Assert.Equal(("show", "Dark", 1, 1, true), (items[1].Kind, items[1].Title, items[1].Season, items[1].Episode, items[1].Watched));
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds(), items[1].PlayedAt);
    }

    [Fact]
    public async Task ASignedOutTokenAsksToAddTheServerAgain()
    {
        using var s = new FakeMediaServer { SignedOut = true };
        using var c = Client();
        var info = await c.ProbeAsync(new Uri(s.Base));
        var e = await Assert.ThrowsAsync<ServerException>(() => c.ListItemsAsync(Session(s, info)));
        Assert.Equal(ServerProblem.WrongLogin, e.Problem);
    }

    ServerItem Item(string id, string title, double pos = 0, bool watched = false, long at = 0) =>
        new(ServerItemPath.Make(ServerKind.Jellyfin, "abc123", id), "movie", title, 2000, null, null, 100, 10, pos, watched, at);

    [Fact]
    public void SyncingAddsUpdatesAndRemovesAndKeepsNewerLocalProgress()
    {
        Db.SaveServer(new Db.ServerRow("abc123", "jellyfin", "Den", "http://nas:8096/", "u1", "ann"));
        Db.SyncServerItems("abc123", new[] { Item("a", "Alpha", 30, false, 100), Item("b", "Beta") });
        Assert.Equal(2, Db.ServerItemCount("abc123"));
        var a = Db.List().Single(m => m.Title == "Alpha");
        Assert.Equal(30, a.Position);
        // we watched Alpha more recently than the server knows: our state stays
        Db.SaveWatch(a.Id, 90, 100, false);
        Db.SyncServerItems("abc123", new[] { Item("a", "Alpha", 30, false, 100) });
        Assert.Equal(1, Db.ServerItemCount("abc123"));                 // Beta is gone from the server
        Assert.Equal(90, Db.List().Single(m => m.Title == "Alpha").Position);
    }

    [Fact]
    public async Task AServerThatIsDownKeepsItsTitlesAndSaysSo()
    {
        using var s = new FakeMediaServer();
        using var c = Client();
        var info = await c.ProbeAsync(new Uri(s.Base));
        Db.SaveServer(new Db.ServerRow(info.Id, "jellyfin", "Den", s.Base, "u1", "ann"));
        Db.SyncServerItems(info.Id, new[] { Item("a", "Alpha") });
        new CredentialStore().Save(ServerItemPath.CredentialTarget(info.Id, "u1"), "ann", s.Token);
        s.Offline = true;
        var note = await ServerSync.RefreshAllAsync();
        Assert.NotEqual("", note);
        Assert.Equal(1, Db.ServerItemCount(info.Id));
        new CredentialStore().Delete(ServerItemPath.CredentialTarget(info.Id, "u1"));
    }

    void SaveServerWithKey(ServerKind kind, string token = "tok-123")
    {
        Db.SaveServer(new Db.ServerRow("abc123", kind.ToString().ToLowerInvariant(), "Den", "http://nas:8096/base/", "u1", "ann"));
        new CredentialStore().Save(ServerItemPath.CredentialTarget("abc123", "u1"), "ann", token);
    }

    [Theory]
    [InlineData(ServerKind.Jellyfin, "http://nas:8096/base/Videos/m1/stream?static=true&MediaSourceId=m1&PlaySessionId=", "Authorization: MediaBrowser Token=\"tok-123\"")]
    [InlineData(ServerKind.Emby, "http://nas:8096/base/emby/Videos/m1/stream?static=true&MediaSourceId=m1&PlaySessionId=", "X-Emby-Token: tok-123")]
    public void ATitleBecomesAStreamAddressAndOneHeaderWithTheTokenOnlyInTheHeader(ServerKind kind, string urlStart, string header)
    {
        SaveServerWithKey(kind);
        try
        {
            var (url, h) = ServerPlay.Resolve(ServerItemPath.Make(kind, "abc123", "m1"));
            Assert.StartsWith(urlStart, url);
            Assert.Equal(header, h);
            Assert.DoesNotContain("tok-123", url);
            Assert.DoesNotContain(',', h);
        }
        finally { new CredentialStore().Delete(ServerItemPath.CredentialTarget("abc123", "u1")); }
    }

    [Fact]
    public void ARemovedServerOrAMissingKeyIsExplainedNotPlayed()
    {
        var path = ServerItemPath.Make(ServerKind.Jellyfin, "abc123", "m1");
        Assert.Equal(ServerProblem.NotSignedIn, Assert.Throws<ServerException>(() => ServerPlay.Resolve(path)).Problem);   // no such server
        Db.SaveServer(new Db.ServerRow("abc123", "jellyfin", "Den", "http://nas:8096/", "u1", "ann"));
        Assert.Equal(ServerProblem.NotSignedIn, Assert.Throws<ServerException>(() => ServerPlay.Resolve(path)).Problem);   // server, but no key
    }

    [Fact]
    public void MpvPlaysAFileFromAServerThatDemandsTheTokenHeader()
    {
        if (!Fixtures.HasMpv) return;
        var file = Fixtures.Path_("library/Movies/Alpha Movie (1999).mkv");
        if (!File.Exists(file)) return;
        var data = File.ReadAllBytes(file);
        var (l, b) = TestNet.StartListener("127.0.0.1");
        var seen = new List<(string Url, bool Authed)>();
        _ = Task.Run(async () =>
        {
            while (l.IsListening)
            {
                HttpListenerContext c;
                try { c = await l.GetContextAsync(); } catch { return; }
                var ok = c.Request.Headers["Authorization"] == "MediaBrowser Token=\"tok-123\"";
                lock (seen) seen.Add((c.Request.RawUrl ?? "", ok));
                try
                {
                    if (!ok) c.Response.StatusCode = 401;
                    else
                    {
                        long from = 0, to = data.Length - 1;
                        if (c.Request.Headers["Range"] is { } r && r.StartsWith("bytes=")) { var p = r[6..].Split('-'); from = long.Parse(p[0]); if (p[1].Length > 0) to = Math.Min(to, long.Parse(p[1])); c.Response.StatusCode = 206; c.Response.AddHeader("Content-Range", $"bytes {from}-{to}/{data.Length}"); }
                        c.Response.AddHeader("Accept-Ranges", "bytes");
                        c.Response.ContentLength64 = to - from + 1;
                        c.Response.OutputStream.Write(data, (int)from, (int)(to - from + 1));
                    }
                    c.Response.Close();
                }
                catch { }
            }
        });
        try
        {
            using var m = new Lumina.Player.Mpv(IntPtr.Zero, AppContext.BaseDirectory, "vo=null\nao=null\nkeep-open=no");
            var got = new System.Collections.Concurrent.BlockingCollection<(int Reason, int Error)>();
            m.EndFile += (r, e) => got.Add((r, e));
            m.Set("http-header-fields", "Authorization: MediaBrowser Token=\"tok-123\"");   // exactly what Play does for a Jellyfin title
            m.Load(b + "Videos/m1/stream?static=true");
            Assert.True(got.TryTake(out var end, 20000));
            Assert.Equal((0, 0), end);                                      // played to the end, so every request carried the header
            lock (seen) Assert.All(seen, x => Assert.True(x.Authed));
        }
        finally { l.Stop(); }
    }
}
