using System.Text.Json;
using MongoDB.Bson;
using MongoTui.Application.Abstractions.Process;
using MongoTui.Application.Models;
using MongoTui.Application.Services;

namespace MongoTui.Infrastructure.Mongo.Cli;

/// <summary>Separates candidate structured stdout from the interleaved user transcript.</summary>
internal sealed class ShellResultCapture(ScriptOutput? transcript) : IAsyncDisposable
{
    private ScriptOutput? _structured;
    private bool _classified;
    private bool _array;

    public async ValueTask AppendAsync(ProcessOutput chunk)
    {
        if (transcript is not null) await transcript.AppendAsync(chunk).ConfigureAwait(false);
        if (chunk.IsStandardError) return;
        if (!_classified)
        {
            var content = chunk.Text.AsSpan().TrimStart();
            if (content.IsEmpty) return;
            _classified = true;
            _array = content[0] == '[';
            if (_array || content[0] == '{') _structured = new ScriptOutput();
        }
        if (_structured is not null) await _structured.AppendAsync(chunk).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<BsonDocument>> ReadDocumentsAsync(ProcessResult result, CancellationToken cancellationToken)
    {
        var text = result.StandardOutput.Trim();
        if (text.Length == 0 && !result.StandardOutputTruncated) return [];
        try
        {
            if (result.StandardOutputTruncated)
            {
                if (_structured is null) return [];
                await using var stream = await _structured.OpenReadAsync(cancellationToken).ConfigureAwait(false);
                return await ReadStructuredAsync(stream, cancellationToken).ConfigureAwait(false);
            }
            if (text.StartsWith('[') || text.StartsWith('{')) return Documents(BsonTextCodec.ParseValue(text));
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or InvalidOperationException
            or OverflowException or BsonSerializationException or JsonException)
        {
            // Logs may start with JSON punctuation but contain unstructured text.
        }
        return result.StandardOutputTruncated ? [] : [new BsonDocument("output", text)];
    }

    private async Task<IReadOnlyList<BsonDocument>> ReadStructuredAsync(Stream stream, CancellationToken cancellationToken)
    {
        var documents = new List<BsonDocument>();
        var options = new JsonSerializerOptions { MaxDepth = BsonDefaults.MaxSerializationDepth };
        var values = JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(stream, topLevelValues: !_array, options, cancellationToken);
        await foreach (var element in values.ConfigureAwait(false))
        {
            if (!_array && documents.Count != 0) return [];
            var value = BsonTextCodec.ParseValue(element.GetRawText());
            if (_array) documents.Add(AsArrayItem(value));
            else documents.AddRange(Documents(value));
        }
        return documents;
    }

    private static BsonDocument AsArrayItem(BsonValue value) => value as BsonDocument ?? new BsonDocument("value", value);

    private static IReadOnlyList<BsonDocument> Documents(BsonValue value) => value is BsonArray array
        ? array.Select(AsArrayItem).ToList()
        : [value as BsonDocument ?? new BsonDocument("output", value.ToString() ?? string.Empty)];

    public ValueTask DisposeAsync() => _structured?.DisposeAsync() ?? ValueTask.CompletedTask;
}
