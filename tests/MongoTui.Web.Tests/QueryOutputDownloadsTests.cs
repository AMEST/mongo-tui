using System.Net;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoTui.Application.Models;
using MongoTui.Web.Services;

namespace MongoTui.Web.Tests;

public sealed class QueryOutputDownloadsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_RequireCurrentSession_WhenRedeemingOutputTicket(bool revoke)
    {
        await using var host = await WebHostFixture.StartAsync();
        var token = await host.AuthenticateAsync();
        var sessions = host.Services.GetRequiredService<WebSessionStore>();
        var state = await host.Services.GetRequiredService<WebSecurityStamp>().ReadAsync(CancellationToken.None);
        var session = sessions.Authenticate(token, state.Revision)!;
        await using var output = new ScriptOutput();
        var text = new string('я', ScriptOutput.PreviewCharacters + 1);
        await output.AppendAsync(new(text, false));
        var ticket = host.Services.GetRequiredService<QueryOutputDownloads>().Issue(session, output);
        if (revoke) sessions.Revoke(session);
        host.Client.DefaultRequestHeaders.Authorization = null;
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["ticket"] = ticket.ToString() });

        using var response = await host.Client.PostAsync("/query-output", form);

        response.StatusCode.Should().Be(revoke ? HttpStatusCode.NotFound : HttpStatusCode.OK);
        if (!revoke)
        {
            response.Content.Headers.ContentDisposition!.FileNameStar.Should().Be("query-results.txt");
            (await response.Content.ReadAsStringAsync()).Should().Be(text);
        }
        using var repeated = await host.Client.PostAsync("/query-output", form);
        repeated.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
