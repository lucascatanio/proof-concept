using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace SagaPoC.BuildingBlocks.Outbox;

public static class OutboxServiceCollectionExtensions
{
    public static IServiceCollection AddOutboxPublisher<TDbContext>(this IServiceCollection services)
        where TDbContext : DbContext, IHasOutbox
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<OutboxProcessor<TDbContext>>();
        services.AddHostedService<OutboxPublisherService<TDbContext>>();
        return services;
    }
}
