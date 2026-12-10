using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;

namespace BusLens.Tests.Unit;

/// <summary>The BusLens.Hosting extension methods: image, tag, port, emulator guard and the connection strings it hands BusLens.</summary>
public class HostingTests
{
    [Fact]
    public void ContainerOverload_Throws_WhenNotEmulator()
    {
        var builder = DistributedApplication.CreateBuilder();
        var sb = builder.AddAzureServiceBus("x");

        var ex = Assert.Throws<InvalidOperationException>(() => builder.AddBusLens("buslens", sb));
        Assert.Contains("RunAsEmulator", ex.Message);
        Assert.Contains("'x'", ex.Message);
    }

    [Fact]
    public void ProjectOverload_Throws_WhenNotEmulator()
    {
        var builder = DistributedApplication.CreateBuilder();
        var sb = builder.AddAzureServiceBus("x");

        var ex = Assert.Throws<InvalidOperationException>(() => builder.AddBusLens<FakeProject>("buslens", sb));
        Assert.Contains("RunAsEmulator", ex.Message);
    }

    [Fact]
    public void ContainerOverload_DefaultsTo_GhcrImage_TaggedWithPackageVersion()
    {
        var (_, buslens) = AddContainer();

        var image = Assert.Single(buslens.Resource.Annotations.OfType<ContainerImageAnnotation>());
        Assert.Equal("ghcr.io", image.Registry);
        Assert.Equal("irobin-dev/buslens", image.Image);
        Assert.Equal(PackageVersion(), image.Tag);
        Assert.Equal("1.0.0", image.Tag);
    }

    [Fact]
    public void ContainerOverload_TagParameter_PinsTheTag()
    {
        var (_, buslens) = AddContainer(b => b.tag = "1.2.3");

        var image = Assert.Single(buslens.Resource.Annotations.OfType<ContainerImageAnnotation>());
        Assert.Equal("ghcr.io", image.Registry);
        Assert.Equal("irobin-dev/buslens", image.Image);
        Assert.Equal("1.2.3", image.Tag);
    }

    [Fact]
    public void ContainerOverload_ImageParameter_IsUsedAsIs_ForLocallyBuiltImages()
    {
        var (_, buslens) = AddContainer(b => (b.image, b.tag) = ("buslens", "dev"));

        var image = Assert.Single(buslens.Resource.Annotations.OfType<ContainerImageAnnotation>());
        Assert.Null(image.Registry);
        Assert.Equal("buslens", image.Image);
        Assert.Equal("dev", image.Tag);
    }

    [Fact]
    public void ContainerOverload_CanBeRepointed_WithAspiresOwnImageMethods()
    {
        var (_, buslens) = AddContainer();
        buslens.WithImageRegistry("mirror.example.com").WithImageTag("latest");

        var image = Assert.Single(buslens.Resource.Annotations.OfType<ContainerImageAnnotation>());
        Assert.Equal("mirror.example.com", image.Registry);
        Assert.Equal("irobin-dev/buslens", image.Image);
        Assert.Equal("latest", image.Tag);
    }

    [Fact]
    public void ContainerOverload_PublishesContainerPort8080_OnHostPort5180()
    {
        var (_, buslens) = AddContainer();

        var http = Assert.Single(buslens.Resource.Annotations.OfType<EndpointAnnotation>());
        Assert.Equal("http", http.Name);
        Assert.Equal("http", http.UriScheme);
        Assert.Equal(BusLensExtensions.DefaultPort, http.Port);
        Assert.Equal(5180, http.Port);
        Assert.Equal(8080, http.TargetPort);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public void ContainerOverload_NullOrZeroPort_PicksARandomPort(int? port)
    {
        var (_, buslens) = AddContainer(b => b.port = port);

        var http = Assert.Single(buslens.Resource.Annotations.OfType<EndpointAnnotation>());
        Assert.Null(http.Port);
        Assert.Equal(8080, http.TargetPort);
    }

    [Fact]
    public void ContainerOverload_WaitsForTheEmulator_AndChecksHealth()
    {
        var (sb, buslens) = AddContainer();

        Assert.Contains(buslens.Resource.Annotations.OfType<WaitAnnotation>(), w => w.Resource == sb.Resource);
        Assert.Contains(buslens.Resource.Annotations.OfType<HealthCheckAnnotation>(), _ => true);
    }

    [Fact]
    public async Task ContainerOverload_ConnectsOverTheContainerNetwork_ToTheEmulatorsContainerPorts()
    {
        var (sb, buslens) = AddContainer();
        AllocateEmulatorEndpoints(sb.Resource);

        var env = await ResolveEnvironmentAsync(buslens.Resource);

        Assert.Equal(EmulatorConnectionString("sb.dev.internal:5672"), env["ConnectionStrings__messaging"]);
        Assert.Equal(EmulatorConnectionString("sb.dev.internal:5300"), env["ConnectionStrings__management"]);
    }

    [Fact]
    public async Task ProjectOverload_ConnectsThroughLocalhost_ToTheEmulatorsHostPorts()
    {
        var builder = DistributedApplication.CreateBuilder();
        var sb = builder.AddAzureServiceBus("sb").RunAsEmulator();
        var buslens = builder.AddBusLens<FakeProject>("buslens", sb);
        AllocateEmulatorEndpoints(sb.Resource);

        var env = await ResolveEnvironmentAsync(buslens.Resource);

        Assert.Equal(EmulatorConnectionString("localhost:61001"), env["ConnectionStrings__messaging"]);
        Assert.Equal(EmulatorConnectionString("localhost:61002"), env["ConnectionStrings__management"]);
    }

    [Fact]
    public void ProjectOverload_UsesTheGivenPort()
    {
        var builder = DistributedApplication.CreateBuilder();
        var sb = builder.AddAzureServiceBus("sb").RunAsEmulator();

        var buslens = builder.AddBusLens<FakeProject>("buslens", sb, port: 5299);

        var http = Assert.Single(buslens.Resource.Annotations.OfType<EndpointAnnotation>(), e => e.Name == "http");
        Assert.Equal(5299, http.Port);
    }

    private static string EmulatorConnectionString(string hostAndPort) =>
        $"Endpoint=sb://{hostAndPort};SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;";

    private sealed class Args
    {
        public int? port = BusLensExtensions.DefaultPort;
        public string? image;
        public string? tag;
    }

    private static (IResourceBuilder<Aspire.Hosting.Azure.AzureServiceBusResource> Sb, IResourceBuilder<ContainerResource> BusLens) AddContainer(
        Action<Args>? configure = null)
    {
        var args = new Args();
        configure?.Invoke(args);
        var builder = DistributedApplication.CreateBuilder();
        var sb = builder.AddAzureServiceBus("sb").RunAsEmulator();
        return (sb, builder.AddBusLens("buslens", sb, args.port, args.image, args.tag));
    }

    /// <summary>What DCP does at run time (seen with Aspire 17 on Docker): the emulator's host-mapped ports on localhost, and on the
    /// container network its alias (sb.dev.internal) with its container ports.</summary>
    private static void AllocateEmulatorEndpoints(IResourceWithEndpoints emulator)
    {
        foreach (var (name, hostPort, containerPort) in new[] { ("emulator", 61001, 5672), ("emulatorhealth", 61002, 5300) })
        {
            var endpoint = emulator.Annotations.OfType<EndpointAnnotation>().Single(e => e.Name == name);
            Assert.Equal(containerPort, endpoint.TargetPort);
            endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(
                KnownNetworkIdentifiers.LocalhostNetwork,
                new AllocatedEndpoint(endpoint, "localhost", hostPort, EndpointBindingMode.SingleAddress,
                    targetPortExpression: null, KnownNetworkIdentifiers.LocalhostNetwork));
            endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(
                KnownNetworkIdentifiers.DefaultAspireContainerNetwork,
                new AllocatedEndpoint(endpoint, $"{emulator.Name}.dev.internal", containerPort, EndpointBindingMode.SingleAddress,
                    targetPortExpression: null, KnownNetworkIdentifiers.DefaultAspireContainerNetwork));
        }
    }

    private static async Task<Dictionary<string, string?>> ResolveEnvironmentAsync(IResourceWithEnvironment resource)
    {
        var execution = new DistributedApplicationExecutionContext(DistributedApplicationOperation.Run);
        var context = new EnvironmentCallbackContext(execution, resource);
        foreach (var callback in resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
            await callback.Callback(context);

        var values = new Dictionary<string, string?>();
        // Only BusLens's own variables: a project's other variables wait for its own endpoints, which nothing allocates here.
        foreach (var (key, value) in context.EnvironmentVariables.Where(e => e.Key.StartsWith("ConnectionStrings__", StringComparison.Ordinal)))
            values[key] = value switch
            {
                string s => s,
                IValueProvider provider => await provider.GetValueAsync(
                    new ValueProviderContext { ExecutionContext = execution, Caller = resource },
                    TestContext.Current.CancellationToken),
                _ => value?.ToString(),
            };
        return values;
    }

    private static string PackageVersion()
    {
        var version = typeof(BusLensExtensions).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;
        return version.Split('+')[0];
    }

    private sealed class FakeProject : IProjectMetadata
    {
        public string ProjectPath => Path.Combine(AppContext.BaseDirectory, "BusLens.csproj");
    }
}
