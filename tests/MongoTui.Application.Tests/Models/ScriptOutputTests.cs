using AwesomeAssertions;
using MongoTui.Application.Models;

namespace MongoTui.Application.Tests.Models;

public sealed class ScriptOutputTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_KeepValidUnicodeTail_WhenPreviewBoundarySplitsCharacter(bool oneChunk)
    {
        await using var output = new ScriptOutput();
        var tail = new string('x', ScriptOutput.PreviewCharacters - 1);
        await output.AppendAsync(new("old", false));
        await output.AppendAsync(new(oneChunk ? "🚀" + tail : "🚀", false));
        if (!oneChunk) await output.AppendAsync(new(tail, false));

        var preview = output.ReadPreview();

        preview.Text.Should().Be(tail);
        preview.HasEarlierOutput.Should().BeTrue();
    }

    [Fact]
    public async Task Should_PreserveCompleteLog_WhenPreviewOverflows()
    {
        await using var output = new ScriptOutput();
        var first = "  start\r\n" + new string('я', ScriptOutput.PreviewCharacters - 16);
        var second = "ошибка 🚀\n";
        const string last = "  done  ";
        await output.AppendAsync(new(first, false));
        await output.AppendAsync(new(second, true));
        await output.AppendAsync(new(last, false));

        await using var stream = await output.OpenReadAsync(CancellationToken.None);
        await output.DisposeAsync();
        using var reader = new StreamReader(stream);
        var transcript = await reader.ReadToEndAsync();

        transcript.Should().Be(first + "\n[stderr] " + second + last);
        var preview = output.ReadPreview();
        preview.HasEarlierOutput.Should().BeTrue();
        preview.Text.Should().Be(transcript[^ScriptOutput.PreviewCharacters..]);
        preview.Text.Should().EndWith(last);
    }
}
