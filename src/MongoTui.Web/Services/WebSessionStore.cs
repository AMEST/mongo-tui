using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace MongoTui.Web.Services;

/// <summary>Opaque, revocable, process-local sessions. Only hashes of bearer and launch tokens are retained.</summary>
public sealed class WebSessionStore(TimeProvider clock)
{
    public static readonly TimeSpan LaunchLifetime = TimeSpan.FromMinutes(15);
    private const int MaximumSessions = 128;
    private readonly ConcurrentDictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Launch> _launches = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private long _lastSessionNumber;

    public string Create(string revision, bool canInitialize = false)
    {
        lock (_gate)
        {
            if (_sessions.Count >= MaximumSessions)
            {
                var oldest = _sessions.MinBy(pair => pair.Value.Number);
                _sessions.TryRemove(oldest.Key, out _);
            }
            var token = Token();
            _sessions[Hash(token)!] = new Session(revision, ++_lastSessionNumber, canInitialize);
            return token;
        }
    }

    public string CreateLaunchToken(string revision)
    {
        lock (_gate)
        {
            _launches.Clear();
            var token = Token();
            _launches[Hash(token)!] = new Launch(revision, clock.GetUtcNow() + LaunchLifetime);
            return token;
        }
    }

    public string? RedeemLaunchToken(string? token, string revision)
    {
        var hash = Hash(token);
        return hash is not null && _launches.TryRemove(hash, out var launch)
            && launch.ExpiresAt > clock.GetUtcNow() && launch.Revision == revision
            ? Create(revision, canInitialize: true) : null;
    }

    public string? Authenticate(string? token, string revision)
    {
        var id = Hash(token);
        return id is not null && IsCurrent(id, revision) ? id : null;
    }

    public bool IsCurrent(string id, string revision) =>
        _sessions.TryGetValue(id, out var session)
        && (session.Revision == revision || session.UpdatingUntil > clock.GetUtcNow());

    public void BeginSecurityChange(string id, string revision)
    {
        lock (_gate)
        {
            if (!IsCurrent(id, revision)) throw new InvalidOperationException("The web session is no longer valid.");
            _sessions[id] = _sessions[id] with { UpdatingUntil = clock.GetUtcNow() + TimeSpan.FromMinutes(1) };
        }
    }

    public void EndSecurityChange(string id)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(id, out var session)) _sessions[id] = session with { UpdatingUntil = null };
        }
    }

    /// <summary>Only launch-authorized sessions can adopt the initial setup or legacy migration.</summary>
    public void CompleteInitialization(string id, string revision)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out var session) || (!session.CanInitialize && session.Revision != revision))
                throw new InvalidOperationException("Web initialization is not authorized.");
            _sessions[id] = session with { Revision = revision, CanInitialize = false, UpdatingUntil = null };
        }
    }

    public void Revoke(string id)
    {
        lock (_gate) _sessions.TryRemove(id, out _);
    }

    private static string Token() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private static string? Hash(string? token) => token is { Length: 64 } && token.All(char.IsAsciiHexDigit)
        ? Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token))) : null;
    private sealed record Session(string Revision, long Number, bool CanInitialize, DateTimeOffset? UpdatingUntil = null);
    private sealed record Launch(string Revision, DateTimeOffset ExpiresAt);
}
