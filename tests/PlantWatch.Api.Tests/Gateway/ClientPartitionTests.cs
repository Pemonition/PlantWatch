using System.Net;
using Microsoft.AspNetCore.Http;
using PlantWatch.Gateway.RateLimiting;

namespace PlantWatch.Api.Tests.Gateway;

public sealed class ClientPartitionTests
{
    private const string Header = "X-Client-Id";

    [Fact]
    public void Client_id_header_selects_the_partition()
    {
        DefaultHttpContext context = Request("10.0.0.7", clientId: " dashboard ");

        Assert.Equal("client:dashboard", ClientPartition.ForClient(context, Header));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Missing_client_id_falls_back_to_the_address(string? clientId)
    {
        DefaultHttpContext context = Request("10.0.0.7", clientId);

        Assert.Equal("ip:10.0.0.7", ClientPartition.ForClient(context, Header));
    }

    [Fact]
    public void Oversized_client_id_is_ignored_so_it_cannot_bloat_the_partition_table()
    {
        DefaultHttpContext context = Request("10.0.0.7", new string('x', ClientPartition.MaxClientIdLength + 1));

        Assert.Equal("ip:10.0.0.7", ClientPartition.ForClient(context, Header));
    }

    [Fact]
    public void Address_partition_ignores_the_client_id()
    {
        DefaultHttpContext context = Request("10.0.0.7", "dashboard");

        Assert.Equal("ip:10.0.0.7", ClientPartition.ForAddress(context));
    }

    [Fact]
    public void Missing_address_has_a_stable_partition()
    {
        DefaultHttpContext context = new();

        Assert.Equal("ip:unknown", ClientPartition.ForAddress(context));
    }

    private static DefaultHttpContext Request(string address, string? clientId)
    {
        DefaultHttpContext context = new();
        context.Connection.RemoteIpAddress = IPAddress.Parse(address);
        if (clientId is not null)
        {
            context.Request.Headers[Header] = clientId;
        }

        return context;
    }
}
