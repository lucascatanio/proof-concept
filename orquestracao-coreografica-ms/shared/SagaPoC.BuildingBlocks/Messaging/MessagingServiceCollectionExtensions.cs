using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace SagaPoC.BuildingBlocks.Messaging;

public static class MessagingServiceCollectionExtensions
{
    public static IServiceCollection AddRabbitMq(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RabbitMqOptions>(configuration.GetSection("RabbitMq"));
        services.TryAddSingleton<RabbitMqConnection>();
        services.TryAddSingleton<RabbitMqPublisher>();
        services.TryAddSingleton<IMessagePublisher>(sp => sp.GetRequiredService<RabbitMqPublisher>());
        return services;
    }

    public static IServiceCollection AddRabbitConsumer(this IServiceCollection services, string queue, Action<ConsumerDefinition> configure)
    {
        var definition = new ConsumerDefinition { Queue = queue };
        configure(definition);
        foreach (var handlerType in definition.HandlerTypes.Distinct())
            services.TryAddScoped(handlerType);
        services.AddSingleton<IHostedService>(sp => ActivatorUtilities.CreateInstance<RabbitMqConsumerService>(sp, definition));
        return services;
    }
}
