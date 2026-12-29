namespace AI.Infrastructure.Tests.Storage;

using AI.Bundles;
using System.Net;
using Shouldly;
using Xunit;

public sealed class BundleSourceTests
{
    private sealed class Handler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = request.RequestUri!.Host switch
            {
                "registry.modelcontextprotocol.io" => new HttpResponseMessage { Content = new StringContent(
                    """{"servers":[{"server":{"name":"sample","version":"1","packages":[{"registryType":"mcpb","identifier":"asset"}]}}]}""") },
                "api.github.com" => new HttpResponseMessage { Content = new StringContent(
                    """{"tag_name":"v2","assets":[{"browser_download_url":"https://github.com/a/b/releases/download/v2/a.mcpb","digest":"sha256:abc"}]}""") },
                "github.com" => new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://localhost/secret") } },
                _ => throw new InvalidOperationException("Unexpected network access.")
            };
            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task SearchAndRejectUntrustedDownloads()
    {
        using var source = new BundleSource(new Handler());
        var token = TestContext.Current.CancellationToken;
        (await source.SearchAsync("sample", token)).Single().Url.ShouldBe("asset");
        var release = (await source.SearchAsync("a/b", token)).Single();
        release.Sha256.ShouldBe("abc");
        await Should.ThrowAsync<HttpRequestException>(() => source.DownloadAsync(release.Url, token));
        await Should.ThrowAsync<ArgumentException>(() => source.DownloadAsync("https://localhost/file.mcpb", token));
    }
}
