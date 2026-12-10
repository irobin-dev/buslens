using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Aspire.Hosting.Testing;

namespace BusLens.Tests.Unit;

/// <summary>The test app host's model, checked without starting anything.</summary>
public class TestHostTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TestHost_DeclaresAGenericOrderTopology_OnTheEmulator()
    {
        await using var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.BusLens_TestHost>(Ct);
        var resources = builder.Resources;

        Assert.True(Assert.Single(resources.OfType<AzureServiceBusResource>()).IsEmulator);
        Assert.Equal(["orders", "orders_error", "orders_skipped"],
            resources.OfType<AzureServiceBusQueueResource>().Select(q => q.QueueName).Order());
        Assert.Equal(["order-accepted", "order-faulted"],
            resources.OfType<AzureServiceBusTopicResource>().Select(t => t.TopicName).Order());
        Assert.Equal(["alerting-sub", "audit-sub", "notification-sub"],
            resources.OfType<AzureServiceBusSubscriptionResource>().Select(s => s.SubscriptionName).Order());
        Assert.Contains(resources, r => r.Name == "sb-admin");
    }

    [Fact]
    public async Task TestHost_RunsOnlyTheEmulatorAndBusLens()
    {
        await using var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.BusLens_TestHost>(Ct);

        // No sample app (MassTransit or otherwise): tests seed messages themselves.
        Assert.Equal(["buslens"], builder.Resources.OfType<ProjectResource>().Select(p => p.Name));
    }

    [Theory]
    [InlineData(null, 5180)]
    [InlineData("6123", 6123)]
    [InlineData("0", null)]
    public async Task TestHost_BusLensPort_ComesFromConfiguration(string? configured, int? expected)
    {
        string[] args = configured is null ? [] : [$"BusLens:Port={configured}"];
        await using var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.BusLens_TestHost>(args, Ct);

        var buslens = builder.Resources.Single(r => r.Name == "buslens");
        var http = buslens.Annotations.OfType<EndpointAnnotation>().Single(e => e.Name == "http");
        Assert.Equal(expected, http.Port);
    }
}
