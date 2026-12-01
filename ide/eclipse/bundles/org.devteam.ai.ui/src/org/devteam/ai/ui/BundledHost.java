package org.devteam.ai.ui;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.AtomicMoveNotSupportedException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.Comparator;
import java.util.List;
import java.util.zip.ZipInputStream;

import org.eclipse.core.runtime.IStatus;
import org.eclipse.core.runtime.Platform;
import org.osgi.framework.Bundle;

/** Materializes the platform-specific Host on disk, where its native executables can run. */
final class BundledHost {
    private BundledHost() {
    }

    static List<String> command(boolean workspaceData) throws IOException {
        var platform = Platform.getOS();
        var architecture = Platform.getOSArch();
        var runtime = runtime(platform, architecture);
        if (runtime == null)
            throw new IOException("AI Client Host is unavailable for " + platform + "/" + architecture + ".");
        var path = executable(Activator.getDefault().getBundle(), runtime, cache(platform));
        if (!workspaceData) return List.of(path.toString(), "acp", "--embedded-host");
        return List.of(path.toString(), "acp", "--embedded-host", "--data-dir", dataDirectory());
    }

    /**
     * The data directory of a Host that keeps its data in the workspace: the plugin's own store, so
     * that stopping the workbench leaves the shared Host alone.
     */
    static String dataDirectory() {
        return Activator.getDefault().getStateLocation().append("ai-client").toOSString();
    }

    static String runtime(String platform, String architecture) {
        if (Platform.OS_MACOSX.equals(platform) && "aarch64".equals(architecture)) return "osx-arm64";
        if (!"x86_64".equals(architecture)) return null;
        return switch (platform) {
            case Platform.OS_WIN32 -> "win-x64";
            case Platform.OS_LINUX -> "linux-x64";
            case Platform.OS_MACOSX -> "osx-x64";
            default -> null;
        };
    }

    static Path executable(Bundle bundle, String runtime, Path cache) throws IOException {
        var payload = bundle.getResource("host/" + runtime + ".zip");
        var digest = bundle.getResource("host/" + runtime + ".sha256");
        if (payload == null || digest == null)
            throw new IOException("The AI Client Host fragment for " + runtime + " is missing. Install the complete p2 update site.");

        final String hash;
        try (var stream = digest.openStream()) {
            hash = new String(stream.readNBytes(65), StandardCharsets.US_ASCII).trim();
        }
        if (!hash.matches("[0-9a-f]{64}")) throw new IOException("The bundled Host has an invalid content identifier.");

        var windows = runtime.startsWith("win-");
        var name = windows ? "AI.Host.exe" : "AI.Host";
        var directory = cache.resolve(runtime).resolve(hash);
        var executable = directory.resolve(name);
        if (Files.isExecutable(executable)) return executable;

        Files.createDirectories(directory.getParent());
        var staging = Files.createTempDirectory(directory.getParent(), "host-");
        try {
            try (var archive = new ZipInputStream(payload.openStream())) {
                for (var entry = archive.getNextEntry(); entry != null; entry = archive.getNextEntry()) {
                    var target = staging.resolve(entry.getName()).normalize();
                    if (!target.startsWith(staging)) throw new IOException("The bundled Host archive contains an invalid path.");
                    if (entry.isDirectory()) Files.createDirectories(target);
                    else {
                        Files.createDirectories(target.getParent());
                        Files.copy(archive, target);
                    }
                }
            }
            if (!windows) {
                for (var relative : List.of("AI.Host", "AI.Sandbox", "mcp/AI.Mcp.BuiltIn", "mcp/AI.Sandbox")) {
                    var app = staging.resolve(relative);
                    if (Files.isRegularFile(app) && !app.toFile().setExecutable(true, true))
                        throw new IOException("Cannot make the bundled " + relative + " executable.");
                }
            }
            if (!Files.isExecutable(staging.resolve(name))) throw new IOException("The bundled Host executable is missing.");
            try {
                try {
                    Files.move(staging, directory, StandardCopyOption.ATOMIC_MOVE);
                } catch (AtomicMoveNotSupportedException error) {
                    Files.move(staging, directory);
                }
            } catch (IOException error) {
                // Another Eclipse instance may have finished extracting the same payload first.
                if (!Files.isExecutable(executable)) throw error;
            }
            return executable;
        } finally {
            if (Files.exists(staging)) {
                try (var entries = Files.walk(staging)) {
                    for (var entry : entries.sorted(Comparator.reverseOrder()).toList()) Files.deleteIfExists(entry);
                } catch (IOException error) {
                    Activator.log(IStatus.WARNING, "Could not remove temporary Host files.", error);
                }
            }
        }
    }

    private static Path cache(String platform) {
        var home = Path.of(System.getProperty("user.home"));
        var base = switch (platform) {
            case Platform.OS_WIN32 -> System.getenv("LOCALAPPDATA");
            case Platform.OS_LINUX -> System.getenv("XDG_CACHE_HOME");
            default -> null;
        };
        if (base != null && Path.of(base).isAbsolute()) return Path.of(base, "AI Client", "ide-host");
        var fallback = switch (platform) {
            case Platform.OS_WIN32 -> home.resolve("AppData").resolve("Local");
            case Platform.OS_MACOSX -> home.resolve("Library").resolve("Caches");
            default -> home.resolve(".cache");
        };
        return fallback.resolve("AI Client").resolve("ide-host");
    }
}
