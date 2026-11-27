using System.Text.Json.Serialization;

namespace CosmicChimps.Aspire.Hosting.Dokploy.Models;

public class CreateApplicationRequest
{
    [JsonPropertyName("name")]
    public required string Name { get; set; }

    [JsonPropertyName("environmentId")]
    public required string EnvironmentId { get; set; }

    [JsonPropertyName("appName")]
    public string? AppName { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("serverId")]
    public string? ServerId { get; set; }
}

public class ApplicationResponse
{
    [JsonPropertyName("applicationId")]
    public string? ApplicationId { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("appName")]
    public string? AppName { get; set; }

    [JsonPropertyName("applicationStatus")]
    public string? ApplicationStatus { get; set; }

    [JsonPropertyName("env")]
    public string? Env { get; set; }

    [JsonPropertyName("dockerImage")]
    public string? DockerImage { get; set; }

    /// <summary>Stored Swarm stop grace period in nanoseconds; null when unset. Dokploy may return the number as a string.</summary>
    [JsonPropertyName("stopGracePeriodSwarm")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public long? StopGracePeriodSwarm { get; set; }

    /// <summary>Stored Swarm rolling-update config; null when unset.</summary>
    [JsonPropertyName("updateConfigSwarm")]
    public SwarmUpdateConfig? UpdateConfigSwarm { get; set; }
}

/// <summary>Item returned by application.all — same shape as ApplicationResponse.</summary>
public class ApplicationListItem : ApplicationResponse { }

public class SaveDockerProviderRequest
{
    [JsonPropertyName("applicationId")]
    public required string ApplicationId { get; set; }

    [JsonPropertyName("dockerImage")]
    public string? DockerImage { get; set; }

    [JsonPropertyName("username")]
    public string? Username { get; set; }

    [JsonPropertyName("password")]
    public string? Password { get; set; }

    [JsonPropertyName("registryUrl")]
    public string? RegistryUrl { get; set; }
}

public class SaveEnvironmentRequest
{
    [JsonPropertyName("applicationId")]
    public required string ApplicationId { get; set; }

    /// <summary>
    /// Newline-separated KEY=VALUE pairs, e.g. "FOO=bar\nBAZ=qux".
    /// </summary>
    [JsonPropertyName("env")]
    public string? Env { get; set; }

    /// <summary>Required by Dokploy's Zod schema — send empty string by default.</summary>
    [JsonPropertyName("buildArgs")]
    public string BuildArgs { get; set; } = string.Empty;

    /// <summary>Required by Dokploy's Zod schema — send empty string by default.</summary>
    [JsonPropertyName("buildSecrets")]
    public string BuildSecrets { get; set; } = string.Empty;

    /// <summary>Required by Dokploy's Zod schema — false unless caller overrides.</summary>
    [JsonPropertyName("createEnvFile")]
    public bool CreateEnvFile { get; set; } = false;
}

public class DeployApplicationRequest
{
    [JsonPropertyName("applicationId")]
    public required string ApplicationId { get; set; }

    /// <summary>
    /// Becomes the <c>title</c> of the deployment record Dokploy creates — the only way to find
    /// THIS deploy in <c>deployment.all</c> afterwards. Dokploy defaults it to "Manual deployment".
    /// </summary>
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }
}

/// <summary>
/// Docker Swarm health check configuration.
/// All time values are in nanoseconds (1 second = 1_000_000_000 ns).
/// </summary>
public class HealthCheckSwarm
{
    /// <summary>
    /// The test command, e.g. ["CMD", "curl", "-f", "http://localhost:8080/health"].
    /// First element must be "CMD" or "CMD-SHELL".
    /// </summary>
    [JsonPropertyName("Test")]
    public required List<string> Test { get; set; }

    /// <summary>Time between health checks in nanoseconds.</summary>
    [JsonPropertyName("Interval")]
    public long Interval { get; set; } = 30_000_000_000L;

    /// <summary>Maximum time to wait for a health check response in nanoseconds.</summary>
    [JsonPropertyName("Timeout")]
    public long Timeout { get; set; } = 10_000_000_000L;

    /// <summary>Grace period before health checks start in nanoseconds.</summary>
    [JsonPropertyName("StartPeriod")]
    public long StartPeriod { get; set; } = 10_000_000_000L;

    /// <summary>Number of consecutive failures before the container is considered unhealthy.</summary>
    [JsonPropertyName("Retries")]
    public int Retries { get; set; } = 3;
}

/// <summary>
/// Request body for POST /api/application.update — only sets healthCheckSwarm, stopGracePeriodSwarm, and/or updateConfigSwarm.
/// Other fields are omitted (WhenWritingNull) so existing values are preserved.
/// </summary>
/// <remarks>
/// The field names are Dokploy's (verified against Dokploy v0.30.3). Dokploy's zod schema silently
/// strips unknown keys, so a wrong name does not error here — it just never takes effect.
/// <c>SwarmSettingsTests</c> pins these names against the bundled <c>dokploy.openapi.json</c>.
/// </remarks>
public class UpdateApplicationRequest
{
    [JsonPropertyName("applicationId")]
    public required string ApplicationId { get; set; }

    [JsonPropertyName("healthCheckSwarm")]
    public HealthCheckSwarm? HealthCheckSwarm { get; set; }

    /// <summary>
    /// Docker Swarm stop grace period in nanoseconds.
    /// This is the time Docker waits after sending SIGTERM before sending SIGKILL.
    /// Increase for services that need time for clean shutdown (e.g. PostgreSQL, RabbitMQ).
    /// null means "do not change the existing value".
    /// </summary>
    [JsonPropertyName("stopGracePeriodSwarm")]
    public long? StopGracePeriodSwarm { get; set; }

    /// <summary>
    /// Docker Swarm rolling update configuration.
    /// Use <c>Order: "stop-first"</c> for stateful single-replica services (PostgreSQL, RabbitMQ)
    /// to prevent the new container starting before the old one releases the data directory.
    /// null means "do not change the existing value".
    /// </summary>
    [JsonPropertyName("updateConfigSwarm")]
    public SwarmUpdateConfig? UpdateConfigSwarm { get; set; }
}

/// <summary>
/// Docker Swarm rolling update configuration, as Dokploy's <c>updateConfigSwarm</c> expects it:
/// PascalCase keys, a strict schema (<c>additionalProperties: false</c>) that requires
/// <c>Parallelism</c> and <c>Order</c>.
/// </summary>
public class SwarmUpdateConfig
{
    /// <summary>Number of tasks updated at once. Required by Dokploy, always sent.</summary>
    [JsonPropertyName("Parallelism")]
    public int Parallelism { get; set; } = 1;

    /// <summary>
    /// Update order: "stop-first" (stop old before starting new) or "start-first" (what Dokploy applies when
    /// nothing is configured). Use "stop-first" for any stateful service with a data directory lock
    /// (PostgreSQL, RabbitMQ, etc.).
    /// </summary>
    /// <remarks>
    /// Always set when sending. Not a C# <c>required</c> member so that a partial stored value
    /// read back from <c>application.one</c> still deserializes.
    /// </remarks>
    [JsonPropertyName("Order")]
    public string Order { get; set; } = string.Empty;

    /// <summary>What Swarm does when an update fails. "rollback" matches Dokploy's own default.</summary>
    [JsonPropertyName("FailureAction")]
    public string? FailureAction { get; set; } = "rollback";

    /// <summary>Delay between task updates in nanoseconds. null = omitted.</summary>
    [JsonPropertyName("Delay")]
    public long? Delay { get; set; }

    /// <summary>Time to monitor each updated task for failure, in nanoseconds. null = omitted.</summary>
    [JsonPropertyName("Monitor")]
    public long? Monitor { get; set; }

    /// <summary>Failure ratio tolerated during an update. null = omitted.</summary>
    [JsonPropertyName("MaxFailureRatio")]
    public double? MaxFailureRatio { get; set; }
}
