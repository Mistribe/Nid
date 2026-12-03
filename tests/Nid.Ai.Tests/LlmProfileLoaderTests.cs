using Microsoft.Extensions.DependencyInjection;
using Nid.Ai.Application;
using Nid.Ai.Infrastructure.Cloud;

namespace Nid.Ai.Tests;

/// <summary>The container builds the loader, as in the host: it must hold the shipped profiles there too, not only when a test
/// calls its constructor.</summary>
public sealed class LlmProfileLoaderTests
{
    [Fact]
    public void The_container_gives_the_shipped_profiles()
    {
        using var services = new ServiceCollection().AddLogging().AddSingleton<ILlmProfiles, LlmProfileLoader>().BuildServiceProvider();

        Assert.Contains(services.GetRequiredService<ILlmProfiles>().All, p => p.Id == "anthropic-claude");
    }
}
