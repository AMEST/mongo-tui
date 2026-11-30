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
        var stdout = prefix + value + suffix;
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, stdout);
            var command = OperatingSystem.IsWindows()
                ? new ProcessRequest("cmd.exe", ["/d", "/c", "type", path])
                : new ProcessRequest("cat", [path]);
            var runner = A.Fake<IProcessRunner>();
            ProcessResult? captured = null;
            A.CallTo(() => runner.RunAsync(A<ProcessRequest>._, A<CancellationToken>._))
                .ReturnsLazily(async (ProcessRequest request, CancellationToken token) =>
                    captured = await new DefaultProcessRunner().RunAsync(command with
                    {
                        OnOutput = request.OnOutput, CaptureTailCharacters = request.CaptureTailCharacters,
                    }, token));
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
            (await reader.ReadToEndAsync()).Should().Be(stdout);
        }
        finally { File.Delete(path); }
    }
}
