using AwesomeAssertions;
using FakeItEasy;
using Microsoft.Extensions.Logging.Abstractions;
using MongoTui.Application.Abstractions.Process;
using MongoTui.Application.Models;
using MongoTui.Infrastructure.Mongo.Cli;
using MongoTui.Infrastructure.Options;
using MongoTui.Infrastructure.Process;

namespace MongoTui.Infrastructure.Tests.Mongo.Cli;

public sealed class ShellOutputCaptureTests
{
    [Theory]
    [InlineData("progress ", "")]
    [InlineData("[info] ", "")]
    [InlineData("[{\"field\":\"", "\"}]")]
    [InlineData("{\"field\":\"", "\"}")]
    [InlineData("{\"field\":\"", "\"}", true)]
    public async Task Should_KeepFullTranscriptAndOnlyStructuredDocuments_WhenOutputExceedsPreview(string prefix, string suffix, bool deeplyNested = false)
    {
        var value = new string('x', ScriptOutput.PreviewCharacters * 4);
        if (deeplyNested) suffix = "\",\"nested\":" + new string('[', 70) + "0" + new string(']', 70) + "}";
        var resultText = prefix + value + suffix;
        var log = suffix.Length == 0 ? "" : "[123] progress\n";
        var path = Path.GetTempFileName();
        try
        {
            var command = OperatingSystem.IsWindows()
                ? new ProcessRequest("cmd.exe", ["/d", "/c", "type", path])
                : new ProcessRequest("cat", [path]);
            var runner = A.Fake<IProcessRunner>();
            var stdout = string.Empty;
            ProcessResult? captured = null;
            A.CallTo(() => runner.RunAsync(A<ProcessRequest>._, A<CancellationToken>._))
                .ReturnsLazily(async (ProcessRequest request, CancellationToken token) =>
                {
                    stdout = suffix.Length == 0 ? resultText : $"{log}{request.Environment![ShellScript.MarkerVariable]}{resultText}\u001e";
                    await File.WriteAllTextAsync(path, stdout, token);
                    return captured = await new DefaultProcessRunner().RunAsync(
                        command with { OnOutput = request.OnOutput, CaptureTailCharacters = request.CaptureTailCharacters }, token);
                });
            await using var output = new ScriptOutput();
            await using var session = new MongoShellSession(runner, new MongoToolsLocator(new MongoToolsOptions()),
                new MongoConnectionTarget("mongodb://localhost"), NullLogger<MongoShellSession>.Instance);

            var result = await session.EvaluateAsync("script", null, output, CancellationToken.None);

            captured!.StandardOutputTruncated.Should().BeTrue();
            captured.StandardOutput.Should().Be(stdout[^ScriptOutput.PreviewCharacters..]);
            if (suffix.Length == 0) result.Documents.Should().BeEmpty();
            else result.Documents.Should().ContainSingle().Subject["field"].AsString.Should().Be(value);
            await using var stream = await output.OpenReadAsync(CancellationToken.None);
            using var reader = new StreamReader(stream);
            (await reader.ReadToEndAsync()).Should().Be(log + resultText);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Should_SeparateResultFromOutput_WhenMarkerSpansReads()
    {
        const string marker = "\u001eunique\u001f";
        const string json = "[{\"_id\":1}]";
        await using var output = new ScriptOutput();
        await using var capture = new ShellResultCapture(output, marker);
        await capture.AppendAsync(new("[2] no newline\u001eun", false));
        await capture.AppendAsync(new("ique\u001f" + json, false));
        await capture.AppendAsync(new("\u001eafter", false));

        var result = await capture.ReadDocumentsAsync(CancellationToken.None);

        result.Should().ContainSingle().Subject["_id"].AsInt32.Should().Be(1);
        output.ReadPreview().Text.Should().Be("[2] no newline" + json + "after");
    }
}
