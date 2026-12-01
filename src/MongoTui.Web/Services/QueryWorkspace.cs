using MongoTui.Application.Diagnostics;
using MongoTui.Application.Localization;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using MongoTui.Application.Models;
using MongoTui.Application.Queries;
using MongoTui.Application.Services;
using MongoTui.Domain.Collections;
using MongoTui.Domain.Exceptions;
using MongoTui.Domain.Primitives;
using MongoTui.Domain.Queries;
using MongoTui.Web.Localization;

namespace MongoTui.Web.Services;

/// <summary>Owns results, cancellation and query tabs for one browser circuit.</summary>
public sealed class QueryWorkspace(
    QueryService queries, ConnectionCatalog connections,
    WebQueryLimiter limiter, WebText text, ILogger<QueryWorkspace> logger) : IAsyncDisposable
{
    public const int PageSize = 50;
    private const int MaximumTabs = 12;
    private const int MaximumScriptCharacters = 256 * 1024;
    private readonly List<WebTab> _tabs = [];
    private readonly Dictionary<Guid, QueryRequest> _resultRequests = [];
    private readonly CancellationTokenSource _lifetime = new();
    public IReadOnlyList<WebTab> Tabs => _tabs;
    public WebTab? Selected { get; private set; }
    public event Action? Changed;

    public WebTab Open(ConnectionId connectionId, string database, string? collection, string? script = null)
    {
        if (_tabs.Count >= MaximumTabs) throw new DomainException(text[LocalizationKeys.Error.TabLimit]);
        var tab = new WebTab(connectionId, database, collection)
        {
            Script = script ?? (collection is null ? "db.getCollectionNames()"
                : $"db.getCollection({JsonSerializer.Serialize(collection)}).find({{}}).limit({PageSize}).toArray()"),
            Browse = collection is not null && script is null,
        };
        _tabs.Add(tab);
        Select(tab);
        return tab;
    }

    public void Select(WebTab tab) { Selected = tab; Changed?.Invoke(); }

    /// <summary>Executes the editor draft at the requested page, committing the page only when the query succeeds.</summary>
    public Task ExecuteAsync(WebTab tab, int page = 0) =>
        ExecuteAsync(tab, new QueryRequest(tab.Script, tab.Browse, tab.Filter, page));

    /// <summary>Executes a captured editor selection without replacing the full draft.</summary>
    public Task ExecuteScriptAsync(WebTab tab, string script) =>
        ExecuteAsync(tab, new QueryRequest(script, false, tab.Filter, 0));

    /// <summary>Reloads the displayed results using their successful query snapshot, preserving the editor draft.</summary>
    public Task RefreshAsync(WebTab tab) => tab.Result is not null && _resultRequests.TryGetValue(tab.Id, out var request)
        ? ExecuteAsync(tab, request) : Task.CompletedTask;

    private async Task ExecuteAsync(WebTab tab, QueryRequest request)
    {
        if (tab.Busy || !_tabs.Contains(tab)) return;
        var previous = tab.Output;
        tab.Output = request.Browse ? null : new ScriptOutput();
        tab.Cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        tab.Busy = true;
        tab.Error = null;
        Changed?.Invoke();
        tab.Operation = ExecuteCoreAsync(tab, request, previous, tab.Cancellation.Token);
        try { await tab.Operation; }
        finally
        {
            tab.Busy = false;
            tab.Cancellation.Dispose();
            tab.Cancellation = null;
            tab.Operation = null;
            Changed?.Invoke();
        }
    }

    public void Cancel(WebTab tab) => tab.Cancellation?.Cancel();

    public async Task CloseAsync(WebTab tab)
    {
        Cancel(tab);
        if (tab.Operation is { } operation) await operation;
        await queries.CloseTabAsync(tab.Id, CancellationToken.None);
        if (tab.Output is { } output) await output.DisposeAsync();
        tab.Output = null;
        _tabs.Remove(tab);
        _resultRequests.Remove(tab.Id);
        tab.Result = null;
        if (Selected == tab) Selected = _tabs.LastOrDefault();
        Changed?.Invoke();
    }

    public async Task CloseConnectionAsync(ConnectionId id)
    {
        foreach (var tab in _tabs.Where(item => item.ConnectionId == id).ToArray()) await CloseAsync(tab);
        await connections.DisconnectAsync(id);
    }

    public async Task PageAsync(WebTab tab, int direction)
    {
        var page = tab.Page + direction;
        if (tab.Busy || tab.Result is null || page < 0 || direction > 0 && !tab.HasNext
            || !_resultRequests.TryGetValue(tab.Id, out var request)) return;
        if (request.Browse) await ExecuteAsync(tab, request with { Page = page });
        else
        {
            tab.Page = page;
            tab.HasNext = (tab.Page + 1) * PageSize < tab.Result?.Documents.Count;
            Changed?.Invoke();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _lifetime.CancelAsync();
        foreach (var tab in _tabs.ToArray()) await CloseAsync(tab);
        _lifetime.Dispose();
    }

    private async Task ExecuteCoreAsync(WebTab tab, QueryRequest request, ScriptOutput? previous, CancellationToken cancellationToken)
    {
        using var scope = logger.BeginScope(new Dictionary<string, object?>
        {
            [LogPropertyNames.ConnectionId] = tab.ConnectionId.Value, [LogPropertyNames.TabId] = tab.Id,
        });
        try
        {
            if (previous is not null) await previous.DisposeAsync();
            await limiter.EnterAsync(cancellationToken);
            try
            {
                await LoadAsync(tab, request, cancellationToken);
                _resultRequests[tab.Id] = request;
            }
            finally { limiter.Exit(); }
        }
        catch (QueryResultFormatException)
        {
            tab.Result = null;
            tab.EditableCollection = null;
            tab.HasNext = false;
            tab.Page = 0;
            _resultRequests.Remove(tab.Id);
            tab.Error = text[LocalizationKeys.Query.ResultFormatError];
        }
        catch (QueryTimeoutException exception) { tab.Error = text.Format(LocalizationKeys.Query.TimedOut, exception.Timeout.TotalSeconds); }
        catch (OperationCanceledException) { tab.Error = text[LocalizationKeys.Query.Cancelled]; }
        catch (Exception exception)
        {
            tab.Error = QueryErrorDetails.GetMessage(exception, text[LocalizationKeys.Query.Failed]);
        }
    }

    private async Task LoadAsync(WebTab tab, QueryRequest request, CancellationToken cancellationToken)
    {
        var connection = connections.Get(tab.ConnectionId);
        if (request.Browse && tab.Collection is not null)
        {
            var collection = new CollectionRef(DatabaseName.Create(tab.Database), CollectionName.Create(tab.Collection));
            var result = await queries.FindAsync(connection.Target, collection, request.Filter,
                new QueryExecutionOptions { Skip = request.Page * PageSize, Limit = PageSize + 1 }, cancellationToken);
            tab.HasNext = result.Documents.Count > PageSize;
            tab.Result = result with { Documents = result.Documents.Take(PageSize).ToArray() };
            tab.Page = request.Page;
            tab.EditableCollection = collection;
            return;
        }
        if (request.Script.Length > MaximumScriptCharacters) throw new DomainException(text[LocalizationKeys.Error.ScriptSize]);
        var context = new QueryExecutionContext
        {
            TabId = tab.Id, ConnectionId = tab.ConnectionId, Target = connection.Target,
            Database = tab.Database, Collection = tab.Collection, Script = request.Script,
        };
        var scriptResult = await queries.ExecuteAsync(context, tab.Output, cancellationToken);
        var source = DocumentQuerySource.Resolve(context, scriptResult);
        tab.Result = scriptResult;
        tab.Page = 0;
        tab.HasNext = tab.Result.Documents.Count > PageSize;
        tab.EditableCollection = source;
    }

    private sealed record QueryRequest(string Script, bool Browse, string Filter, int Page);
}
