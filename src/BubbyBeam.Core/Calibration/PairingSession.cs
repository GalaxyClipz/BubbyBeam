using System.Security.Cryptography;
using System.Text;

namespace BubbyBeam.Core.Calibration;

public enum ClaimResult { Accepted, WrongToken, Expired, AlreadyClaimed, Ended }

/// <summary>
/// One calibration pairing. The random token goes into the QR code (in the URL fragment, which browsers never send
/// over the network) and is presented once over the encrypted WebSocket. The first phone that presents it owns the
/// session; everything after that is refused. Unclaimed tokens expire; claimed sessions end after a hard limit.
/// </summary>
public sealed class PairingSession
{
    private readonly TimeProvider _time;
    private readonly DateTimeOffset _created;
    private readonly byte[] _tokenBytes;
    private DateTimeOffset? _claimedAt;
    private byte[]? _resumeBytes;
    private bool _ended;
    private readonly object _lock = new();

    public static readonly TimeSpan DefaultClaimWindow = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan DefaultMaxSession = TimeSpan.FromMinutes(30);

    public PairingSession(TimeProvider? time = null, TimeSpan? claimWindow = null, TimeSpan? maxSession = null)
    {
        _time = time ?? TimeProvider.System;
        _created = _time.GetUtcNow();
        ClaimWindow = claimWindow ?? DefaultClaimWindow;
        MaxSession = maxSession ?? DefaultMaxSession;
        var raw = RandomNumberGenerator.GetBytes(24);            // 192 bits
        Token = Convert.ToBase64String(raw).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        _tokenBytes = Encoding.ASCII.GetBytes(Token);
    }

    public string Token { get; }
    public DateTimeOffset CreatedUtc => _created;
    public TimeSpan ClaimWindow { get; }
    public TimeSpan MaxSession { get; }
    public bool IsClaimed { get { lock (_lock) return _claimedAt != null; } }

    /// <summary>True once the session can no longer be used (ended, unclaimed past the window, or past the hard limit).</summary>
    public bool IsOver
    {
        get
        {
            lock (_lock)
            {
                var now = _time.GetUtcNow();
                return _ended || (_claimedAt == null && now - _created > ClaimWindow) || now - _created > MaxSession;
            }
        }
    }

    public ClaimResult TryClaim(string? presented)
    {
        lock (_lock)
        {
            if (_ended) return ClaimResult.Ended;
            var now = _time.GetUtcNow();
            bool match = presented != null && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(presented), _tokenBytes);
            if (!match) return ClaimResult.WrongToken;
            if (_claimedAt != null) return ClaimResult.AlreadyClaimed;
            if (now - _created > ClaimWindow) return ClaimResult.Expired;
            _claimedAt = now;
            ResumeKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            _resumeBytes = Encoding.ASCII.GetBytes(ResumeKey);
            return ClaimResult.Accepted;
        }
    }

    /// <summary>Given to the phone that claimed the session, so it can reconnect after Safari drops the connection
    /// (screen lock, app switch). Null until claimed.</summary>
    public string? ResumeKey { get; private set; }

    /// <summary>Reconnect of the phone that already claimed the session.</summary>
    public ClaimResult TryResume(string? presented)
    {
        lock (_lock)
        {
            if (_ended) return ClaimResult.Ended;
            if (_resumeBytes == null || presented == null || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(presented), _resumeBytes))
                return ClaimResult.WrongToken;
            if (_time.GetUtcNow() - _created > MaxSession) return ClaimResult.Expired;
            return ClaimResult.Accepted;
        }
    }

    public void End() { lock (_lock) _ended = true; }
}
