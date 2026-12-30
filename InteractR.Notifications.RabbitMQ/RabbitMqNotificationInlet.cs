using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;
using InteractR.Notifications;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace InteractR.Notifications.RabbitMQ;

public sealed class RabbitMqNotificationInlet : INotificationInlet, IAsyncDisposable
{
    private readonly RabbitMqNotificationOptions _configuration;
    private readonly ILogger<RabbitMqNotificationInlet> _logger;
    private readonly List<string> _consumerTags = new();
    private IConnection? _connection;
    private IChannel? _channel;
    /// <summary>
    /// Indicates whether the inlet is currently open.
    /// </summary>
    private bool _isOpen;

    /// <summary>
    /// Indicates whether the inlet is in the process of closing.
    /// </summary>
    private bool _isClosing;

    /// <summary>
    /// Current number of active callbacks.
    /// </summary>
    private int _currentCallbackCount = 0;

    /// <summary>
    /// Lock object used to synchronize access to the callback count and closing state.
    /// </summary>
    private object _callbackLock = new();
    /// <summary>
    /// Task completion source used to signal when all callbacks have been drained.
    /// </summary>
    private TaskCompletionSource<bool>? _callbacksDrained;
    /// <summary>
    /// Semaphore used to synchronize disposing command execution.
    /// </summary>
    private readonly SemaphoreSlim _disposingSemaphore = new(1, 1);
    /// <summary>
    /// Semaphore used to synchronize channel command execution.
    /// </summary>
    private readonly SemaphoreSlim _channelCommandSemaphore = new(1, 1);
    private bool _isDisposed;

    public RabbitMqNotificationInlet(
        RabbitMqNotificationOptions configuration,
        ILogger<RabbitMqNotificationInlet> logger)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    private bool CanOpen()
    {
        if (_isDisposed)
        {
            _logger.LogWarning("RabbitMQ inlet is disposed");
            throw new ObjectDisposedException(nameof(RabbitMqNotificationInlet));
        }

        if (_isOpen)
        {
            _logger.LogWarning("RabbitMQ inlet is already open");
            return false;
        }

        if (_isClosing)
        {
            _logger.LogWarning("RabbitMQ inlet is closing");
            return false;
        }
        return true;
    }

    public async Task Open(
        IReadOnlyList<NotificationAddress> addresses,
        Func<NotificationEnvelope, Task<EInletResponse>> envelopeCallback,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        ArgumentNullException.ThrowIfNull(envelopeCallback);

        if (!CanOpen())
        {
            return;
        }

        if (addresses.Count == 0)
        {
            _logger.LogWarning("No notification subscription types were registered, RabbitMQ inlet will not be opened");
            return;
        }

        var factory = CreateConnectionFactory();
        _connection = await factory.CreateConnectionAsync(cancellationToken);
        _channel = await _connection.CreateChannelAsync(cancellationToken: cancellationToken);

        await _channel.BasicQosAsync(
            prefetchSize: 0,
            prefetchCount: _configuration.PrefetchCount,
            global: false,
            cancellationToken: cancellationToken);

        var subscriptions = await SetupTopologyForNotificationType(addresses, _channel, cancellationToken);

        // Register consumers for each subscription
        await OpenSubscriptions(subscriptions, envelopeCallback, cancellationToken);

        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.Register(() => _ = DisposeAsync().AsTask());
        }

        _isOpen = true;
    }

    /// <summary>
    /// Sets up the RabbitMQ topology (queues, exchanges, and bindings) for the specified notification types.
    /// </summary>
    /// <param name="addresses"></param>
    /// <param name="channel"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    private async Task<IList<(string QueueName, string ExchangeName, string RoutingKey)>> SetupTopologyForNotificationType(
        IReadOnlyList<NotificationAddress> addresses,
        IChannel channel,
        CancellationToken cancellationToken = default)
    {
        var subscriptions = new List<(string QueueName, string ExchangeName, string RoutingKey)>();

        // Setup topology for each subscribed notification type
        foreach (var address in addresses)
        {
            var queueName = CreateQueueName(address);
            var exchangeName = address.Subject;
            var routingKey = CreateRouteKeyFromTopic(address.Topic);

            await channel.QueueDeclareAsync(
                queue: queueName,
                durable: _configuration.Durable,
                exclusive: _configuration.Exclusive,
                autoDelete: _configuration.AutoDelete,
                arguments: null,
                cancellationToken: cancellationToken);

            await channel.ExchangeDeclareAsync(
                exchange: exchangeName,
                type: _configuration.ExchangeType,
                durable: _configuration.Durable,
                autoDelete: _configuration.AutoDelete,
                arguments: null,
                cancellationToken: cancellationToken);

            await channel.QueueBindAsync(
                queue: queueName,
                exchange: exchangeName,
                routingKey: routingKey,
                arguments: null,
                cancellationToken: cancellationToken);

            subscriptions.Add((queueName, exchangeName, routingKey));
        }
        return subscriptions;
    }

    /// <summary>
    /// Opens the specified RabbitMQ subscriptions and registers consumers to handle incoming messages.
    /// </summary>
    /// <param name="subscriptions">The list of RabbitMQ subscriptions to open.</param>
    /// <param name="envelopeCallback">The callback to invoke when a message is received.</param>
    /// <param name="cancellationToken">The cancellation token to observe.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    private async Task OpenSubscriptions(IList<(string QueueName, string ExchangeName, string RoutingKey)> subscriptions, Func<NotificationEnvelope, Task<EInletResponse>> envelopeCallback, CancellationToken cancellationToken)
    {
        // Register consumers for each subscription
        foreach(var (queueName, exchangeName, routingKey) in subscriptions)
        {
            var consumer = new AsyncEventingBasicConsumer(_channel);
            consumer.ReceivedAsync += async (_, eventArgs) =>
            {
                if (!CanCallbackStart())
                {
                    return; // Return early if a new callback cannot be started this will requeue message and we are not recieving any more for this process
                }
                try
                {
                    await HandleMessageAsync(eventArgs, envelopeCallback, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    CallbackFinished();
                }
            };

            await _channelCommandSemaphore.WaitAsync(cancellationToken);
            try
            {
                var tag = await _channel.BasicConsumeAsync(
                    queue: queueName,
                    autoAck: _configuration.AutoAck,
                    consumer: consumer,
                    cancellationToken: cancellationToken);

                _logger.LogInformation(
                    "Registered RabbitMQ subscription: Queue={Queue}, Exchange={Exchange}, RoutingKey={RoutingKey}",
                    queueName,
                    exchangeName,
                    routingKey);

                _consumerTags.Add(tag);
            }
            finally
            {
                _channelCommandSemaphore.Release();
            }
        }

    }

    /// <summary>
    /// Determines whether a new callback can be started based on the current state.
    /// </summary>
    /// <returns>True if a new callback can be started; otherwise, false.</returns>
    private bool CanCallbackStart()
    {
        lock (_callbackLock)
        {
            if (_isClosing)
            {
                return false;
            }

            if(_currentCallbackCount == 0)
            {
                _callbacksDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            Interlocked.Increment(ref _currentCallbackCount);
            return true;
        }
    }

    /// <summary>
    /// Marks the completion of a callback and signals if all callbacks have been drained.
    /// </summary>
    private void CallbackFinished()
    {
        TaskCompletionSource<bool>? drained = null;

        lock (_callbackLock)
        {
            Interlocked.Decrement(ref _currentCallbackCount);

            if (_currentCallbackCount == 0)
            {
                drained = _callbacksDrained;
            }
        }

        drained?.TrySetResult(true);
    }

    private async Task HandleMessageAsync(
        BasicDeliverEventArgs eventArgs,
        Func<NotificationEnvelope, Task<EInletResponse>> envelopeCallback,
        CancellationToken cancellationToken)
    {
        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInformation("Message handling was canceled: Exchange={Exchange}, RoutingKey={RoutingKey}. Closing channel. Message will be requeued.", eventArgs.Exchange, eventArgs.RoutingKey);
                return;
            }

            var envelope = TranslateToEnvelope(eventArgs);
            var response = await envelopeCallback(envelope);
            if (response == EInletResponse.Ack)
            {
                await HandleAcknowledgment(eventArgs, cancellationToken);
            }
            if (response == EInletResponse.Nack || response == EInletResponse.Reject)
            {
                await HandleRejection(eventArgs, response, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("Message handling was canceled due to operation cancellation: Exchange={Exchange}, RoutingKey={RoutingKey}. Closing channel. Message will be requeued.", eventArgs.Exchange, eventArgs.RoutingKey);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle RabbitMQ message: Exchange={Exchange}, RoutingKey={RoutingKey}", eventArgs.Exchange, eventArgs.RoutingKey);
            await HandleRejection(eventArgs, _configuration.RequeueOnError ? EInletResponse.Nack : EInletResponse.Reject, cancellationToken);
        }
    }

    private async Task HandleAcknowledgment(
        BasicDeliverEventArgs eventArgs,

        CancellationToken cancellationToken)
    {
        if (_configuration.AutoAck || _channel is null)
        {
            return;
        }

        await _channelCommandSemaphore.WaitAsync(cancellationToken);
        try
        {
            await _channel.BasicAckAsync(eventArgs.DeliveryTag, false, cancellationToken);
            return;
        }
        finally
        {
            _channelCommandSemaphore.Release();
        }
    }

    /// <summary>
    /// Handles the rejection of a RabbitMQ message by sending a negative acknowledgment (Nack) to the channel.
    /// </summary>
    /// <param name="eventArgs">The RabbitMQ delivery event arguments containing message details.</param>
    /// <param name="cancellationToken">The cancellation token to observe while waiting for the operation to complete.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    private async Task HandleRejection(BasicDeliverEventArgs eventArgs, EInletResponse response, CancellationToken cancellationToken)
    {
        if (_configuration.AutoAck || _channel is null)
        {
            return;
        }

        await _channelCommandSemaphore.WaitAsync(cancellationToken);
        try
        {
            if (response == EInletResponse.Reject)
            {
                await _channel.BasicRejectAsync(
                    eventArgs.DeliveryTag,
                    false,
                    cancellationToken);
                return;
            }

            await _channel.BasicNackAsync(
                eventArgs.DeliveryTag,
                multiple: false,
                requeue: _configuration.RequeueOnError,
                cancellationToken);
        }
        finally
        {
            _channelCommandSemaphore.Release();
        }
    }

    private NotificationEnvelope TranslateToEnvelope(BasicDeliverEventArgs eventArgs)
    {
        var headers = new Dictionary<string, string>();
        if (eventArgs.BasicProperties.Headers != null)
        {
            foreach (var header in eventArgs.BasicProperties.Headers)
            {
                headers[header.Key] = header.Value switch
                {
                    byte[] bytes => Encoding.UTF8.GetString(bytes),
                    ReadOnlyMemory<byte> memory => Encoding.UTF8.GetString(memory.Span),
                    null => string.Empty,
                    _ => header.Value.ToString() ?? string.Empty
                };
            }
        }

        headers["route-key"] = eventArgs.RoutingKey;

        return new NotificationEnvelope
        {
            MessageId = eventArgs.BasicProperties.MessageId ?? Guid.NewGuid().ToString(),
            CausalityId = eventArgs.BasicProperties.CorrelationId,
            Subject = eventArgs.Exchange,
            Topic = eventArgs.RoutingKey,
            Headers = headers,
            Payload = Encoding.UTF8.GetString(eventArgs.Body.ToArray())
        };
    }

    private Task WaitForCallbacksToDrainAsync()
    {
        lock(_callbackLock)
        {
            _isClosing = true;
            return _currentCallbackCount == 0 ? Task.CompletedTask : _callbacksDrained!.Task;
        }
    }


    public async ValueTask DisposeAsync()
    {
        await _disposingSemaphore.WaitAsync();
        try
        {
            if (_isDisposed)
            {
                return;
            }

            if (_channel != null)
            {
                await DrainConsumers();
                await _channel.CloseAsync();
                await _channel.DisposeAsync();

                _channel = null;
            }

            if (_connection != null)
            {
                await _connection.CloseAsync();
                await _connection.DisposeAsync();
                _connection = null;
            }

            // draining callbacks completed
            _isOpen = false;
            _isDisposed = true;
        }
        finally
        {
            _disposingSemaphore.Release();
        }
    }

    private async ValueTask DrainConsumers() {

        var callbacksDrainedTask = WaitForCallbacksToDrainAsync();

        foreach (var tag in _consumerTags)
        {
            await _channelCommandSemaphore.WaitAsync(CancellationToken.None);
            try
            {
                await _channel!.BasicCancelAsync(tag);
            }
            finally
            {
                _channelCommandSemaphore.Release();
            }
        }

        await callbacksDrainedTask;
    }

    private ConnectionFactory CreateConnectionFactory()
    {
        return new ConnectionFactory
        {
            HostName = _configuration.HostName,
            Port = _configuration.Port,
            UserName = _configuration.UserName,
            Password = _configuration.Password,
            VirtualHost = _configuration.VirtualHost ?? "/",
            AutomaticRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(10)
        };
    }

    private string CreateQueueName(NotificationAddress address)
    {
        var clientName = string.IsNullOrWhiteSpace(_configuration.ClientName)
            ? "interactr"
            : _configuration.ClientName;

        var subject = NormalizeSegment(address.Subject);
        var topic = CreateRouteKeyFromTopic(address.Topic);

        return string.Join('.', new[] { clientName, subject, topic }.Where(segment => !string.IsNullOrWhiteSpace(segment)));
    }

    private static string NormalizeSegment(string value)
    {
        return Regex.Replace(value ?? string.Empty, @"[^A-Za-z0-9]+", ".", RegexOptions.Compiled)
            .Trim('.')
            .ToLowerInvariant();
    }

    private static string CreateRouteKeyFromTopic(string topic)
    {
        var words = Regex.Split(topic ?? string.Empty, @"(?=\p{Lu})", RegexOptions.Compiled)
            .Where(word => !string.IsNullOrWhiteSpace(word))
            .Select(word => word.ToLowerInvariant());

        return string.Join('.', words);
    }
}
