using System.Runtime.InteropServices;

namespace LedgerFlow.IntegrationTests.Infrastructure;

/// <summary>
/// A fact that is skipped when no Docker engine is reachable (e.g. a laptop without Docker).
/// CI sets LEDGERFLOW_REQUIRE_DOCKER=true so the tests can never be skipped silently there.
/// </summary>
public sealed class DockerFactAttribute : FactAttribute
{
    public DockerFactAttribute()
    {
        if (!DockerProbe.IsAvailable)
            Skip = "Docker is not available: integration tests need Testcontainers.";
    }
}

public static class DockerProbe
{
    private static readonly Lazy<bool> Available = new(Detect);

    public static bool IsAvailable => Available.Value;

    private static bool Detect()
    {
        if (string.Equals(Environment.GetEnvironmentVariable("LEDGERFLOW_REQUIRE_DOCKER"), "true", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOCKER_HOST")))
            return true;

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            try
            {
                return Directory.GetFiles(@"\\.\pipe\").Any(p => p.EndsWith("docker_engine", StringComparison.OrdinalIgnoreCase));
            }
            catch (IOException)
            {
                return false;
            }
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return File.Exists("/var/run/docker.sock") || File.Exists(Path.Combine(home, ".docker", "run", "docker.sock"));
    }
}
