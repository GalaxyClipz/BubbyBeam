using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using BubbyBeam.App.Calibration;
using BubbyBeam.Core.Calibration;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;

namespace BubbyBeam.App.Tests;

internal sealed class CaFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bubbybeam-ca-tests", Guid.NewGuid().ToString("N"));
    public CaFolder() => Directory.CreateDirectory(Path);
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}

public class CertificateAuthorityTests : IDisposable
{
    private readonly CaFolder _dir = new();
    private readonly CertificateAuthority _ca;
    public CertificateAuthorityTests() => _ca = CertificateAuthority.LoadOrCreate(_dir.Path);
    public void Dispose() { _ca.Dispose(); _dir.Dispose(); }

    internal static X509ChainStatusFlags Validate(X509Certificate2 root, X509Certificate2 leaf)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(root);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new System.Security.Cryptography.Oid("1.3.6.1.5.5.7.3.1"));
        chain.Build(leaf);
        return chain.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (a, s) => a | s.Status);
    }

    [Fact]
    public void Root_is_a_constrained_ca_that_cannot_make_other_cas()
    {
        var bc = _ca.Root.Extensions.OfType<X509BasicConstraintsExtension>().Single();
        Assert.True(bc.CertificateAuthority);
        Assert.True(bc.HasPathLengthConstraint);
        Assert.Equal(0, bc.PathLengthConstraint);
        var nc = _ca.Root.Extensions.Cast<X509Extension>().Single(e => e.Oid!.Value == "2.5.29.30");
        Assert.True(nc.Critical);
        var ku = _ca.Root.Extensions.OfType<X509KeyUsageExtension>().Single();
        Assert.Equal(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, ku.KeyUsages);
        Assert.StartsWith("BubbyBeam Local Calibration", _ca.Name);
    }

    [Theory]
    [InlineData("192.168.1.20")]
    [InlineData("10.0.0.7")]
    [InlineData("172.20.4.9")]
    [InlineData("127.0.0.1")]
    public void Server_certificate_for_a_home_address_is_trusted(string ip)
    {
        using var leaf = _ca.IssueServerCertificate(IPAddress.Parse(ip));
        Assert.Equal(X509ChainStatusFlags.NoError, Validate(_ca.Root, leaf));
        Assert.True(leaf.HasPrivateKey);
        Assert.True(leaf.NotAfter - leaf.NotBefore <= TimeSpan.FromDays(2) + TimeSpan.FromHours(1.01));
        Assert.Equal(X509KeyUsageFlags.DigitalSignature, leaf.Extensions.OfType<X509KeyUsageExtension>().Single().KeyUsages);
        Assert.Contains(leaf.Extensions.OfType<X509EnhancedKeyUsageExtension>().Single().EnhancedKeyUsages.Cast<System.Security.Cryptography.Oid>(), o => o.Value == "1.3.6.1.5.5.7.3.1");
        Assert.False(leaf.Extensions.OfType<X509BasicConstraintsExtension>().Single().CertificateAuthority);
    }

    [Theory]
    [InlineData("8.8.8.8", null)]
    [InlineData("172.32.0.1", null)]
    [InlineData(null, "www.example.com")]
    [InlineData(null, "login.microsoftonline.com")]
    public void Ca_cannot_vouch_for_public_addresses_or_real_websites(string? ip, string? dns)
    {
        using var leaf = _ca.Issue(ip == null ? null : IPAddress.Parse(ip), dns);
        var status = Validate(_ca.Root, leaf);
        Assert.True(status.HasFlag(X509ChainStatusFlags.HasNotPermittedNameConstraint), $"status was {status}");
    }

    [Fact]
    public void Ca_is_reused_and_stored_encrypted()
    {
        using var again = CertificateAuthority.LoadOrCreate(_dir.Path);
        Assert.True(_ca.WasCreated);
        Assert.False(again.WasCreated);
        Assert.Equal(_ca.Root.Thumbprint, again.Root.Thumbprint);
        Assert.True(again.Root.HasPrivateKey);
        var file = File.ReadAllBytes(Path.Combine(_dir.Path, CertificateAuthority.FileName));
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => X509CertificateLoader.LoadPkcs12(file, null));
        Assert.Equal(-1, file.AsSpan().IndexOf(_ca.PublicDer.AsSpan(0, 64)));
        Assert.Single(Directory.GetFiles(_dir.Path));
    }

    [Fact]
    public void Corrupt_store_makes_a_new_ca_instead_of_crashing()
    {
        File.WriteAllBytes(Path.Combine(_dir.Path, CertificateAuthority.FileName), [1, 2, 3]);
        using var fresh = CertificateAuthority.LoadOrCreate(_dir.Path);
        Assert.True(fresh.WasCreated);
        Assert.NotEqual(_ca.Root.Thumbprint, fresh.Root.Thumbprint);
    }

    [Fact]
    public void Only_private_ipv4_is_permitted()
    {
        Assert.True(CertificateAuthority.IsPermitted(IPAddress.Parse("192.168.0.1")));
        Assert.True(CertificateAuthority.IsPermitted(IPAddress.Parse("172.31.255.255")));
        Assert.False(CertificateAuthority.IsPermitted(IPAddress.Parse("172.32.0.0")));
        Assert.False(CertificateAuthority.IsPermitted(IPAddress.Parse("1.1.1.1")));
        Assert.False(CertificateAuthority.IsPermitted(IPAddress.IPv6Loopback));
        Assert.Throws<ArgumentException>(() => new CalibrationServer(_ca, IPAddress.Parse("8.8.8.8"), new PairingSession()));
    }
}

/// <summary>Plays the phone: a WebSocket client that answers "grab" requests.</summary>
internal sealed class FakePhone : IAsyncDisposable
{
    private readonly ClientWebSocket _ws = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    public Func<uint, int, byte[]?>? OnGrab;
    public List<JsonElement> Messages { get; } = new();
    public string? Resume;

    public static Func<object?, X509Certificate?, X509Chain?, SslPolicyErrors, bool> TrustOnly(X509Certificate2 root) =>
        (_, cert, _, _) => cert != null && CertificateAuthorityTests.Validate(root, new X509Certificate2(cert)) == X509ChainStatusFlags.NoError;

    public async Task<JsonElement> ConnectAsync(CalibrationServer s, X509Certificate2 root, string? token, string? resume = null, string? origin = null, bool http2 = false)
    {
        if (http2) { _ws.Options.HttpVersion = System.Net.HttpVersion.Version20; _ws.Options.HttpVersionPolicy = System.Net.Http.HttpVersionPolicy.RequestVersionExact; }
        _ws.Options.SetRequestHeader("Origin", origin ?? s.HttpsOrigin);
        if (!http2) _ws.Options.RemoteCertificateValidationCallback = (o, c, ch, e) => TrustOnly(root)(o, c, ch, e);
        if (http2)
        {
            var handler = new SocketsHttpHandler { SslOptions = { RemoteCertificateValidationCallback = (o, c, ch, e) => TrustOnly(root)(o, c, ch, e) } };
            using var invoker = new HttpMessageInvoker(handler);
            await _ws.ConnectAsync(new Uri($"wss://{s.Address}:{s.HttpsPort}/ws"), invoker, _cts.Token);
        }
        else await _ws.ConnectAsync(new Uri($"wss://{s.Address}:{s.HttpsPort}/ws"), _cts.Token);
        await SendJson(new { t = "hello", token, resume, ua = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X)" });
        var first = await ReceiveJson();
        if (first.GetProperty("t").GetString() == "ok") Resume = first.GetProperty("resume").GetString();
        return first;
    }

    public void StartAnswering() => _loop = Task.Run(async () =>
    {
        try
        {
            while (_ws.State == WebSocketState.Open)
            {
                var m = await ReceiveJson();
                Messages.Add(m);
                if (m.GetProperty("t").GetString() != "grab") continue;
                uint id = m.GetProperty("id").GetUInt32();
                var jpeg = OnGrab?.Invoke(id, m.GetProperty("w").GetInt32());
                if (jpeg == null) { await SendJson(new { t = "nocam", id }); continue; }
                var payload = new byte[4 + jpeg.Length];
                BitConverter.GetBytes(id).CopyTo(payload, 0);
                jpeg.CopyTo(payload, 4);
                await _ws.SendAsync(payload, WebSocketMessageType.Binary, true, _cts.Token);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or JsonException or InvalidOperationException) { }
    });

    public Task SendRaw(byte[] data) => _ws.SendAsync(data, WebSocketMessageType.Binary, true, _cts.Token);
    public WebSocketState State => _ws.State;
    public void Abort() => _ws.Abort();

    private Task SendJson(object o) => _ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(o), WebSocketMessageType.Text, true, _cts.Token);

    private async Task<JsonElement> ReceiveJson()
    {
        var buf = new byte[64 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var r = await _ws.ReceiveAsync(buf, _cts.Token);
            if (r.MessageType == WebSocketMessageType.Close) throw new WebSocketException("closed");
            ms.Write(buf, 0, r.Count);
            if (r.EndOfMessage) break;
        }
        return JsonDocument.Parse(ms.ToArray()).RootElement.Clone();
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _ws.Abort();
        if (_loop != null) await _loop;
        _ws.Dispose();
        _cts.Dispose();
    }
}

public class CalibrationServerTests : IAsyncLifetime
{
    private readonly CaFolder _dir = new();
    private CertificateAuthority _ca = null!;
    private CalibrationServer _server = null!;
    private static readonly IPAddress Loop = IPAddress.Loopback;

    public async Task InitializeAsync()
    {
        _ca = CertificateAuthority.LoadOrCreate(_dir.Path);
        _server = new CalibrationServer(_ca, Loop, new PairingSession());
        await _server.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        _ca.Dispose();
        _dir.Dispose();
    }

    private HttpClient Client() => new(new SocketsHttpHandler
    {
        SslOptions = { RemoteCertificateValidationCallback = (o, c, ch, e) => FakePhone.TrustOnly(_ca.Root)(o, c, ch, e) },
        AllowAutoRedirect = false,
    });

    private static bool PortOpen(int port)
    {
        try { using var t = new TcpClient(); t.Connect(Loop, port); return true; }
        catch (SocketException) { return false; }
    }

    [Fact]
    public async Task Setup_page_is_plain_http_and_has_no_secrets()
    {
        using var http = Client();
        var res = await http.GetAsync($"{_server.HttpOrigin}/");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        string html = await res.Content.ReadAsStringAsync();
        Assert.Contains(_ca.Fingerprint, html);
        Assert.Contains(_server.HttpsOrigin, html);
        Assert.DoesNotContain(_server.Pairing.Token, html);
        Assert.DoesNotContain("{{", html);
        var csp = res.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("script-src 'nonce-", csp);
        Assert.Contains("default-src 'none'", csp);
        Assert.Equal("no-store", res.Headers.CacheControl!.ToString());
        Assert.False(res.Headers.Contains("Server"));
        Assert.Contains("#t=" + _server.Pairing.Token, _server.SetupUrl);
    }

    [Fact]
    public async Task Ca_download_is_the_public_certificate_only()
    {
        using var http = Client();
        var res = await http.GetAsync($"{_server.HttpOrigin}/bubbybeam-ca.cer");
        Assert.Equal("application/x-x509-ca-cert", res.Content.Headers.ContentType!.MediaType);
        var bytes = await res.Content.ReadAsByteArrayAsync();
        Assert.Equal(_ca.PublicDer, bytes);
        Assert.False(X509CertificateLoader.LoadCertificate(bytes).HasPrivateKey);
    }

    [Fact]
    public async Task Camera_page_only_over_trusted_https()
    {
        using var http = Client();
        var res = await http.GetAsync($"{_server.HttpsOrigin}/cam");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("getUserMedia", await res.Content.ReadAsStringAsync());
        Assert.Contains("camera=(self)", res.Headers.GetValues("Permissions-Policy").Single());
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"{_server.HttpOrigin}/cam")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"{_server.HttpsOrigin}/bubbybeam-ca.cer")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await http.GetAsync($"{_server.HttpsOrigin}/ping")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await http.PostAsync($"{_server.HttpsOrigin}/cam", new StringContent("x"))).StatusCode);

        // A browser that does not trust the CA cannot connect at all.
        using var strict = new HttpClient();
        await Assert.ThrowsAsync<HttpRequestException>(() => strict.GetAsync($"{_server.HttpsOrigin}/cam"));
    }

    [Fact]
    public async Task Foreign_host_header_is_refused()
    {
        using var http = Client();
        var req = new HttpRequestMessage(HttpMethod.Get, $"{_server.HttpOrigin}/");
        req.Headers.Host = "evil.example";
        Assert.Equal((HttpStatusCode)421, (await http.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task Wrong_token_is_refused_and_does_not_use_up_the_session()
    {
        await using (var bad = new FakePhone())
        {
            var r = await bad.ConnectAsync(_server, _ca.Root, "not-the-token");
            Assert.Equal("err", r.GetProperty("t").GetString());
        }
        Assert.False(_server.Pairing.IsClaimed);
        await using var good = new FakePhone();
        Assert.Equal("ok", (await good.ConnectAsync(_server, _ca.Root, _server.Pairing.Token)).GetProperty("t").GetString());
    }

    [Fact]
    public async Task WebSocket_over_http2_works_like_browsers_use_it()
    {
        await using var phone = new FakePhone();
        var r = await phone.ConnectAsync(_server, _ca.Root, _server.Pairing.Token, http2: true);
        Assert.Equal("ok", r.GetProperty("t").GetString());
    }

    [Fact]
    public async Task Other_origin_cannot_open_the_socket()
    {
        await using var p = new FakePhone();
        await Assert.ThrowsAsync<WebSocketException>(() => p.ConnectAsync(_server, _ca.Root, _server.Pairing.Token, origin: "https://evil.example"));
        Assert.False(_server.Pairing.IsClaimed);
    }

    [Fact]
    public async Task Token_works_once_second_phone_is_refused_and_owner_can_resume()
    {
        await using var phone = new FakePhone();
        Assert.Equal("ok", (await phone.ConnectAsync(_server, _ca.Root, _server.Pairing.Token)).GetProperty("t").GetString());
        await WaitFor(() => _server.State == PhoneState.Connected);
        Assert.Equal("iPhone (Safari)", _server.PhoneDescription);

        await using (var thief = new FakePhone())
        {
            var r = await thief.ConnectAsync(_server, _ca.Root, _server.Pairing.Token);
            Assert.Equal("err", r.GetProperty("t").GetString());
        }
        phone.Abort();                                           // Safari went to the background
        await WaitFor(() => _server.State == PhoneState.Disconnected);
        await using var back = new FakePhone();
        Assert.Equal("ok", (await back.ConnectAsync(_server, _ca.Root, null, phone.Resume)).GetProperty("t").GetString());
        await WaitFor(() => _server.State == PhoneState.Connected);
    }

    [Fact]
    public async Task Frame_round_trip_and_nocam_and_oversize()
    {
        await using var phone = new FakePhone();
        await phone.ConnectAsync(_server, _ca.Root, _server.Pairing.Token);
        var jpeg = Jpeg.FromGray(new GrayImage(320, 240, Enumerable.Range(0, 320 * 240).Select(i => (byte)(i % 251)).ToArray()));
        bool camOn = false;
        phone.OnGrab = (_, w) => camOn ? jpeg : null;
        phone.StartAnswering();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _server.RequestFrameAsync(960, CancellationToken.None));
        Assert.Contains("Start camera", ex.Message);
        camOn = true;
        var got = await _server.RequestFrameAsync(320, CancellationToken.None);
        Assert.Equal(jpeg, got);
        Assert.Equal(320, Jpeg.ToGray(got).Width);
        Assert.Contains(phone.Messages, m => m.GetProperty("t").GetString() == "grab" && m.GetProperty("w").GetInt32() == 320);

        await phone.SendRaw(new byte[CalibrationServer.MaxFrameBytes + 10]);
        await WaitFor(() => _server.State == PhoneState.Disconnected);
    }

    [Fact]
    public async Task Stop_closes_both_ports_ends_pairing_and_tells_the_phone()
    {
        int p1 = _server.HttpPort, p2 = _server.HttpsPort;
        Assert.True(PortOpen(p1) && PortOpen(p2));
        await using var phone = new FakePhone();
        await phone.ConnectAsync(_server, _ca.Root, _server.Pairing.Token);
        phone.StartAnswering();
        await _server.StopAsync();
        Assert.False(_server.IsRunning);
        Assert.False(PortOpen(p1));
        Assert.False(PortOpen(p2));
        Assert.True(_server.Pairing.IsOver);
        await WaitFor(() => phone.Messages.Any(m => m.GetProperty("t").GetString() == "done") || phone.State != WebSocketState.Open);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _server.RequestFrameAsync(320, CancellationToken.None));
    }

    internal static async Task WaitFor(Func<bool> cond, int ms = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!cond())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("Condition not met in time.");
            await Task.Delay(20);
        }
    }
}

/// <summary>Calibration end to end on this PC: server, pairing, pattern sequence, fake phone camera, analysis, result, teardown.</summary>
public class CalibrationSessionTests : IDisposable
{
    private readonly CaFolder _dir = new();
    public void Dispose() => _dir.Dispose();

    private sealed class RecordingDisplay : IPatternDisplay
    {
        public volatile CheckerPattern? Current;
        public int Shown, Hidden;
        public Task ShowAsync(CheckerPattern? p) { Current = p; Shown++; return Task.CompletedTask; }
        public void Hide() { Current = null; Hidden++; }
    }

    /// <summary>What a phone camera sees: wall, perspective, room light, noise, a dark TV.</summary>
    private static GrayImage Camera(CheckerPattern? p, Vec2[] corners, Rect2 tv, int seed)
    {
        const int W = 640, H = 480;
        var img = new GrayImage(W, H);
        var inv = Homography.SquareToQuad(corners).Inverse();
        var rnd = new Random(seed);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                double v = 25;
                var uv = inv.Map(new Vec2(x, y));
                if (p != null && uv.X >= 0 && uv.Y >= 0 && uv.X <= 1 && uv.Y <= 1)
                    v += (tv.Contains(uv) ? 0.08 : 1) * (p.IsWhite(uv.X, uv.Y) ? 190 : 12);
                img[x, y] = (byte)Math.Clamp(v + rnd.Next(-5, 6), 0, 255);
            }
        return img;
    }

    [Fact]
    public async Task Full_calibration_with_a_simulated_phone_finds_the_picture_and_the_tv_then_cleans_up()
    {
        using var ca = CertificateAuthority.LoadOrCreate(_dir.Path);
        var display = new RecordingDisplay();
        var corners = new Vec2[] { new(110, 80), new(540, 100), new(525, 410), new(95, 390) };
        var tv = new Rect2(0.55, 0.45, 0.25, 0.3);
        var session = new CalibrationSession(ca, IPAddress.Loopback, display, TimeSpan.FromMilliseconds(10));
        await session.StartAsync();
        Assert.Equal(1, CalibrationSession.LiveCount);
        await using var phone = new FakePhone();
        await phone.ConnectAsync(session.Server, ca.Root, session.Server.Pairing.Token);
        int seed = 0;
        phone.OnGrab = (_, _) => Jpeg.FromGray(Camera(display.Current, corners, tv, seed++), 90);
        phone.StartAnswering();

        var steps = new List<string>();
        var cap = await session.CaptureAsync(new SyncProgress(steps), CancellationToken.None);
        Assert.Equal(7, display.Shown);
        Assert.True(display.Hidden >= 1);
        Assert.True(cap.Quad.Success, cap.Quad.Message);
        for (int i = 0; i < 4; i++) Assert.True(Vec2.Distance(corners[i], cap.Quad.Corners[i]) < 3, $"corner {i}: {cap.Quad.Corners[i]}");
        Assert.Null(cap.Warning);
        var found = Assert.Single(cap.Obstacles!.Obstacles);
        var c = BubbyBeam.Core.Geometry.PolygonMath.Centroid(found.Polygon);
        Assert.InRange(c.X, 0.63, 0.72);
        Assert.InRange(c.Y, 0.54, 0.66);
        Assert.Contains(steps, s => s.StartsWith("Test pattern 7 of 7"));

        var (data, masks) = CalibrationSession.BuildResult(cap.Width, cap.Height, cap.Quad.Corners, cap.Obstacles, new HashSet<int> { 0 });
        Assert.True(data.IsValid);
        var mask = Assert.Single(masks);
        Assert.Equal(mask.Id, data.Obstacles[0].MaskId);
        Assert.All(mask.Points, p => Assert.True(p.X is >= 0 and <= 1 && p.Y is >= 0 and <= 1));
        Assert.True(BubbyBeam.Core.Masks.MaskGeometry.IsValid(mask));

        int port = session.Server.HttpsPort;
        await session.DisposeAsync();
        Assert.All(cap.Frames, f => Assert.All(f.Pixels, b => Assert.Equal(0, b)));      // pictures wiped
        Assert.Equal(0, CalibrationSession.LiveCount);
        Assert.False(session.Server.IsRunning);
        using var t = new TcpClient();
        Assert.Throws<SocketException>(() => t.Connect(IPAddress.Loopback, port));
    }

    [Fact]
    public async Task Phone_leaving_mid_capture_fails_cleanly_and_StopAll_tears_down()
    {
        using var ca = CertificateAuthority.LoadOrCreate(_dir.Path);
        var display = new RecordingDisplay();
        var session = new CalibrationSession(ca, IPAddress.Loopback, display, TimeSpan.FromMilliseconds(10));
        await session.StartAsync();
        var phone = new FakePhone();
        await phone.ConnectAsync(session.Server, ca.Root, session.Server.Pairing.Token);
        int n = 0;
        phone.OnGrab = (_, _) => { if (++n == 3) { phone.Abort(); return null; } return Jpeg.FromGray(Camera(display.Current, [new(100, 80), new(540, 90), new(530, 400), new(90, 390)], default, n)); };
        phone.StartAnswering();
        await Assert.ThrowsAnyAsync<Exception>(() => session.CaptureAsync(null, CancellationToken.None));
        Assert.Null(display.Current);                        // pattern removed from the projector
        await phone.DisposeAsync();
        CalibrationSession.StopAll(TimeSpan.FromSeconds(5));
        Assert.Equal(0, CalibrationSession.LiveCount);
        Assert.False(session.Server.IsRunning);
    }

    private sealed class SyncProgress(List<string> sink) : IProgress<string>
    {
        public void Report(string value) { lock (sink) sink.Add(value); }
    }
}

public class PatternRenderTests
{
    [Fact]
    public void Projected_pattern_matches_the_definition_pixel_for_pixel()
    {
        var p = CheckerPattern.ShiftedThird;
        var bmp = PatternWindowDisplay.Render(p, 160, 90);
        var px = new byte[160 * 90];
        bmp.CopyPixels(px, 160, 0);
        for (int y = 0; y < 90; y++)
            for (int x = 0; x < 160; x++)
                Assert.Equal(p.IsWhite((x + 0.5) / 160, (y + 0.5) / 90) ? 255 : 0, px[y * 160 + x]);
        var black = PatternWindowDisplay.Render(null, 16, 9);
        var bpx = new byte[16 * 9];
        black.CopyPixels(bpx, 16, 0);
        Assert.All(bpx, b => Assert.Equal(0, b));
    }

    [Fact]
    public void Embedded_pages_exist_and_keep_the_token_out_of_requests()
    {
        string setup = CalibrationServer.LoadPage("setup.html"), cam = CalibrationServer.LoadPage("cam.html");
        Assert.Contains("location.hash", setup);
        Assert.Contains("location.hash", cam);
        Assert.Contains("history.replaceState", cam);
        Assert.DoesNotContain("?t=", setup + cam);
        Assert.Contains("{{NONCE}}", cam);
        Assert.Contains("Certificate Trust Settings", setup);
    }
}
