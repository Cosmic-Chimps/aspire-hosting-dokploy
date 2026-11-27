using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CosmicChimps.Aspire.Hosting.Dokploy;
using CosmicChimps.Aspire.Hosting.Dokploy.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CosmicChimps.Aspire.Hosting.Dokploy.Tests;

/// <summary>
/// Guards the Swarm settings (<c>WithDokployStatefulService</c> / <c>WithDokployStopGracePeriod</c> /
/// <c>WithDokployUpdateOrder</c>).
/// </summary>
/// <remarks>
/// These used to be sent as <c>stopGracePeriod</c> / <c>updateConfig</c>, names Dokploy does not have.
/// Dokploy strips unknown keys and answers 500 "No values to set", which was logged as a warning, so
/// every "stateful" service was redeployed start-first. The names are now pinned against Dokploy's
/// schema, a failed update fails the deploy, and the stored value is read back and checked.
/// </remarks>
public class SwarmSettingsTests
{
    private const string Image = "ghcr.io/cosmic-chimps/api:1";
    private const long TwoMinutesNs = 120_000_000_000L;

    private const string StoredStopFirst =
        """{"stopGracePeriodSwarm":120000000000,"updateConfigSwarm":{"Parallelism":1,"Order":"stop-first","FailureAction":"rollback"}}""";

    // ── Serialization pins ────────────────────────────────────────────────────

    [Fact]
    public void UpdateRequest_SerializesDokploysSwarmFieldNames()
    {
        var payload = SerializeSwarmRequest();

        Assert.Equal(
            ["applicationId", "stopGracePeriodSwarm", "updateConfigSwarm"],
            payload.Select(p => p.Key).Order(StringComparer.Ordinal).ToArray()
        );
        Assert.False(payload.ContainsKey("stopGracePeriod"));
        Assert.False(payload.ContainsKey("updateConfig"));
        Assert.Equal(TwoMinutesNs, payload["stopGracePeriodSwarm"]!.GetValue<long>());

        var update = payload["updateConfigSwarm"]!.AsObject();
        Assert.Equal(1, update["Parallelism"]!.GetValue<int>());
        Assert.Equal("stop-first", update["Order"]!.GetValue<string>());
        Assert.Equal("rollback", update["FailureAction"]!.GetValue<string>());
        Assert.False(update.ContainsKey("order"));
        Assert.False(update.ContainsKey("parallelism"));
        // Unset optionals are omitted rather than sent as null (Dokploy's schema wants numbers).
        Assert.False(update.ContainsKey("Delay"));
        Assert.False(update.ContainsKey("Monitor"));
        Assert.False(update.ContainsKey("MaxFailureRatio"));
    }

    [Fact]
    public void UpdateRequest_MatchesDokploysOpenApiSchema()
    {
        var update = LoadApplicationUpdateSchema();
        var props = update["properties"]!.AsObject();
        var payload = SerializeSwarmRequest();

        foreach (var key in payload.Select(p => p.Key))
            Assert.True(props.ContainsKey(key), $"application.update has no '{key}'");

        var swarm = FindObjectSchema(props["updateConfigSwarm"]!);
        var swarmProps = swarm["properties"]!.AsObject();
        var sent = payload["updateConfigSwarm"]!.AsObject();

        foreach (var key in sent.Select(p => p.Key))
            Assert.True(swarmProps.ContainsKey(key), $"updateConfigSwarm has no '{key}'");
        foreach (var required in swarm["required"]!.AsArray().Select(n => n!.GetValue<string>()))
            Assert.True(sent.ContainsKey(required), $"updateConfigSwarm requires '{required}'");
        Assert.False(swarm["additionalProperties"]!.GetValue<bool>());

        // The health check shares the same strict-schema trap.
        var health = JsonNode.Parse(
            JsonSerializer.Serialize(
                new UpdateApplicationRequest
                {
                    ApplicationId = "app-1",
                    HealthCheckSwarm = new HealthCheckSwarm { Test = ["CMD", "true"] },
                },
                DokployApiClient.JsonSerializerOptions
            )
        )!.AsObject();
        var healthProps = FindObjectSchema(props["healthCheckSwarm"]!)["properties"]!.AsObject();
        foreach (var key in health["healthCheckSwarm"]!.AsObject().Select(p => p.Key))
            Assert.True(healthProps.ContainsKey(key), $"healthCheckSwarm has no '{key}'");
    }

    [Fact]
    public void ApplicationResponse_ReadsSwarmSettings_ToleratingStringsAndNulls()
    {
        var number = Read("""{"stopGracePeriodSwarm":120000000000,"updateConfigSwarm":{"Parallelism":1,"Order":"stop-first"}}""");
        Assert.Equal(TwoMinutesNs, number.StopGracePeriodSwarm);
        Assert.Equal("stop-first", number.UpdateConfigSwarm?.Order);

        var text = Read("""{"stopGracePeriodSwarm":"120000000000"}""");
        Assert.Equal(TwoMinutesNs, text.StopGracePeriodSwarm);

        foreach (var json in new[] { "{}", """{"stopGracePeriodSwarm":null,"updateConfigSwarm":null}""" })
        {
            var empty = Read(json);
            Assert.Null(empty.StopGracePeriodSwarm);
            Assert.Null(empty.UpdateConfigSwarm);
        }
    }

    // ── Deploy behaviour ──────────────────────────────────────────────────────

    [Fact]
    public async Task HappyPath_VerifiesReadBack_AndDeploys()
    {
        var handler = new RecordingHandler { ApplicationOne = StoredStopFirst };

        var pending = await Deploy(new DokployResource("test"), handler);

        Assert.NotNull(pending);
        var update = handler.Requests.Single(r => r.Endpoint == "application.update");
        var sent = JsonNode.Parse(update.Body!)!.AsObject();
        Assert.Equal("stop-first", sent["updateConfigSwarm"]!["Order"]!.GetValue<string>());
        Assert.Equal(TwoMinutesNs, sent["stopGracePeriodSwarm"]!.GetValue<long>());

        var calls = handler.Calls;
        Assert.True(
            calls.IndexOf("POST application.update") < calls.IndexOf("GET application.one"),
            Describe(handler)
        );
        Assert.True(
            calls.IndexOf("GET application.one") < calls.IndexOf("POST application.deploy"),
            Describe(handler)
        );
    }

    [Fact]
    public async Task HappyPath_AcceptsGracePeriodStoredAsString()
    {
        var handler = new RecordingHandler
        {
            ApplicationOne = """{"stopGracePeriodSwarm":"120000000000","updateConfigSwarm":{"Parallelism":1,"Order":"stop-first"}}""",
        };

        await Deploy(new DokployResource("test"), handler);

        Assert.Contains("POST application.deploy", handler.Calls);
    }

    [Fact]
    public async Task UpdateRejectedWith500_FailsTheDeploy_InsteadOfWarning()
    {
        var handler = new RecordingHandler
        {
            ApplicationUpdateStatus = HttpStatusCode.InternalServerError,
            ApplicationUpdateBody = """{"message":"No values to set"}""",
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Deploy(new DokployResource("test"), handler));

        Assert.Contains("api", ex.Message);
        Assert.Contains("stopGracePeriodSwarm", ex.Message);
        Assert.Contains("updateConfigSwarm", ex.Message);
        Assert.Contains("v0.30.3", ex.Message);
        Assert.Contains("start-first", ex.Message);
        Assert.NotNull(ex.InnerException);
        Assert.DoesNotContain("POST application.deploy", handler.Calls);
    }

    [Fact]
    public async Task ReadBackOrderMismatch_FailsTheDeploy()
    {
        var handler = new RecordingHandler
        {
            ApplicationOne = """{"stopGracePeriodSwarm":120000000000,"updateConfigSwarm":{"Parallelism":1,"Order":"start-first"}}""",
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Deploy(new DokployResource("test"), handler));

        Assert.Contains("stop-first", ex.Message);
        Assert.Contains("start-first", ex.Message);
        Assert.Contains("v0.30.3", ex.Message);
        Assert.DoesNotContain("POST application.deploy", handler.Calls);
    }

    [Fact]
    public async Task ReadBackGracePeriodMismatch_FailsTheDeploy()
    {
        var handler = new RecordingHandler
        {
            ApplicationOne = """{"updateConfigSwarm":{"Parallelism":1,"Order":"stop-first"}}""",
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Deploy(new DokployResource("test"), handler));

        Assert.Contains(TwoMinutesNs.ToString(), ex.Message);
        Assert.Contains("(none)", ex.Message);
        Assert.DoesNotContain("POST application.deploy", handler.Calls);
    }

    [Fact]
    public async Task SkippedRedeploy_StillSendsSwarmSettings_AndDoesNotDeploy()
    {
        // A stateful service that is already running must still get stop-first stored, otherwise a
        // later manual redeploy from the Dokploy UI would be start-first.
        var handler = new RecordingHandler
        {
            ApplicationOne = $$$"""{"applicationStatus":"running","dockerImage":"{{{Image}}}","stopGracePeriodSwarm":120000000000,"updateConfigSwarm":{"Parallelism":1,"Order":"stop-first"}}""",
        };
        var resource = new DokployResource("test");
        resource.Annotations.Add(new DokployServiceSkipRedeployAnnotation { ServiceName = "api" });

        var pending = await Deploy(resource, handler);

        Assert.Null(pending);
        Assert.Contains("POST application.update", handler.Calls);
        Assert.DoesNotContain("POST application.deploy", handler.Calls);
    }

    [Fact]
    public async Task SkippedRedeploy_StillFails_WhenSwarmSettingsAreRejected()
    {
        var handler = new RecordingHandler
        {
            ApplicationOne = $$"""{"applicationStatus":"running","dockerImage":"{{Image}}"}""",
            ApplicationUpdateStatus = HttpStatusCode.InternalServerError,
        };
        var resource = new DokployResource("test");
        resource.Annotations.Add(new DokployServiceSkipRedeployAnnotation { ServiceName = "api" });

        await Assert.ThrowsAsync<InvalidOperationException>(() => Deploy(resource, handler));
    }

    [Fact]
    public async Task HealthCheck_IsStillSent_AndStillFailsHard()
    {
        var handler = new RecordingHandler
        {
            ApplicationUpdateStatus = HttpStatusCode.InternalServerError,
        };
        var health = new Dictionary<string, HealthCheckSwarm>
        {
            ["api"] = new() { Test = ["CMD", "true"] },
        };

        // Fails on the health check update itself, with the original HTTP exception.
        var ex = await Assert.ThrowsAnyAsync<Exception>(
            () => Deploy(new DokployResource("test"), handler, health, stopGrace: false, updateOrder: false)
        );

        Assert.IsNotType<InvalidOperationException>(ex);
        Assert.Contains("POST application.update", handler.Calls);
        Assert.DoesNotContain("POST application.deploy", handler.Calls);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static JsonObject SerializeSwarmRequest() =>
        // Round-trip through text: SerializeToNode would carry the client's case-insensitive option
        // into the node, hiding exactly the casing mistakes these tests exist to catch.
        JsonNode.Parse(
            JsonSerializer.Serialize(
                new UpdateApplicationRequest
                {
                    ApplicationId = "app-1",
                    StopGracePeriodSwarm = TwoMinutesNs,
                    UpdateConfigSwarm = new SwarmUpdateConfig { Order = "stop-first" },
                },
                DokployApiClient.JsonSerializerOptions
            )
        )!.AsObject();

    private static ApplicationResponse Read(string json) =>
        JsonSerializer.Deserialize<ApplicationResponse>(json, DokployApiClient.JsonSerializerOptions)!;

    private static JsonObject LoadApplicationUpdateSchema()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CosmicChimps.Aspire.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);

        // The export wraps the OpenAPI document under result.data.json.
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(dir.FullName, "dokploy.openapi.json")))!;
        var doc = root["result"]!["data"]!["json"]!;
        return doc["paths"]!["/application.update"]!["post"]!["requestBody"]!
            ["content"]!["application/json"]!["schema"]!.AsObject();
    }

    /// <summary>Dokploy's nullable fields are wrapped in nested <c>anyOf</c>s; find the object inside.</summary>
    private static JsonObject FindObjectSchema(JsonNode node)
    {
        var obj = node.AsObject();
        if (obj["type"]?.GetValue<string>() == "object" && obj.ContainsKey("properties"))
            return obj;
        if (obj["anyOf"] is JsonArray any)
        {
            foreach (var branch in any)
            {
                var found = branch is null ? null : TryFindObjectSchema(branch);
                if (found is not null)
                    return found;
            }
        }
        throw new InvalidOperationException("No object schema found.");
    }

    private static JsonObject? TryFindObjectSchema(JsonNode node)
    {
        try
        {
            return FindObjectSchema(node);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static Task<PendingDeployment?> Deploy(
        DokployResource resource,
        RecordingHandler handler,
        Dictionary<string, HealthCheckSwarm>? healthChecks = null,
        bool stopGrace = true,
        bool updateOrder = true
    )
    {
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://dokploy.test/") };
        var apiClient = new DokployApiClient(http, NullLogger<DokployApiClient>.Instance);
        var infrastructure = new DokployInfrastructure(
            NullLogger<DokployInfrastructure>.Instance,
            new EmptyServiceProvider()
        );

        return infrastructure.ConfigureAndDeployApplicationAsync(
            new DokployServiceDescriptor { Name = "api", Image = Image },
            "app-1",
            envString: null,
            resource,
            apiClient,
            new Dictionary<string, DokployDomainAnnotation>(),
            healthChecks ?? new Dictionary<string, HealthCheckSwarm>(),
            stopGrace ? new Dictionary<string, long> { ["api"] = TwoMinutesNs } : new Dictionary<string, long>(),
            updateOrder ? new Dictionary<string, string> { ["api"] = "stop-first" } : new Dictionary<string, string>(),
            "run-1",
            TestContext.Current.CancellationToken
        );
    }

    private static string Describe(RecordingHandler handler) =>
        "Calls: " + string.Join(" → ", handler.Calls);

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private sealed record RecordedRequest(string Endpoint, string? Body);

    /// <summary>Answers every Dokploy endpoint with a minimal body; records order and request bodies.</summary>
    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        public List<string> Calls { get; } = [];

        public string ApplicationOne { get; init; } = "{}";

        public HttpStatusCode ApplicationUpdateStatus { get; init; } = HttpStatusCode.OK;

        public string ApplicationUpdateBody { get; init; } = "{}";

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            var endpoint = request.RequestUri!.AbsolutePath.Split('/').Last();
            var requestBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Add($"{request.Method} {endpoint}");
            Requests.Add(new RecordedRequest(endpoint, requestBody));

            var status = HttpStatusCode.OK;
            var body = endpoint switch
            {
                "application.one" => ApplicationOne,
                "deployment.all" or "mounts.listByServiceId" => "[]",
                _ => "{}",
            };
            if (endpoint == "application.update")
            {
                status = ApplicationUpdateStatus;
                body = ApplicationUpdateBody;
            }

            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
        }
    }
}
