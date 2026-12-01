using MongoDB.Driver;
using MongoTui.Application.Abstractions.Process;
using Testcontainers.MongoDb;

namespace MongoTui.IntegrationTests;

/// <summary>Runs production MongoDB tool commands inside the test MongoDB container.</summary>
internal sealed class MongoContainerProcessRunner(MongoDbContainer container) : IProcessRunner
{
    public async Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
    {
        var prefix = request.Arguments[0].StartsWith("--uri=", StringComparison.Ordinal) ? "--uri=" : string.Empty;
        var connection = new MongoUrlBuilder(request.Arguments[0][prefix.Length..])
        {
            Server = new MongoServerAddress("127.0.0.1", 27017),
        };
        var environment = request.Environment?.Select(item => $"{item.Key}={item.Value}") ?? [];
        var result = await container.ExecAsync(
            ["env", .. environment, Path.GetFileName(request.FileName), prefix + connection, .. request.Arguments.Skip(1)],
            cancellationToken).ConfigureAwait(false);
        if (request.OnOutput is { } onOutput)
        {
            await onOutput(new(result.Stdout, false)).ConfigureAwait(false);
            await onOutput(new(result.Stderr, true)).ConfigureAwait(false);
        }
        var limit = request.CaptureTailCharacters ?? int.MaxValue;
        return new ProcessResult(checked((int)(result.ExitCode ?? -1)), Tail(result.Stdout, limit), Tail(result.Stderr, limit))
        {
            StandardOutputTruncated = result.Stdout.Length > limit,
        };
    }

    private static string Tail(string text, int limit)
    {
        if (text.Length <= limit) return text;
        var start = text.Length - limit;
        if (start < text.Length && char.IsLowSurrogate(text[start])) start++;
        return text[start..];
    }
}
