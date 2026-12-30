# InteractR.Notifications.RabbitMQ

RabbitMQ transport for `InteractR` notifications.

The RabbitMQ inlet and outlet are transport adapters registered with the hub at
application startup. Application code uses `INotificationHub` to register
handlers, open the adapters, and publish notifications; it does not call the
adapters directly.

## Routing model

The transport follows InteractR's `NotificationAddress` model:
- `Subject` -> RabbitMQ exchange
- `Topic` -> RabbitMQ routing key

The hub resolves an address from the notification type. By default, the first
word is the subject and the remaining words form the topic; a trailing `Event`
or `Notification` is omitted. Subjects are lowercase and topics use lowercase
dotted words. A `NotificationRoute` attribute can specify both explicitly.

The outlet publishes using that address:
- exchange = `Subject`
- routing key = `Topic`

Examples:
- `OrderCreatedEvent` -> `Subject = "order"`, `Topic = "created"`
  - exchange: `order`
  - routing key: `created`
- `UserPasswordResetNotification` -> `Subject = "user"`, `Topic = "password.reset"`
  - exchange: `user`
  - routing key: `password.reset`
- `[NotificationRoute("Identity", "UserRegistered")]`
  - exchange: `identity`
  - routing key: `user.registered`

## Inlet subscription model

The inlet is convention-driven.

It does **not** take explicit RabbitMQ subscription configuration per message type.
Instead, it reads notification subscriptions from `INotificationTypeRegistry`
and creates a queue and binding for each subscribed notification type. Register
handlers through `INotificationHub` before opening the inlets; registering a
notification type or a handler instance with the resolver alone does not create
a subscription.

For each registered notification type, the inlet:
1. resolves its `NotificationAddress`
2. creates a queue name from `ClientName + Subject + Topic`
3. declares the exchange named by `Subject`
4. binds the queue using the routing key derived from `Topic`

The subject is normalized to lowercase dotted segments and the topic uses its
dotted routing key. `ClientName` is used as configured.

Example:
- `ClientName = "billing-service"`
- notification address: `Subject = "order"`, `Topic = "created"`
- queue name: `billing-service.order.created`
- exchange: `order`
- routing key: `created`

## Options

`RabbitMqNotificationOptions` controls the broker connection and queue behavior:

- `HostName`
- `Port`
- `UserName`
- `Password`
- `VirtualHost`
- `ClientName`
- `ExchangeType`
- `Durable`
- `Exclusive`
- `AutoDelete`
- `AutoAck`
- `RequeueOnError`
- `PrefetchCount`

Example:

```csharp
var options = new RabbitMqNotificationOptions
{
    HostName = "localhost",
    Port = 5672,
    UserName = "guest",
    Password = "guest",
    ClientName = "billing-service",
    Durable = true,
    AutoDelete = false,
    PrefetchCount = 10
};
```

## Using with `INotificationHub`

Register the adapters with the resolver during composition. The hub opens them
and routes inbound messages to registered handlers. This example configures
both directions; a service may register only the adapters it needs.

```csharp
using InteractR;
using InteractR.Notifications;
using InteractR.Notifications.RabbitMQ;
using InteractR.Resolver;
using Microsoft.Extensions.Logging.Abstractions;

var resolver = new SelfContainedResolver();
resolver.Register<OrderCreatedEvent>(new OrderCreatedHandler());

await using var outlet = new RabbitMqNotificationOutlet(
    options,
    NullLogger<RabbitMqNotificationOutlet>.Instance);
await using var inlet = new RabbitMqNotificationInlet(
    options,
    NullLogger<RabbitMqNotificationInlet>.Instance,
    resolver.NotificationTypeRegistry);

resolver.Register((INotificationOutlet)outlet);
resolver.Register((INotificationInlet)inlet);

INotificationHub hub = new Hub(
    resolver,
    resolver.NotificationTypeRegistry,
    new HubOptions(),
    NullLogger<Hub>.Instance);

hub.RegisterHandler<OrderCreatedEvent, OrderCreatedHandler>();
await hub.OpenInlets();
await hub.OpenOutlets();
```

Keep the adapters alive for the lifetime of the application and dispose them
when it shuts down. Consumers should remain running after opening inlets.

Publish a notification through the hub:

```csharp
await hub.Publish(new OrderCreatedEvent { OrderId = "123" });
```

The hub invokes matching in-process handlers and sends the notification to
registered outlets. Broker deliveries are routed back through the hub to
matching handlers. A service that both publishes and subscribes can therefore
handle its own notification more than once; handlers should account for
duplicate deliveries.

An example notification and handler:

```csharp
public sealed class OrderCreatedEvent
{
    public string OrderId { get; set; } = "";
}

public sealed class OrderCreatedHandler : INotificationHandler<OrderCreatedEvent>
{
    public Task<ENotificationResponse> Handle(
        OrderCreatedEvent notification,
        CancellationToken cancellationToken)
    {
        Console.WriteLine($"Order created: {notification.OrderId}");
        return Task.FromResult(ENotificationResponse.Completed);
    }
}
```

## Acknowledgment behavior

The inlet maps `EInletResponse` to broker acknowledgments:
- `EInletResponse.Ack` -> `BasicAck`
- `EInletResponse.Nack` -> `BasicNack`

If `AutoAck` is enabled, RabbitMQ acknowledgments are handled automatically by the broker client.
If `RequeueOnError` is enabled, `Nack` responses and processing failures are requeued.

## Notes

- The transport is built around InteractR address conventions, not explicit per-type broker configuration.
- The inlet reconstructs `NotificationEnvelope.Subject` and `NotificationEnvelope.Topic` from RabbitMQ exchange and routing key data.
- For tests or lightweight setups, `Microsoft.Extensions.Logging.Abstractions` with `NullLogger<T>.Instance` works well.
