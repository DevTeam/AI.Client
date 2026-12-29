namespace AI.Infrastructure.Tests.Storage;

using AI.Application.Settings;
using AI.Bundles;
using AI.Contracts.Settings;
using AI.FileSystem;
using AI.Infrastructure.Settings;
using AI.Infrastructure.Storage;
using Moq;
using Shouldly;
using System.IO.Compression;
using Xunit;

public sealed class McpBundleTests
{
    public static byte[] Sample(string entry = "server.js", byte marker = 42, int manifestBytes = 0)
    {
        using var data = new MemoryStream();
        using (var archive = new ZipArchive(data, ZipArchiveMode.Create, true))
        {
            using (var stream = archive.CreateEntry(entry).Open()) stream.WriteByte(marker);
            using var manifest = archive.CreateEntry("manifest.json").Open();
            ReadOnlySpan<byte> json = """{"manifest_version":"0.3","name":"sample","version":"1.0.0","server":{"type":"node","entry_point":"server.js","mcp_config":{"command":"node","args":["${__dirname}/server.js"]}}}"""u8;
            manifest.Write(json);
            if (manifestBytes > json.Length)
                manifest.Write(System.Text.Encoding.ASCII.GetBytes(new string(' ', manifestBytes - json.Length)));
        }
        return data.ToArray();
    }

    [Fact]
    public void AcceptsExactly512KiBAndRejectsOneMoreByte()
    {
        const int limit = 512 * 1024;
        var data = Sample(manifestBytes: limit);
        using var zip = new ZipArchive(new MemoryStream(data));
        var reader = new McpBundleReader();
        reader.Inspect(zip, data).Name.ShouldBe("sample");

        var larger = Sample(manifestBytes: limit + 1);
        using var oversized = new ZipArchive(new MemoryStream(larger));
        Should.Throw<InvalidDataException>(() => reader.Inspect(oversized, larger)).Message.ShouldContain("512 KiB");
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("x/../../evil")]
    [InlineData("C:/evil")]
    [InlineData("link:stream")]
    [InlineData("CON.txt")]
    [InlineData("MANIFEST.JSON")]
    public void RefusesUnsafePaths(string path)
    {
        var data = Sample(path);
        using var zip = new ZipArchive(new MemoryStream(data));
        Should.Throw<InvalidDataException>(() => new McpBundleReader().Inspect(zip, data)).Message.ShouldContain("archive");
    }

    [Fact]
    public async Task InstallAndRemove()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var token = TestContext.Current.CancellationToken;
            var location = Mock.Of<IUserStorageLocation>(l => l.RootDirectory == root.FullName);
            var settings = new Mock<IGlobalSettingsService>();
            McpServerSettings? server = null;
            settings.Setup(s => s.UpsertMcpServerAsync(It.IsAny<McpServerSettings>(), null, It.IsAny<CancellationToken>()))
                .ReturnsAsync((McpServerSettings value, McpServerSettings? _, CancellationToken _) => new GlobalSettings([], [server = value], []));
            settings.Setup(s => s.GetAsync(token)).ReturnsAsync(() => new GlobalSettings([], [server!], []));
            using var store = new McpBundleStore(new SystemFileSystem(), new SystemPath(), location, new McpBundleReader(), settings.Object);
            var bytes = Environment.GetEnvironmentVariable("TEST_MCPB") is { } file ? await File.ReadAllBytesAsync(file, token) : Sample();
            var info = await store.ImportAsync(bytes, null, null, token);
            server.ShouldBeNull();
            (await store.ListAsync(token)).ShouldBeEmpty();
            await Should.ThrowAsync<InvalidDataException>(() => store.ImportAsync(bytes, "wrong", root.FullName, token));
            var installed = await store.ImportAsync(bytes, info.Sha256, root.FullName, token);
            server.ShouldNotBeNull().Enabled.ShouldBeFalse();
            server.Policy.ShouldBe("Ask");
            File.Exists(server.Arguments[0]).ShouldBeTrue();
            (await store.ListAsync(token)).Single().Id.ShouldBe(installed.Id);
            await Should.ThrowAsync<InvalidOperationException>(() => store.ImportAsync(bytes, info.Sha256, root.FullName, token));
            if (server.Command == "node")
            {
                var replacement = Sample(marker: 77);
                var preview = await store.ImportAsync(replacement, null, null, token);
                settings.Setup(s => s.UpsertMcpServerAsync(It.IsAny<McpServerSettings>(), server, It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new InvalidOperationException("Conflict"));
                await Should.ThrowAsync<InvalidOperationException>(() =>
                    store.UpdateAsync(installed.Id, info.Sha256, replacement, preview.Sha256, null, token));
                (await File.ReadAllBytesAsync(server.Arguments[0], token)).Single().ShouldBe((byte)42);
                (await store.ListAsync(token)).Single().Sha256.ShouldBe(info.Sha256);
                settings.Setup(s => s.UpsertMcpServerAsync(It.IsAny<McpServerSettings>(), server, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new GlobalSettings([], [server], []));
                var updated = await store.UpdateAsync(installed.Id, info.Sha256, replacement, preview.Sha256, null, token);
                updated.Id.ShouldBe(installed.Id);
                (await File.ReadAllBytesAsync(server.Arguments[0], token)).Single().ShouldBe((byte)77);
            }
            server = server with { Enabled = true };
            await Should.ThrowAsync<InvalidOperationException>(() => store.RemoveAsync(installed.Id, token));
            server = server with { Enabled = false };
            await store.RemoveAsync(installed.Id, token);
            settings.Verify(s => s.RemoveMcpServerAsync(installed.Id, server, token), Times.Once);
            Directory.Exists(server.WorkingDirectory).ShouldBeFalse();
            (await store.ListAsync(token)).ShouldBeEmpty();
        }
        finally { root.Delete(true); }
    }
}
