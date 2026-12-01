using System.Text.Json;
using MongoDB.Bson;
using MongoTui.Application.Abstractions.Process;
using MongoTui.Application.Models;
using MongoTui.Application.Services;
using MongoTui.Domain.Exceptions;

namespace MongoTui.Infrastructure.Mongo.Cli;

/// <summary>Extracts the marked result from stdout while streaming the transcript.</summary>
internal sealed class ShellResultCapture(ScriptOutput? transcript, string marker) : IAsyncDisposable
{
    private readonly ScriptOutput _structured = new();
    private string _pending = string.Empty;
    private bool _readingResult;
    private bool _hasResult;
    private bool _array;

    public string Marker { get; } = marker;

    public async ValueTask AppendAsync(ProcessOutput chunk)
    {
        if (chunk.IsStandardError || _hasResult)
        {
            if (transcript is not null) await transcript.AppendAsync(chunk).ConfigureAwait(false);
            return;
        }

        var text = _readingResult ? chunk.Text : await FindResultAsync(chunk.Text).ConfigureAwait(false);
        if (text.Length == 0) return;
        // Extended JSON escapes the record separator inside string values.
        var end = text.IndexOf('\u001e');
        var data = end < 0 ? text : text[..end];
        if (_structured.Length == 0 && data.Length > 0) _array = data.StartsWith('[');
        await _structured.AppendAsync(new(data, false)).ConfigureAwait(false);
        // Keep the result visible in Raw, excluding the framing characters.
        await AppendStdoutAsync(end < 0 ? data : data + text[(end + 1)..]).ConfigureAwait(false);
        _hasResult = end >= 0;
    }

    private async ValueTask<string> FindResultAsync(string text)
    {
        text = _pending + text;
        _pending = string.Empty;
        var start = text.IndexOf(Marker, StringComparison.Ordinal);
        if (start >= 0)
        {
            await AppendStdoutAsync(text[..start]).ConfigureAwait(false);
            _readingResult = true;
            return text[(start + Marker.Length)..];
        }

        // The next read can complete a marker that straddles two pipe reads.
        var lastSeparator = text.LastIndexOf(Marker[0]);
        if (lastSeparator >= 0 && Marker.AsSpan().StartsWith(text.AsSpan(lastSeparator), StringComparison.Ordinal))
        {
            _pending = text[lastSeparator..];
            text = text[..lastSeparator];
        }
        await AppendStdoutAsync(text).ConfigureAwait(false);
        return string.Empty;
    }

    public ValueTask CompleteAsync(bool isShellCommand)
    {
        // Mongosh itself writes the result for shell commands, so it ends at EOF.
        if (isShellCommand && _structured.Length > 0) _hasResult = true;
        return AppendStdoutAsync(_pending);
    }

    private ValueTask AppendStdoutAsync(string text) => transcript?.AppendAsync(new(text, false)) ?? ValueTask.CompletedTask;

    public async Task<IReadOnlyList<BsonDocument>> ReadDocumentsAsync(CancellationToken cancellationToken)
    {
        if (!_hasResult) return [];

        try
        {
            if (_structured.Length > ScriptOutput.PreviewCharacters)
            {
                await using var stream = await _structured.OpenReadAsync(cancellationToken).ConfigureAwait(false);
                return await ReadStructuredAsync(stream, cancellationToken).ConfigureAwait(false);
            }
            return ParseDocuments(_structured.ReadPreview().Text.TrimEnd());
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or InvalidOperationException
            or OverflowException or BsonSerializationException or JsonException)
        {
            throw new QueryResultFormatException(exception);
        }
    }

    private async Task<IReadOnlyList<BsonDocument>> ReadStructuredAsync(Stream stream, CancellationToken cancellationToken)
    {
        var documents = new List<BsonDocument>();
        var options = new JsonSerializerOptions { MaxDepth = BsonDefaults.MaxSerializationDepth };
        var values = JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(stream, topLevelValues: !_array, options, cancellationToken);
        await foreach (var element in values.ConfigureAwait(false))
        {
            if (!_array && documents.Count != 0) throw new FormatException("Expected a single result value.");
            var text = element.GetRawText();
            if (_array) documents.Add(AsArrayItem(BsonTextCodec.ParseValue(text)));
            else documents.AddRange(ParseDocuments(text));
        }
        return documents;
    }

    private static BsonDocument AsArrayItem(BsonValue value) => value as BsonDocument ?? new BsonDocument("value", value);

    private static IReadOnlyList<BsonDocument> ParseDocuments(string text)
    {
        if (!text.StartsWith('[') && !text.StartsWith('{')) return [new BsonDocument("output", text)];
        var value = BsonTextCodec.ParseValue(text);
        return value is BsonArray array ? array.Select(AsArrayItem).ToList()
            : [value as BsonDocument ?? new BsonDocument("output", value.ToString() ?? string.Empty)];
    }

    public ValueTask DisposeAsync() => _structured.DisposeAsync();
}
