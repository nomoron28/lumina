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
            default: c.Response.StatusCode = 404; break;
        }
    }

    public void Dispose() { _l.Stop(); _l.Close(); }
}

public class MediaServerTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "lumina-srv-" + Guid.NewGuid().ToString("N"));

    public MediaServerTests()
    {
        Directory.CreateDirectory(_dir);
        Environment.SetEnvironmentVariable("LUMINA_DB", Path.Combine(_dir, "t.db"));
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
        Db.UpsertServerItem("abc123", ServerItemPath.Make(ServerKind.Jellyfin, "abc123", "i1"), "movie", "Remote Film", 2021, null, null, 100);
        Scanner.ScanAll();
        Assert.Equal(1, Db.ServerItemCount("abc123"));
        Db.RemoveRoot(folder);
        Assert.Equal(1, Db.ServerItemCount("abc123"));
        Assert.Single(Db.Servers());
        Db.RemoveServer("abc123");
        Assert.Equal(0, Db.ServerItemCount("abc123"));
        Assert.Empty(Db.Servers());
    }
}
