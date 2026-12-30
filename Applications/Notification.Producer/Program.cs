using InteractR;
using InteractR.Notifications;
using InteractR.Notifications.RabbitMQ;
using InteractR.Resolver;
using Microsoft.Extensions.Logging;

namespace Notification.Producer;

internal sealed class Program
{
    static async Task Main(string[] args)
    {
        using var loggerFactory = LoggerFactory.Create(builder => builder.AddSimpleConsole());

        var resolver = new SelfContainedResolver();

        await using var outlet = new RabbitMqNotificationOutlet(
            new RabbitMqNotificationOptions
            {
                HostName = Environment.GetEnvironmentVariable("RABBITMQ_HOST") ?? "localhost",
                UserName = Environment.GetEnvironmentVariable("RABBITMQ_USER") ?? "backend",
                Password = Environment.GetEnvironmentVariable("RABBITMQ_PASS") ?? "backend",
                ClientName = "notification-producer",
                Durable = true
            },
            loggerFactory.CreateLogger<RabbitMqNotificationOutlet>());

        resolver.Register((INotificationOutlet)outlet);

        var hub = new Hub(
            resolver,
            resolver.NotificationTypeRegistry,
            new NotificationMetaDataMap(),
            new HubOptions(),
            new SystemTextJsonNotificationSerializer(),
            loggerFactory.CreateLogger<Hub>());

        await hub.OpenOutlets();

        _ = Task.Run(async () =>
        {
            while (true)
            {
                await Publish(hub, args);
                await Task.Delay(1000); // Add a delay to prevent tight loop
            }
        });

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            completion.TrySetResult();
        };

        await completion.Task;
    }

    private static async Task Publish(Hub hub, string[] args)
    {
        var orderId = args.Length > 0 ? args[0] : Guid.NewGuid().ToString("N");
        var notification = new OrderPlacedNotification
        {
            OrderId = orderId,
            PlacedAtUtc = DateTime.UtcNow
        };

        await hub.Publish(notification);

        Console.WriteLine($"Published OrderPlaced notification for OrderId={orderId}");
    }
}

internal sealed class OrderPlacedNotification
{
    public required string OrderId { get; init; }
    public required DateTime PlacedAtUtc { get; init; }
}
