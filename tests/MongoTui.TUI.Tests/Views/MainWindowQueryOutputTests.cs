using AwesomeAssertions;
using MongoTui.Application.Models;
using MongoTui.TUI.Views;

namespace MongoTui.TUI.Tests.Views;

public sealed class MainWindowQueryOutputTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_RespectOverwriteChoice_WhenTranscriptAlreadyExists(bool overwrite)
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "query-output.txt");
        try
        {
            await File.WriteAllTextAsync(path, "old transcript");
            await using var output = new ScriptOutput();
            await output.AppendAsync(new("new", false));

            var save = () => MainWindow.SaveOutputAsync(output, path, overwrite, CancellationToken.None);

            if (overwrite) await save();
            else await save.Should().ThrowAsync<IOException>();
            (await File.ReadAllTextAsync(path)).Should().Be(overwrite ? "new" : "old transcript");
            Directory.GetFiles(directory.FullName).Should().ContainSingle();
        }
        finally { directory.Delete(recursive: true); }
    }
}
