// DI guide: [Pure.DI conventions](../../docs/30-dependency-injection.md).
// ReSharper disable UnusedMember.Local
namespace AI.Server;

using System.Diagnostics;
using AI.FileSystem;
using Pure.DI;

/// <summary>Platform file-system bindings for the native host, its command line and desktop UI.</summary>
internal sealed class NativeFileSystemComposition
{
    [Conditional("DI")]
    private static void Setup() =>
        DI.Setup(kind: CompositionKind.Internal)
            .Hint(Hint.Comments, "Off")
            .Transient<SystemFileSystem, SystemPath, AtomicFileWriter>();
}
