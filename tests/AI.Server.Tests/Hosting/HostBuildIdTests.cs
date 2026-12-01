namespace AI.Server.Tests.Hosting;

using AI.Contracts;
using Shouldly;
using Xunit;

public sealed class HostBuildIdTests
{
    [Fact]
    public void ShouldIgnoreTheOrderOfStamps()
    {
        // Given
        (string Name, long Size, long Ticks)[] stamps =
        [
            ("AI.Server.dll", 10, 100),
            ("wwwroot/css/app.css", 20, 200)
        ];

        // When
        var first = HostBuildId.From(stamps);
        var second = HostBuildId.From(stamps.Reverse());

        // Then
        first.ShouldBe(second);
    }

    [Fact]
    public void ShouldChangeWhenAFileChangesSize()
    {
        // Given
        (string Name, long Size, long Ticks)[] before = [("wwwroot/css/app.css", 20, 200)];
        (string Name, long Size, long Ticks)[] after = [("wwwroot/css/app.css", 21, 200)];

        // When
        var previous = HostBuildId.From(before);
        var current = HostBuildId.From(after);

        // Then
        current.ShouldNotBe(previous);
    }

    [Fact]
    public void ShouldChangeWhenAFileIsRewrittenWithTheSameSize()
    {
        // Given
        (string Name, long Size, long Ticks)[] before = [("AI.Server.dll", 20, 200)];
        (string Name, long Size, long Ticks)[] after = [("AI.Server.dll", 20, 201)];

        // When
        var previous = HostBuildId.From(before);
        var current = HostBuildId.From(after);

        // Then
        current.ShouldNotBe(previous);
    }

    [Fact]
    public void ShouldNameTheSameBuildFromTheSameStamps()
    {
        // Given
        (string Name, long Size, long Ticks)[] stamps = [("AI.Host.dll", 1, 2)];

        // When
        var id = HostBuildId.From(stamps);

        // Then
        id.ShouldBe("60678a6ebf9c10ac69851755061b3642");
    }
}
