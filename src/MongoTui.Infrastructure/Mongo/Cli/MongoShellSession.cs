using System.Text.Json;
using Microsoft.Extensions.Logging;
using MongoTui.Application.Abstractions.Mongo;
using MongoTui.Application.Abstractions.Process;
using MongoTui.Application.Models;
using MongoTui.Domain.Exceptions;
using MongoTui.Domain.Queries;

namespace MongoTui.Infrastructure.Mongo.Cli;

/// <summary>
/// Evaluates scripts once in <c>mongosh</c> and streams both output pipes.
/// </summary>
public sealed class MongoShellSession : IMongoShellSession
{
    private readonly IProcessRunner _runner;
    private readonly MongoToolsLocator _tools;
    private readonly MongoConnectionTarget _target;
    private readonly ILogger<MongoShellSession> _logger;

    public MongoShellSession(IProcessRunner runner, MongoToolsLocator tools, MongoConnectionTarget target, ILogger<MongoShellSession> logger)
    {
        _runner = runner;
        _tools = tools;
        _target = target;
        _logger = logger;
    }

    public bool IsRunning => true;

    public Task<QueryResult> EvaluateAsync(string script, string? database, CancellationToken cancellationToken) =>
        EvaluateAsync(script, database, null, cancellationToken);

    public async Task<QueryResult> EvaluateAsync(string script, string? database, ScriptOutput? output, CancellationToken cancellationToken)
    {
        _logger.LogDebug("mongosh: evaluating script ({ScriptLength} chars)", script.Length);

        var marker = $"\u001e{Guid.NewGuid():N}\u001f";
        var isShellCommand = ShellScript.IsShellCommand(script);
        await using var capture = new ShellResultCapture(output, marker);
        var result = await _runner.RunAsync(CreateRequest(script, database, isShellCommand, capture), cancellationToken).ConfigureAwait(false);
        await capture.CompleteAsync(isShellCommand).ConfigureAwait(false);

        _logger.LogDebug(
            "mongosh: exit={ExitCode}, captured stdout={StdoutChars} chars, captured stderr={StderrChars} chars",
            result.ExitCode,
            result.StandardOutput.Length,
            result.StandardError.Length);

        if (result.ExitCode != 0)
        {
            throw new QueryExecutionException(DescribeError(result));
        }

        if (!string.IsNullOrWhiteSpace(result.StandardError))
        {
            _logger.LogWarning("Captured {StderrChars} characters from mongosh stderr", result.StandardError.Length);
        }

        return new QueryResult { Kind = QueryResultKind.Scalar, Documents = await capture.ReadDocumentsAsync(cancellationToken).ConfigureAwait(false) };
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private ProcessRequest CreateRequest(string script, string? database, bool isShellCommand, ShellResultCapture capture)
    {
        var arguments = new List<string> { _target.ConnectionString, "--quiet", "--norc", "--json=canonical" };
        var environment = new Dictionary<string, string> { [ShellScript.MarkerVariable] = capture.Marker };
        if (!isShellCommand)
        {
            arguments.Add("--exposeAsyncRewriter");
            environment[ShellScript.ScriptVariable] = script;
        }
        if (database is not null)
            arguments.AddRange(["--eval", $"db = db.getSiblingDB({JsonSerializer.Serialize(database)})"]);
        if (isShellCommand) arguments.AddRange(["--eval", ShellScript.StartResult]);
        arguments.AddRange(["--eval", isShellCommand ? script : ShellScript.Evaluate]);
        return new ProcessRequest(_tools.Resolve("mongosh"), arguments, Environment: environment)
        {
            OnOutput = capture.AppendAsync,
            CaptureTailCharacters = ScriptOutput.PreviewCharacters,
        };
    }

    private static string DescribeError(ProcessResult result)
    {
        if (ExtractJsonMessage(result.StandardOutput) is { } message)
        {
            return message;
        }

        var error = result.StandardError.Trim();

        if (error.Length > 0)
        {
            return $"mongosh failed:{Environment.NewLine}{error}";
        }

        return $"mongosh exited with code {result.ExitCode}.";
    }

    private static string? ExtractJsonMessage(string output)
    {
        var text = output.AsSpan().TrimEnd();
        var start = FindTrailingObject(text);
        if (start < 0) return null;

        try
        {
            using var document = JsonDocument.Parse(output.AsMemory(start, text.Length - start));
            var root = document.RootElement;
            if (!text[..start].Trim().IsEmpty && !(root.TryGetProperty("name", out _) && root.TryGetProperty("stack", out _)))
                return null;

            if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
            {
                return string.IsNullOrWhiteSpace(message.GetString()) ? null : message.GetString();
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    // In canonical mode mongosh appends the error object to stdout, even after a log with no newline.
    private static int FindTrailingObject(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || text[^1] != '}') return -1;
        var depth = 0;
        var quoted = false;
        for (var i = text.Length - 1; i >= 0; i--)
        {
            var character = text[i];
            if (character == '"' && !IsEscaped(text, i)) quoted = !quoted;
            if (quoted) continue;
            if (character == '}') depth++;
            if (character == '{' && --depth == 0) return i;
        }
        return -1;
    }

    private static bool IsEscaped(ReadOnlySpan<char> text, int index)
    {
        var start = index;
        while (start > 0 && text[start - 1] == '\\') start--;
        return (index - start) % 2 != 0;
    }
}
