using Microsoft.Extensions.DependencyInjection;
using Soenneker.Segment.HttpClients.Registrars;
using Soenneker.Segment.HttpClients.Abstract;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Soenneker.Utils.HttpClientCache;

namespace Soenneker.Segment.HttpClients.Tests;

public sealed class ClientConfigurationTests
{
    [Test]
    public async Task DisposingAScopePreservesTheSharedClient(CancellationToken cancellationToken)
    {
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        config["Segment:ApiToken"] = "sample";

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(config);
        services.AddSegmentOpenApiHttpClientAsScoped();
        await using var provider = services.BuildServiceProvider();
        await using var remaining = provider.CreateAsyncScope();
        var owner = remaining.ServiceProvider.GetRequiredService<ISegmentOpenApiHttpClient>();
        var client = await owner.Get(cancellationToken);
        using (var scope = provider.CreateScope())
        {
            var other = scope.ServiceProvider.GetRequiredService<ISegmentOpenApiHttpClient>();
            if (!ReferenceEquals(client, await other.Get(cancellationToken)))
                throw new InvalidOperationException("Expected a shared client across scopes.");
        }

        if (!ReferenceEquals(client, await owner.Get(cancellationToken)))
            throw new InvalidOperationException("Scope disposal evicted the shared client.");
        client.CancelPendingRequests();
    }

    [Test]
    public async Task CachedClientAndNewProviderUseIndependentSettings(CancellationToken cancellationToken)
    {
        using var cache = new HttpClientCache();
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        config["Segment:ApiToken"] = "sample";

        await using var first = new SegmentOpenApiHttpClient(cache, config);
        var original = await first.Get(cancellationToken);
        if (original.BaseAddress != new Uri("https://api.segmentapis.com"))
            throw new InvalidOperationException("Unexpected initial endpoint.");
        if (original.DefaultRequestHeaders.GetValues("Authorization").Single() != "Bearer sample")
            throw new InvalidOperationException("Unexpected default header.");

        config["Segment:ClientBaseUrl"] = "https://override.invalid/api/";
        config["Segment:AuthHeaderName"] = "X-Example";
        config["Segment:AuthHeaderValueTemplate"] = "key-{token}-{token}";
        if (!ReferenceEquals(original, await first.Get(cancellationToken)))
            throw new InvalidOperationException("The cached client changed.");

        using var secondCache = new HttpClientCache();
        await using var second = new SegmentOpenApiHttpClient(secondCache, config);
        var client = await second.Get(cancellationToken);
        if (ReferenceEquals(original, client) || client.BaseAddress != new Uri("https://override.invalid/api/"))
            throw new InvalidOperationException("New provider did not use the configured endpoint.");
        if (client.DefaultRequestHeaders.GetValues("X-Example").Single() != "key-sample-sample")
            throw new InvalidOperationException("Custom token substitution failed.");
    }
}
