namespace AI.Server.Tests.Hosting;

using AI.Contracts;
using AI.Contracts.FileSystem;
using AI.Server.Hosting;
using Shouldly;
using Xunit;

[Trait("Category", "Integration")]
public sealed class HostAddressFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ai-host-address-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_root, HostProtocol.AddressFileName);

    private HostAddressFile NewFile()
    {
        var files = new SystemFileSystem();
        return new HostAddressFile(new InstanceStorageLocation(new ServerOptions(_root, null, true)), files,
            new AtomicFileWriter(files), new PublishedHostFile(files), new HostDescriptor());
    }

    [Fact]
    public async Task PublishesThisProcessAndWithdrawsItOnDispose()
    {
        var token = TestContext.Current.CancellationToken;
        var file = NewFile();

        var publication = await file.PublishAsync(new Uri("http://127.0.0.1:52190/"), token);

        var published = (await NewFile().ReadAsync(token)).ShouldNotBeNull();
        published.Address.ShouldBe(new Uri("http://127.0.0.1:52190/"));
        published.ProcessId.ShouldBe(Environment.ProcessId);
        published.ProductName.ShouldBe(HostProtocol.ProductName);
        published.ApiVersion.ShouldBe(HostProtocol.ApiVersion);
        published.BuildId.ShouldBe(new HostDescriptor().BuildId);
        await publication.DisposeAsync();
        File.Exists(FilePath).ShouldBeFalse();
    }

    [Theory]
    [InlineData("http://0.0.0.0:52190/")]
    [InlineData("http://[::]:52190/")]
    public async Task PublishesAWildcardBindingAsLoopback(string bound)
    {
        var token = TestContext.Current.CancellationToken;

        await using var publication = await NewFile().PublishAsync(new Uri(bound), token);

        (await NewFile().ReadAsync(token)).ShouldNotBeNull().Address.ShouldBe(new Uri("http://127.0.0.1:52190/"));
    }

    [Fact]
    public async Task LeavesTheAddressOfAnotherProcessInPlace()
    {
        var token = TestContext.Current.CancellationToken;
        var publication = await NewFile().PublishAsync(new Uri("http://127.0.0.1:52190/"), token);
        var other = new PublishedHost(new Uri("http://127.0.0.1:52191/"), Environment.ProcessId + 1,
            HostProtocol.ProductName, HostProtocol.ApiVersion, "1.0.0", "0123456789abcdef0123456789abcdef");
        await File.WriteAllTextAsync(FilePath, System.Text.Json.JsonSerializer.Serialize(other,
            System.Text.Json.JsonSerializerOptions.Web), token);

        await publication.DisposeAsync();

        (await NewFile().ReadAsync(token)).ShouldBe(other);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("{\"processId\": 12}")]
    public async Task ReadsNothingFromAMissingOrBrokenFile(string? content)
    {
        var token = TestContext.Current.CancellationToken;
        if (content is not null)
        {
            Directory.CreateDirectory(_root);
            await File.WriteAllTextAsync(FilePath, content, token);
        }

        (await NewFile().ReadAsync(token)).ShouldBeNull();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
