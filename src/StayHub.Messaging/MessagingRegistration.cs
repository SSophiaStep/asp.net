using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace StayHub.Messaging;

public static class MessagingRegistration
{
    /// <summary>Ім'я ресурсу RabbitMQ в AppHost = ім'я рядка підключення.</summary>
    public const string ConnectionName = "messaging";

    public static bool IsBrokerConfigured(this IHostApplicationBuilder builder)
        => !string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString(ConnectionName));

    /// <summary>
    /// IConnection (singleton) через Aspire.RabbitMQ.Client (RabbitMQ.Client 7.x) з health check + IEventPublisher.
    /// Вбудоване трасування клієнта вимкнено: контекст передається вручну (TracePropagation), щоб було видно механізм.
    /// Без рядка підключення (тести, запуск без Aspire) — LoggingOnlyEventPublisher.
    /// </summary>
    public static IHostApplicationBuilder AddEventBus(this IHostApplicationBuilder builder)
    {
        builder.Services.AddHttpContextAccessor();
        if (builder.IsBrokerConfigured())
        {
            builder.AddRabbitMQClient(ConnectionName, settings => settings.DisableTracing = true);
            builder.Services.AddSingleton<IEventPublisher, RabbitMqEventPublisher>();
        }
        else
        {
            builder.Services.AddSingleton<IEventPublisher, LoggingOnlyEventPublisher>();
        }
        return builder;
    }

    /// <summary>Consumer черги (hosted service) з маршрутами подій; обробники реєструються в scope повідомлення.</summary>
    public static IHostApplicationBuilder AddEventConsumer(this IHostApplicationBuilder builder, QueueDefinition queue,
        Action<EventConsumerOptions> routes)
    {
        if (!builder.IsBrokerConfigured()) return builder;
        var options = new EventConsumerOptions { Queue = queue };
        routes(options);
        builder.Services.AddHostedService(sp => ActivatorUtilities.CreateInstance<EventConsumer>(sp, options));
        return builder;
    }
}
