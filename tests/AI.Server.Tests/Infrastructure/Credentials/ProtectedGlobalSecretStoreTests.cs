// ReSharper disable UseCollectionExpression

using Moq;

namespace AI.Infrastructure.Tests.Credentials;

using AI.Domain.Projects;
using AI.Infrastructure.Credentials;
using AI.Infrastructure.Storage;
using AI.Infrastructure.Settings;
using AI.Infrastructure.Tests.Storage;
using AI.Contracts.FileSystem;
using Shouldly;
using Xunit;

public class ProtectedGlobalSecretStoreTests
{
    [Fact]
    public async Task ShouldClearAbsentSecretInAFreshDataDirectory()
    {
        var directory = Path.Combine("data", "absent");
        var location = new Mock<IUserStorageLocation>();
        location.SetupGet(i => i.RootDirectory).Returns(directory);
        var files = new MemoryFileSystem();
        var store = new ProtectedGlobalSecretStore(files, new GlobalSettingsPaths(location.Object), new PrefixDataProtector());
        await store.SetAsync("mcp-env", Guid.NewGuid(), null, CancellationToken.None);
        files.Files.ShouldBeEmpty();
    }
    private readonly MemoryFileSystem _fileSystem = new();
    private readonly ConnectionId _profileId = new(Guid.Parse("019f0000-0000-7000-8000-000000000001"));

    [Fact]
    public async Task ShouldProtectKeyBeforeWritingAndRestoreItOnRead()
    {
        // Given
        var store = CreateInstance();

        // When
        await store.SetAsync("connection", _profileId.Value, " secret ", CancellationToken.None);
        var key = await store.GetAsync("connection", _profileId.Value, CancellationToken.None);

        // Then
        key.ShouldBe("secret");
        _fileSystem.Files[GetPath()].ShouldNotContain("secret");
        (await store.ExistsAsync("connection", _profileId.Value, CancellationToken.None)).ShouldBeTrue();
    }

    [Fact]
    public async Task ShouldDeleteCredentialWhenKeyIsEmpty()
    {
        // Given
        var store = CreateInstance();
        await store.SetAsync("connection", _profileId.Value, "secret", CancellationToken.None);

        // When
        await store.SetAsync("connection", _profileId.Value, " ", CancellationToken.None);

        // Then
        (await store.ExistsAsync("connection", _profileId.Value, CancellationToken.None)).ShouldBeFalse();
    }

    [Fact]
    public async Task ShouldNotReadASecretThatWasNeverSaved()
    {
        // Given a file system that fails the test if a read reaches it: an absent secret is answered
        // by the existence check, because a read of an absent document is what the storage layer retries.
        var reads = 0;
        var location = new Mock<IUserStorageLocation>();
        location.SetupGet(i => i.RootDirectory).Returns("storage");
        var files = new Mock<IFileSystem>(MockBehavior.Strict);
        files.Setup(item => item.FileExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        files.Setup(item => item.ReadTextAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => reads++)
            .ReturnsAsync((string?)null);
        var store = new ProtectedGlobalSecretStore(files.Object, new GlobalSettingsPaths(location.Object),
            new PrefixDataProtector());

        // When
        var secret = await store.GetAsync("mcp-env", Guid.NewGuid(), CancellationToken.None);

        // Then
        secret.ShouldBeNull();
        reads.ShouldBe(0);
    }

    private ProtectedGlobalSecretStore CreateInstance()
    {
        var location = new Mock<IUserStorageLocation>();
        location.SetupGet(i => i.RootDirectory).Returns("storage");
        return new ProtectedGlobalSecretStore(
            _fileSystem,
            new GlobalSettingsPaths(location.Object),
            new PrefixDataProtector());
    }

    private string GetPath()
    {
        var location = new Mock<IUserStorageLocation>();
        location.SetupGet(i => i.RootDirectory).Returns("storage");
        return new GlobalSettingsPaths(location.Object).GetSecretPath("connection", _profileId.Value);
    }

    private sealed class PrefixDataProtector : IUserDataProtector
    {
        public byte[] Protect(byte[] data) => [1, .. data];

        public byte[] Unprotect(byte[] protectedData) => protectedData[1..];
    }
}
