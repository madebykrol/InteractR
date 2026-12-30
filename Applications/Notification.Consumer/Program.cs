using InteractR;
using InteractR.Notifications;
using InteractR.Notifications.RabbitMQ;
using InteractR.Resolver;
using Microsoft.Extensions.Logging;

namespace Notification.Consumer;

internal sealed class Program
{
    static async Task Main()
    {
        using var loggerFactory = LoggerFactory.Create(builder => builder.AddSimpleConsole());

        var resolver = new SelfContainedResolver();
        resolver.Register(new OrderPlacedHandler(loggerFactory.CreateLogger<OrderPlacedHandler>()));

        await using var inlet = new RabbitMqNotificationInlet(
            new RabbitMqNotificationOptions
            {
                HostName = Environment.GetEnvironmentVariable("RABBITMQ_HOST") ?? "localhost",
                UserName = Environment.GetEnvironmentVariable("RABBITMQ_USER") ?? "backend",
                Password = Environment.GetEnvironmentVariable("RABBITMQ_PASS") ?? "backend",
                ClientName = "notification-consumer",
                Durable = true
            },
            loggerFactory.CreateLogger<RabbitMqNotificationInlet>());

        resolver.Register(inlet);

        var registry = new NotificationSubscriptionRegistry();
        registry.RegisterSubscription<OrderPlacedNotification, OrderPlacedHandler>();

        var hub = new Hub(
            resolver,
            registry,
            new NotificationMetaDataMap(),
            new HubOptions(),
            new SystemTextJsonNotificationSerializer(),
            loggerFactory.CreateLogger<Hub>());



        await hub.OpenInlets();

        Console.WriteLine("Subscribed to OrderPlaced. Press Ctrl+C to exit.");


        // we need to start receiving notifications from the inlet.
        // this needs to run continuously to process incoming notifications.
        // we can start a background task to continuously dispatch pending notifications.
        _ = Task.Run(async () =>
        {
            while (true)
            {
                await hub.DispatchPendingNotifications();
                await Task.Delay(100); // small delay to prevent tight loop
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
}

internal sealed class OrderPlacedNotification
{
    public required string OrderId { get; init; }
    public required DateTime PlacedAtUtc { get; init; }
}

internal sealed class OrderPlacedHandler : INotificationHandler<OrderPlacedNotification>
{
    private readonly ILogger<OrderPlacedHandler> _logger;

    public OrderPlacedHandler(ILogger<OrderPlacedHandler> logger)
    {
        _logger = logger;
    }

    public Task<ENotificationResponse> Handle(OrderPlacedNotification notification, CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Received OrderPlaced notification. OrderId={OrderId}, PlacedAtUtc={PlacedAtUtc}",
            notification.OrderId,
            notification.PlacedAtUtc);

        Console.WriteLine($"Received OrderPlaced notification. OrderId={notification.OrderId}, PlacedAtUtc={notification.PlacedAtUtc}");

        return Task.FromResult(ENotificationResponse.Completed);
    }
}
