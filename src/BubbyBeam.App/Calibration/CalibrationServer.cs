using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Calibration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BubbyBeam.App.Calibration;

public enum PhoneState { Waiting, Connected, Disconnected }

/// <summary>
/// The private calibration server. Runs only between Start and Stop (the calibration screen), listens on one
/// home-network address only, and serves exactly:
///   http://ip:p1/                    setup page (one-time certificate steps), no camera, no secrets
///   http://ip:p1/bubbybeam-ca.cer    the public CA certificate for the iPhone
///   https://ip:p2/cam                camera page
///   https://ip:p2/ping               trust probe for the setup page
///   wss://ip:p2/ws                   camera frames, after presenting the pairing token
/// No cloud, no tunnels, nothing written to disk. Frames are handed to the caller and not stored here.
/// </summary>
public sealed class CalibrationServer : IAsyncDisposable
{
    public const int MaxFrameBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(10);

    private readonly CertificateAuthority _ca;
    private readonly IPAddress _ip;
    private readonly PairingSession _pairing;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly SemaphoreSlim _requestLock = new(1, 1);
    private readonly object _lock = new();
    private WebApplication? _app;
    private X509Certificate2? _leaf;
    private WebSocket? _phone;
    private uint _nextId;
    private (uint Id, TaskCompletionSource<byte[]> Tcs)? _pending;

    public CalibrationServer(CertificateAuthority ca, IPAddress bindAddress, PairingSession pairing)
    {
        if (!CertificateAuthority.IsPermitted(bindAddress)) throw new ArgumentException("Calibration only runs on a private home-network address.", nameof(bindAddress));
        _ca = ca;
        _ip = bindAddress;
        _pairing = pairing;
    }

    public IPAddress Address => _ip;
    public int HttpPort { get; private set; }
    public int HttpsPort { get; private set; }
    public bool IsRunning => _app != null;
    public PairingSession Pairing => _pairing;
    public PhoneState State { get; private set; } = PhoneState.Waiting;
    public string? PhoneDescription { get; private set; }
    public string HttpsOrigin => $"https://{_ip}:{HttpsPort}";
    public string HttpOrigin => $"http://{_ip}:{HttpPort}";
    /// <summary>What the QR code encodes. The token is in the fragment, which browsers never send over the network.</summary>
    public string SetupUrl => $"{HttpOrigin}/#t={_pairing.Token}";
    public int FramesReceived { get; private set; }
    public long BytesReceived { get; private set; }

    /// <summary>Raised on a thread-pool thread.</summary>
    public event EventHandler? StateChanged;

    public async Task StartAsync()
    {
        if (_app != null) return;
        _leaf = _ca.IssueServerCertificate(_ip);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory, EnvironmentName = "Production", Args = [] });
        builder.Configuration.Sources.Clear();          // ignore ASPNETCORE_* env vars / appsettings: endpoints are fixed below
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxConcurrentConnections = 16;
            k.Limits.MaxConcurrentUpgradedConnections = 4;
            k.Limits.MaxRequestBodySize = 4096;
            k.Limits.MaxRequestHeadersTotalSize = 16 * 1024;
            k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            k.Listen(_ip, 0);
            k.Listen(_ip, 0, lo => lo.UseHttps(new Microsoft.AspNetCore.Server.Kestrel.Https.HttpsConnectionAdapterOptions
            {
                ServerCertificate = _leaf,
                SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            }));
        });
        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        app.Run(HandleAsync);
        await app.StartAsync().ConfigureAwait(false);
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
        foreach (var a in addresses)
        {
            var u = new Uri(a);
            if (u.Scheme == "https") HttpsPort = u.Port; else HttpPort = u.Port;
        }
        _app = app;
        Log.Info($"Calibration server started on {_ip} (setup {HttpPort}, secure {HttpsPort}).");
    }

    public async Task StopAsync()
    {
        _pairing.End();
        var app = _app;
        _app = null;
        WebSocket? ws;
        lock (_lock) { ws = _phone; _phone = null; }
        FailPending(new OperationCanceledException("Calibration stopped."));
        if (ws != null)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await SendJsonAsync(ws, new { t = "done" }, cts.Token).ConfigureAwait(false);
                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException) { }
            ws.Abort();
        }
        if (app != null)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await app.StopAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            await app.DisposeAsync().ConfigureAwait(false);
            Log.Info("Calibration server stopped.");
        }
        _leaf?.Dispose();
        _leaf = null;
        SetState(PhoneState.Disconnected, null);
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    /// <summary>Asks the phone for a fresh camera picture (JPEG), at most <paramref name="maxWidth"/> pixels wide.</summary>
    public async Task<byte[]> RequestFrameAsync(int maxWidth, CancellationToken ct, TimeSpan? timeout = null)
    {
        await _requestLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            WebSocket ws;
            TaskCompletionSource<byte[]> tcs;
            uint id;
            lock (_lock)
            {
                ws = _phone ?? throw new InvalidOperationException("No phone is connected.");
                id = ++_nextId;
                tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                _pending = (id, tcs);
            }
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeout ?? TimeSpan.FromSeconds(8));
            using var reg = linked.Token.Register(() => tcs.TrySetCanceled());
            await SendJsonAsync(ws, new { t = "grab", id, w = maxWidth }, linked.Token).ConfigureAwait(false);
            try { return await tcs.Task.ConfigureAwait(false); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("The phone did not send a picture in time."); }
            finally { lock (_lock) if (_pending?.Id == id) _pending = null; }
        }
        finally { _requestLock.Release(); }
    }

    /// <summary>Shows a line of text on the phone.</summary>
    public async Task SendStatusAsync(string text)
    {
        WebSocket? ws;
        lock (_lock) ws = _phone;
        if (ws == null) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await SendJsonAsync(ws, new { t = "status", msg = text }, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException) { }
    }

    // ------------------------------------------------------------------ HTTP

    private async Task HandleAsync(HttpContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        res.Headers.CacheControl = "no-store";
        res.Headers.XContentTypeOptions = "nosniff";
        res.Headers["Referrer-Policy"] = "no-referrer";
        res.Headers.XFrameOptions = "DENY";
        int localPort = ctx.Connection.LocalPort;
        // Host must be our own address: blocks DNS-rebinding tricks from other web pages.
        if (req.Host.Host != _ip.ToString() || req.Host.Port != localPort) { res.StatusCode = 421; return; }
        // WebSockets arrive as GET (HTTP/1.1) or CONNECT (HTTP/2, RFC 8441 — what Chrome and newer Safari use).
        if (!HttpMethods.IsGet(req.Method) && !ctx.WebSockets.IsWebSocketRequest) { res.StatusCode = 405; return; }
        string path = req.Path.Value ?? "/";

        if (!req.IsHttps)
        {
            switch (path)
            {
                case "/":
                    await SendPageAsync(res, "setup.html", $"connect-src {HttpsOrigin}").ConfigureAwait(false);
                    return;
                case "/bubbybeam-ca.cer":
                    res.ContentType = "application/x-x509-ca-cert";
                    await res.Body.WriteAsync(_ca.PublicDer).ConfigureAwait(false);
                    return;
                default:
                    res.StatusCode = 404;
                    return;
            }
        }
        switch (path)
        {
            case "/cam":
                await SendPageAsync(res, "cam.html", $"connect-src wss://{_ip}:{HttpsPort}").ConfigureAwait(false);
                return;
            case "/ping":
                res.Headers.AccessControlAllowOrigin = HttpOrigin;
                res.StatusCode = 204;
                return;
            case "/ws" when ctx.WebSockets.IsWebSocketRequest:
                if (req.Headers.Origin.ToString() != HttpsOrigin || _pairing.IsOver) { res.StatusCode = 403; return; }
                using (var ws = await ctx.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false))
                    await RunSocketAsync(ws, ctx.RequestAborted).ConfigureAwait(false);
                return;
            default:
                res.StatusCode = 404;
                return;
        }
    }

    private async Task SendPageAsync(HttpResponse res, string name, string connectSrc)
    {
        string nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        string html = LoadPage(name)
            .Replace("{{NONCE}}", nonce)
            .Replace("{{HTTPS_ORIGIN}}", HttpsOrigin)
            .Replace("{{CA_NAME}}", WebUtility.HtmlEncode(_ca.Name))
            .Replace("{{FINGERPRINT}}", _ca.Fingerprint);
        res.Headers.ContentSecurityPolicy =
            $"default-src 'none'; script-src 'nonce-{nonce}'; style-src 'unsafe-inline'; img-src 'self' data: blob:; media-src blob: mediastream:; {connectSrc}; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        res.Headers["Permissions-Policy"] = "camera=(self), microphone=(), geolocation=()";
        res.ContentType = "text/html; charset=utf-8";
        await res.WriteAsync(html).ConfigureAwait(false);
    }

    internal static string LoadPage(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("BubbyBeam.Web." + name)
            ?? throw new FileNotFoundException("Missing embedded page " + name);
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    }

    // ------------------------------------------------------------------ WebSocket

    private async Task RunSocketAsync(WebSocket ws, CancellationToken aborted)
    {
        var buffer = new byte[64 * 1024];
        // 1) Hello with token (first connection) or resume key (reconnect), within 10 s.
        string? helloText;
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(aborted))
        {
            cts.CancelAfter(HelloTimeout);
            try { helloText = await ReceiveTextAsync(ws, buffer, 4096, cts.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException) { return; }
        }
        string? token = null, resume = null, ua = null;
        try
        {
            using var doc = JsonDocument.Parse(helloText ?? "{}");
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("t", out var t) && t.GetString() == "hello")
            {
                token = root.TryGetProperty("token", out var tk) ? tk.GetString() : null;
                resume = root.TryGetProperty("resume", out var rs) ? rs.GetString() : null;
                ua = root.TryGetProperty("ua", out var u) ? u.GetString() : null;
            }
        }
        catch (JsonException) { }

        ClaimResult result = resume != null ? _pairing.TryResume(resume) : _pairing.TryClaim(token);
        bool busy;
        lock (_lock) busy = result == ClaimResult.Accepted && _phone != null && _phone.State == WebSocketState.Open;
        if (result != ClaimResult.Accepted || busy)
        {
            string msg = busy ? "Another phone is already connected." : result switch
            {
                ClaimResult.Expired => "This code has expired. Press Calibrate on the PC again.",
                ClaimResult.AlreadyClaimed => "This code was already used by another phone.",
                ClaimResult.Ended => "Calibration has ended on the PC.",
                _ => "This code is not valid. Scan the QR code on the PC again.",
            };
            Log.Warn($"Calibration connection refused: {result}{(busy ? " (busy)" : "")}");
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await SendJsonAsync(ws, new { t = "err", msg }, cts.Token).ConfigureAwait(false);
                await ws.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "refused", cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException) { }
            return;
        }

        lock (_lock) _phone = ws;
        SetState(PhoneState.Connected, Describe(ua));
        try
        {
            await SendJsonAsync(ws, new { t = "ok", resume = _pairing.ResumeKey }, aborted).ConfigureAwait(false);
            // 2) Frames: binary messages = 4-byte little-endian id + JPEG.
            while (ws.State == WebSocketState.Open && !aborted.IsCancellationRequested)
            {
                var (type, data) = await ReceiveMessageAsync(ws, buffer, MaxFrameBytes, aborted).ConfigureAwait(false);
                if (type == WebSocketMessageType.Close) break;
                if (type == WebSocketMessageType.Text)
                {
                    if (Encoding.UTF8.GetString(data).Contains("\"nocam\"", StringComparison.Ordinal))
                        FailPending(new InvalidOperationException("The phone camera is not on yet. Tap \"Start camera\" on the phone."));
                    continue;
                }
                if (data.Length < 5) continue;
                uint id = BitConverter.ToUInt32(data, 0);
                FramesReceived++;
                BytesReceived += data.Length;
                TaskCompletionSource<byte[]>? tcs = null;
                lock (_lock) if (_pending is { } p && p.Id == id) { tcs = p.Tcs; _pending = null; }
                if (tcs == null) { CryptographicOperations.ZeroMemory(data); continue; }      // late or unknown: drop
                tcs.TrySetResult(data[4..]);
                CryptographicOperations.ZeroMemory(data);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or InvalidDataException) { }
        finally
        {
            bool wasUs;
            lock (_lock) { wasUs = ReferenceEquals(_phone, ws); if (wasUs) _phone = null; }
            if (wasUs)
            {
                FailPending(new IOException("The phone disconnected."));
                SetState(PhoneState.Disconnected, PhoneDescription);
            }
        }
    }

    private static string Describe(string? ua)
    {
        if (string.IsNullOrEmpty(ua)) return "Phone";
        if (ua.Contains("iPhone")) return "iPhone (Safari)";
        if (ua.Contains("iPad")) return "iPad (Safari)";
        if (ua.Contains("Android")) return "Android phone";
        return "Browser";
    }

    private void FailPending(Exception ex)
    {
        TaskCompletionSource<byte[]>? tcs;
        lock (_lock) { tcs = _pending?.Tcs; _pending = null; }
        tcs?.TrySetException(ex);
    }

    private void SetState(PhoneState s, string? desc)
    {
        State = s;
        PhoneDescription = desc;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task SendJsonAsync(WebSocket ws, object payload, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try { await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct).ConfigureAwait(false); }
        finally { _sendLock.Release(); }
    }

    private static async Task<string?> ReceiveTextAsync(WebSocket ws, byte[] buffer, int max, CancellationToken ct)
    {
        var (type, data) = await ReceiveMessageAsync(ws, buffer, max, ct).ConfigureAwait(false);
        return type == WebSocketMessageType.Text ? Encoding.UTF8.GetString(data) : null;
    }

    private static async Task<(WebSocketMessageType Type, byte[] Data)> ReceiveMessageAsync(WebSocket ws, byte[] buffer, int max, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        while (true)
        {
            var r = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            if (r.MessageType == WebSocketMessageType.Close) return (r.MessageType, Array.Empty<byte>());
            if (ms.Length + r.Count > max) throw new InvalidDataException("Message too large.");
            ms.Write(buffer, 0, r.Count);
            if (r.EndOfMessage) return (r.MessageType, ms.ToArray());
        }
    }
}
