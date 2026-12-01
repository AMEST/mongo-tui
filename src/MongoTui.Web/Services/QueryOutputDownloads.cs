using MongoTui.Application.Models;

namespace MongoTui.Web.Services;

/// <summary>Short-lived, single-use download tickets issued by authenticated circuits.</summary>
public sealed class QueryOutputDownloads(TimeProvider clock)
{
    private readonly Dictionary<Guid, Ticket> _tickets = [];

    public Guid Issue(string session, ScriptOutput output)
    {
        lock (_tickets)
        {
            var now = clock.GetUtcNow();
            foreach (var key in _tickets.Where(pair => pair.Value.Expires <= now)
                         .Select(pair => pair.Key).ToArray())
                _tickets.Remove(key);
            var id = Guid.NewGuid();
            _tickets.Add(id, new(session, now.AddMinutes(1), new(output)));
            return id;
        }
    }

    internal ScriptOutput? Redeem(Guid id, WebSessionStore sessions, string revision)
    {
        lock (_tickets)
        {
            return _tickets.Remove(id, out var ticket) && ticket.Expires > clock.GetUtcNow()
                && sessions.IsCurrent(ticket.Session, revision) && ticket.Output.TryGetTarget(out var output)
                ? output : null;
        }
    }

    private sealed record Ticket(string Session, DateTimeOffset Expires, WeakReference<ScriptOutput> Output);
}
