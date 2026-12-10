using System.Reflection;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;

namespace Aspire.Hosting;

/// <summary>Adds BusLens, a local-only browser for the Azure Service Bus emulator, to an Aspire app.</summary>
public static class BusLensExtensions
{
    /// <summary>The host port BusLens opens on unless another is given: <c>http://localhost:5180</c>.</summary>
    public const int DefaultPort = 5180;

    /// <summary>The registry the BusLens image is published to.</summary>
    public const string DefaultRegistry = "ghcr.io";

    /// <summary>The BusLens image, without registry or tag.</summary>
    public const string DefaultImage = "irobin-dev/buslens";

    /// <summary>The port BusLens listens on inside its container (the .NET image default).</summary>
    public const int ContainerPort = 8080;

    /// <summary>Runs BusLens from a project in your solution (for working on BusLens itself).</summary>
    /// <param name="builder">The application builder.</param>
    /// <param name="name">The resource name, e.g. <c>"buslens"</c>.</param>
    /// <param name="serviceBus">The Service Bus resource. It must run as the emulator (<c>RunAsEmulator()</c>).</param>
    /// <param name="port">Fixed host port, so bookmarks keep working. Null or 0 picks a random port.</param>
    /// <exception cref="InvalidOperationException">The Service Bus resource does not run as the emulator.</exception>
    public static IResourceBuilder<ProjectResource> AddBusLens<TProject>(
        this IDistributedApplicationBuilder builder,
        string name,
        IResourceBuilder<AzureServiceBusResource> serviceBus,
        int? port = DefaultPort)
        where TProject : IProjectMetadata, new()
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(serviceBus);
        EnsureEmulator(serviceBus);
        // Aspire binds a project's endpoint to localhost only, so it is never reachable from other machines.
        // AddProject<T> is marked obsolete in Aspire 17 in favour of AddDotnetProject (a separate package); it still
        // works, and keeping it means this integration needs nothing beyond Aspire.Hosting.Azure.ServiceBus.
#pragma warning disable CS0618
        var explorer = builder.AddProject<TProject>(name, launchProfileName: null)
            .WithHttpEndpoint(port: NormalizePort(port), name: "http");
#pragma warning restore CS0618
        return Configure(explorer, serviceBus);
    }

    /// <summary>
    /// Runs BusLens from its container image, <c>ghcr.io/irobin-dev/buslens</c>, tagged with this package's version.
    /// </summary>
    /// <remarks>
    /// The result is a normal container resource, so the image can be pinned or mirrored with Aspire's own methods:
    /// <c>.WithImageTag("1.0.0")</c>, <c>.WithImageRegistry("mirror.example.com")</c>, or <c>.WithImage("buslens", "dev")</c>
    /// for a locally built image. The container reaches the emulator over Aspire's container network (Docker or Podman).
    /// </remarks>
    /// <param name="builder">The application builder.</param>
    /// <param name="name">The resource name, e.g. <c>"buslens"</c>.</param>
    /// <param name="serviceBus">The Service Bus resource. It must run as the emulator (<c>RunAsEmulator()</c>).</param>
    /// <param name="port">Fixed host port, so bookmarks keep working. Null or 0 picks a random port.</param>
    /// <param name="image">The image to run. Defaults to <see cref="DefaultRegistry"/>/<see cref="DefaultImage"/>.
    /// A value given here is used as-is (include its registry, if any).</param>
    /// <param name="tag">The image tag. Defaults to this package's version, so the image always matches the integration.</param>
    /// <exception cref="InvalidOperationException">The Service Bus resource does not run as the emulator.</exception>
    public static IResourceBuilder<ContainerResource> AddBusLens(
        this IDistributedApplicationBuilder builder,
        string name,
        IResourceBuilder<AzureServiceBusResource> serviceBus,
        int? port = DefaultPort,
        string? image = null,
        string? tag = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(serviceBus);
        EnsureEmulator(serviceBus);

        var explorer = builder.AddContainer(name, image ?? DefaultImage, tag ?? PackageVersion());
        if (image is null)
            explorer.WithImageRegistry(DefaultRegistry);

        // Aspire publishes this on the host's loopback; inside the container Kestrel listens on 0.0.0.0:8080.
        explorer.WithHttpEndpoint(port: NormalizePort(port), targetPort: ContainerPort, name: "http");
        return Configure(explorer, serviceBus);
    }

    private static IResourceBuilder<T> Configure<T>(IResourceBuilder<T> explorer, IResourceBuilder<AzureServiceBusResource> serviceBus)
        where T : IResourceWithEnvironment, IResourceWithEndpoints, IResourceWithWaitSupport
    {
        // No network is pinned on these references: Aspire resolves them for the resource that reads them. A project
        // (on the host) gets localhost and the emulator's mapped port; a container gets the emulator's alias on the
        // Aspire container network and its container port (5672 / 5300). That works the same on Docker and Podman.
        var messaging = new EndpointReference(serviceBus.Resource, "emulator");
        var management = new EndpointReference(serviceBus.Resource, "emulatorhealth");

        return explorer
            .WithEnvironment("ConnectionStrings__messaging", EmulatorConnectionString(messaging))
            .WithEnvironment("ConnectionStrings__management", EmulatorConnectionString(management))
            .WaitFor(serviceBus)
            .WithHttpHealthCheck("/health")
            .WithUrlForEndpoint("http", u => u.DisplayText = "BusLens");
    }

    private static ReferenceExpression EmulatorConnectionString(EndpointReference endpoint) => ReferenceExpression.Create(
        $"Endpoint=sb://{endpoint.Property(EndpointProperty.Host)}:{endpoint.Property(EndpointProperty.Port)};SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;");

    private static void EnsureEmulator(IResourceBuilder<AzureServiceBusResource> serviceBus)
    {
        if (!serviceBus.Resource.IsEmulator)
            throw new InvalidOperationException(
                $"BusLens only works with the local Service Bus emulator. Call RunAsEmulator() on '{serviceBus.Resource.Name}' " +
                $"before AddBusLens(...), e.g. builder.AddAzureServiceBus(\"{serviceBus.Resource.Name}\").RunAsEmulator().");
    }

    private static int? NormalizePort(int? port) => port is null or 0 ? null : port;

    /// <summary>This package's version without build metadata (1.0.0+abc123 becomes 1.0.0).</summary>
    private static string PackageVersion()
    {
        var version = typeof(BusLensExtensions).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "latest";
        var plus = version.IndexOf('+');
        return plus >= 0 ? version[..plus] : version;
    }
}
