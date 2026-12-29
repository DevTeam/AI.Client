namespace AI.Web.Tests.Components;

using AI.Web.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using Moq;
using Shouldly;
using Xunit;

public sealed class BrowserTurnCardRenderingTests
{
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true, false)]
    public async Task RestoresOnlyTheMatchingLiveCard(bool opened, bool sameBranch, bool sameTurn, bool available = true)
    {
        var branch = Guid.NewGuid();
        var turn = Guid.NewGuid();
        var expanded = new HashSet<(Guid, Guid)>();
        if (opened) expanded.Add((branch, turn));
        var expected = opened && sameBranch && sameTurn;
        var handler = new SnapshotHandler(available);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        var registrations = new ServiceCollection();
        registrations.AddSingleton(client);
        registrations.AddSingleton(Mock.Of<IJSRuntime>());
        await using var services = registrations.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var card = await renderer.RenderComponentAsync<BrowserTurnCard>(ParameterView.FromDictionary(
                new Dictionary<string, object?>
                {
                    [nameof(BrowserTurnCard.Branch)] = sameBranch ? branch : Guid.NewGuid(),
                    [nameof(BrowserTurnCard.TurnId)] = sameTurn ? turn : Guid.NewGuid(),
                    [nameof(BrowserTurnCard.ExpandedTurns)] = expanded,
                    [nameof(BrowserTurnCard.Reply)] = Guid.NewGuid()
                }));
            return card.ToHtmlString();
        });
        html.Contains("is-expanded").ShouldBe(expected);
        html.Contains("data:image/jpeg;base64,").ShouldBe(expected && available);
        html.Contains("Saved a snapshot").ShouldBe(expected && available);
        html.Contains("No snapshot available").ShouldBe(expected && !available);
        handler.Requests.ShouldBe(expected ? 1 : 0);
    }

    private sealed class SnapshotHandler(bool available) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(available ? """{"data":"/9j/","snapshotCount":1}""" : """{"error":"Snapshot unavailable."}""", System.Text.Encoding.UTF8, "application/json")
            });
        }
    }
}
