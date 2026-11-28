using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;
using CosmicChimps.Aspire.Hosting.Dokploy;
using Xunit;

namespace CosmicChimps.Aspire.Hosting.Dokploy.Tests;

/// <summary>
/// Aspire 17 deprecates <c>AddProject&lt;T&gt;</c> in favour of <c>AddDotnetProject</c> (a
/// <see cref="DotnetProjectResource"/>). This package never inspects resource types — it reads the
/// docker-compose.yaml the Docker compose environment generates — so what matters is that the
/// compose environment still emits a deployable service for the new resource type, and that the
/// parser turns it into a service descriptor. These tests run the real publish pipeline to prove it.
/// </summary>
public class DotnetProjectPublishTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dokploy-dotnet-" + Guid.NewGuid().ToString("N"));

    public DotnetProjectPublishTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private string WriteProject(string name)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        var csproj = Path.Combine(dir, name + ".csproj");
        File.WriteAllText(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        return csproj;
    }

    private async Task<string> PublishComposeAsync(Action<IDistributedApplicationBuilder> configure)
    {
        var output = Path.Combine(_root, "out");
        var builder = DistributedApplication.CreateBuilder(["--operation", "publish", "--output-path", output]);
        configure(builder);

        using var app = builder.Build();
        await app.RunAsync();

        return await File.ReadAllTextAsync(Path.Combine(output, "docker-compose.yaml"));
    }

    [Fact]
    public async Task AProjectAddedWithAddDotnetProject_BecomesAComposeService_AndADokployServiceDescriptor()
    {
        var apiCsproj = WriteProject("Api");

        var compose = await PublishComposeAsync(builder =>
        {
            builder.PublishToDokploy("demo", s =>
            {
                s.DokployUrl = "https://paas.example.com";
                s.ApiToken = "token-value";
            });

            var apiProject = builder.AddDotnetProject("api", apiCsproj).WithHttpEndpoint(targetPort: 8080);
            Assert.IsType<DotnetProjectResource>(apiProject.Resource);

            builder.AddContainer("web", "ghcr.io/acme/web")
                .WithExternalHttpEndpoints()
                .WithEnvironment("API_URL", apiProject.GetEndpoint("http"))
                .WaitFor(apiProject);
        });

        // A project's image is a compose placeholder (${API_IMAGE}) until the push step writes it to
        // .env, exactly as it is for AddProject — the parser resolves it from the env map.
        var env = new Dictionary<string, string>
        {
            ["API_IMAGE"] = "ghcr.io/acme/api:tag",
            ["API_PORT"] = "8080",
        };

        var services = DokployComposeParser.Parse(compose, env);

        var api = Assert.Single(services, s => s.Name == "api");
        var web = Assert.Single(services, s => s.Name == "web");

        Assert.Equal("ghcr.io/acme/api:tag", api.Image);
        Assert.Equal("ghcr.io/acme/web:latest", web.Image);

        // Application images, not native databases and not Aspire infrastructure.
        Assert.False(api.IsNativeService);
        Assert.False(web.IsNativeService);
        Assert.False(DokployInfrastructure.IsAspireInternalService(api));
        Assert.False(DokployInfrastructure.IsAspireInternalService(web));

        // Service-to-service references to the project survive into the consumer's environment.
        Assert.Contains("API_URL=http://api:8080", web.EnvString);
    }
}
