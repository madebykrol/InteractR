using InteractR.Exceptions;
using InteractR.Interactor;
using InteractR.Notifications;
using InteractR.Resolver;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace InteractR;
public class Hub : IHub
{
    private readonly IResolver _resolver;
    private readonly INotificationSubscriptionRegistry _typeRegistry;
    private readonly INotificationMetaDataResolver _notificationMetaDataResolver;
    private readonly IHubOptions _options;
    private readonly INotificationSerializer _notificationSerializer;
    private readonly ILogger<Hub> _logger;

    private VolatileInbox _noGuaranteeEnvelopesQueue { get; } = new();

    public Hub(
        IResolver resolver, 
        INotificationSubscriptionRegistry typeRegistry, 
        INotificationMetaDataResolver notificationMetaDataResolver, 
        IHubOptions hubOptions,
        INotificationSerializer notificationSerializer,
        ILogger<Hub> logger)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _typeRegistry = typeRegistry ?? throw new ArgumentNullException(nameof(typeRegistry));
        _notificationMetaDataResolver = notificationMetaDataResolver ?? throw new ArgumentNullException(nameof(notificationMetaDataResolver));
        _options = hubOptions ?? throw new ArgumentNullException(nameof(hubOptions));
        _notificationSerializer = notificationSerializer ?? throw new ArgumentNullException(nameof(notificationSerializer));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task<UseCaseResult> Execute<TUseCase, TOutputPort>(TUseCase useCase, TOutputPort outputPort)
        where TUseCase : IUseCase<TOutputPort>
        => Execute(useCase, outputPort, CancellationToken.None);

    public Task<UseCaseResult> Execute<TUseCase, TOutputPort>(TUseCase useCase, TOutputPort outputPort, CancellationToken cancellationToken)
        where TUseCase : IUseCase<TOutputPort>
    {
        if (useCase == null)
        {
            throw new UseCaseNullException("The usecase cannot be null");
        }

        if (outputPort == null)
        {
            throw new OutputPortNullException("The output port cannot be null");
        }

        var interactor = _resolver.ResolveInteractor<TUseCase, TOutputPort>(useCase);
        var pipeline = new List<IMiddleware<TUseCase, TOutputPort>>();

        pipeline
            .AddRange(_resolver.ResolveGlobalMiddleware().Select(x => new GlobalMiddlewareWrapper<TUseCase, TOutputPort>(x)));
        pipeline
            .AddRange(_resolver.ResolveMiddleware<TUseCase>().Select(x => new MiddlewareWrapper<TUseCase, TOutputPort>(x)));
        pipeline
            .AddRange(_resolver.ResolveMiddleware<TUseCase, TOutputPort>(useCase).ToList());

        if (pipeline.Count == 0)
        {
            return interactor.Execute(useCase, outputPort, cancellationToken);
        }

        pipeline = pipeline
            .OrderBy(x => x is IOrdered orderedMiddleware ? orderedMiddleware.Order : 0)
            .ToList();

        pipeline.Add(new InteractorMiddlewareWrapper<TUseCase, TOutputPort>(interactor));

        Task<UseCaseResult> NextMiddleWare(int currentMiddleWareIndex, TUseCase usecase, CancellationToken? cancellationTokenOverride = null)
        {
            var effectiveCancellationToken = cancellationTokenOverride ?? cancellationToken;
            for (var i = currentMiddleWareIndex; i < pipeline.Count; i++)
            {
                var middleware = pipeline[i];
                if (middleware is IConditionalMiddleware<TUseCase> conditionalMiddleware && !conditionalMiddleware.ShouldExecute(usecase))
                {
                    continue;
                }

                currentMiddleWareIndex = i + 1;
                return middleware.Execute(
                    usecase, 
                    outputPort, 
                    (usecase, effectiveCancellationToken) => NextMiddleWare(currentMiddleWareIndex, usecase, effectiveCancellationToken), effectiveCancellationToken);
            }

            return Task.FromResult(new UseCaseResult(true));
        }

        return NextMiddleWare(0, useCase, cancellationToken);
    }

    /// <summary>
    ///     Opens all registered notification inlets and starts listening for incoming notifications. This should typically be called once during application startup.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public async Task OpenInlets(CancellationToken cancellationToken = default)
    {
        var inlets = _resolver.ResolveNotificationInlets();
        if (inlets.Count == 0)
        {
            return;
        }

        //  @TODO this needs to be refactored
        var resolvedAddresses = _typeRegistry
            .GetAllRegistrations()
            .Select(x => 
                _typeRegistry.ResolveAddress(x.NotificationType))
            .ToList();

        await Task.WhenAll(
            inlets.Select(x =>
                x.Open(resolvedAddresses, envelope => ReceiveEnvelopeFromInlet(envelope, cancellationToken),
                    cancellationToken)));
    }


    /// <summary>
    ///     Opens all registered outlets and starts publishing notifications to them. This should typically be called once during application startup.
    ///     How outlets handle the published notifications (e.g. which transport they use, how they serialize the notifications, etc.) is up to the implementation of the outlet.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public async Task OpenOutlets(CancellationToken cancellationToken = default)
    {
        var outlets = _resolver.ResolveNotificationOutlets();

        if (outlets.Count == 0)
        {
            return;
        }

        await Task.WhenAll(outlets.Select(x => x.Open(cancellationToken)));
    }

    /// <summary>
    ///     Dispatch a batch of pending notifications.
    ///     Will honor the delivery semantics of each notification and will mark them as read/unread in the inbox accordingly.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation, containing the number of dispatched notifications.</returns>
    public async Task<int> DispatchPendingNotifications(CancellationToken cancellationToken = default)
    {
        var dispatchedCount = 0;
        // First dispatch from NoGuaranteeEnvelopes
        foreach (var envelope in _noGuaranteeEnvelopesQueue.GetBatch(10))
        {
            await DispatchEnvelopeToHandlers(envelope, cancellationToken);
            dispatchedCount++;
        }

        // Then dispatch from the inbox for guaranteed delivery notifications
        var inbox = _resolver.ResolveNotificationInbox();
        if (inbox == null)
        {
            return dispatchedCount;
        }
        var pendingCount = await inbox.GetPendingCount(cancellationToken);

        if (pendingCount == 0)
        {
            return dispatchedCount;
        }

        // we need to receive a list of pending notifications for each registration and dispatch them to the appropriate handlers.
        // When asking for pending notifications, we need to ask for a batch of notifications for each registration.

        foreach (var registration in _typeRegistry.GetAllRegistrations())
        {
            var address = _typeRegistry.ResolveAddress(registration.NotificationType);
            var pendingNotifications = await inbox.Receive(address, registration.HandlerType.FullName, cancellationToken);
            foreach (var envelope in pendingNotifications)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                var response = await DispatchEnvelopeToHandlers(envelope, cancellationToken);
                if (response == EInletResponse.Ack)
                    await inbox.MarkAsRead(envelope.MessageId, registration.HandlerType.FullName, cancellationToken);
                else
                    await inbox.MarkAsUnread(envelope.MessageId, registration.HandlerType.FullName, cancellationToken);
                dispatchedCount++;
            }
        }

        return dispatchedCount;
    }

    /// <summary>
    ///     Publish a batch of pending notifications from the outbox to the appropriate outlets.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation, containing the number of published notifications.</returns>
    public async Task<int> PublishPendingNotifications(CancellationToken cancellationToken = default)
    {
        var outbox = _resolver.ResolveNotificationOutbox();
        if (outbox == null)
        {
            throw new InvalidOperationException("Outbox is not configured.");
        }

        var pendingCount = await outbox.GetPendingCount(cancellationToken);

        if (pendingCount == 0)
        {
            return 0;
        }

        await outbox.Publish(cancellationToken);
        return pendingCount;

    }

    public Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
    {
        var address = _typeRegistry.ResolveAddress(typeof(TNotification));
        return Publish(notification, address.Subject, address.Topic, null, cancellationToken);
    }

    public Task Publish<TNotification>(TNotification notification, string subject, string topic, IDictionary<string, string>? headers = null,
        CancellationToken cancellationToken = default)
    {
        var metadata = ResolveMetaData(notification);

        if (headers != null)
        {
            metadata.Headers = MergeHeaders(metadata.Headers, headers);
        }

        var address = _typeRegistry.ResolveAddress(typeof(TNotification));

        return PublishInternal(notification, metadata, address, cancellationToken);
    }

    private static IDictionary<string, string> MergeHeaders(IDictionary<string, string> metaDataHeaders, IDictionary<string, string> providedHeaders)
    {
        var merged = new Dictionary<string, string>(metaDataHeaders, StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in providedHeaders)
        {
            merged[kvp.Key] = kvp.Value;
        }

        return merged;
    }

    private NotificationMetaData ResolveMetaData<TNotification>(TNotification notification)
    {
        var metaData = _notificationMetaDataResolver.Resolve(notification);

        if (string.IsNullOrWhiteSpace(metaData.MessageId))
        {
            metaData.MessageId = Guid.NewGuid().ToString();
        }

        return metaData;
    }

    private async Task<EInletResponse> ReceiveEnvelopeFromInlet(NotificationEnvelope envelope, CancellationToken cancellationToken)
    {
        try
        {
            // Get registrations for subject and topic
            var registrations = _typeRegistry.GetRegistrations(envelope.Subject, envelope.Topic);
            if (registrations.Count == 0)
            {
                _logger.LogWarning("No registrations found for Subject: {Subject}, Topic: {Topic}", envelope.Subject, envelope.Topic);
                return EInletResponse.Reject;
            }

            var inbox = _resolver.ResolveNotificationInbox();

            _logger.LogDebug("Received envelope with Subject: {Subject}, Topic: {Topic}", envelope.Subject, envelope.Topic);

            // Iterate through each registration and handle the notification according to its delivery semantics.   
            _logger.LogDebug("Handling envelope with {RegistrationCount} registrations", registrations.Count);

            // Check if there are any registrations that require guaranteed delivery but no inbox is available.
            if (inbox == null) {
                if (registrations.Any(r => 
                        r.DeliverySemantics == EDeliverySemantics.AtLeastOnce 
                        || r.DeliverySemantics == EDeliverySemantics.ExactlyOnce)
                )
                {
                    _logger.LogError("Inbox is required for guaranteed delivery but is not available.");
                    return EInletResponse.Nack;
                }

                if (registrations.All(r => r.DeliverySemantics == EDeliverySemantics.NoGuarantee || r.DeliverySemantics == EDeliverySemantics.AtMostOnce))
                {
                    _noGuaranteeEnvelopesQueue.Enqueue(envelope);
                    return EInletResponse.Ack;
                }
                return EInletResponse.Reject;
            }

            // If we reach this point, it means there is at least one registration that requires guaranteed delivery and an inbox is available.
            if(await inbox.MarkAsUnread(envelope, cancellationToken)) // Mark the envelope as unread in the inbox for guaranteed delivery.
            {
                return EInletResponse.Ack;
            }
            return EInletResponse.Nack;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, ex.Message);
            return EInletResponse.Nack;
        }
    }

    private async Task<EInletResponse> DispatchEnvelopeToHandlers(NotificationEnvelope envelope, CancellationToken cancellationToken)
    {
        try {
            var registrations = _typeRegistry.GetRegistrations(envelope.Subject, envelope.Topic);
            if (registrations.Count == 0)
            {
                return EInletResponse.Nack;
            }

            _logger.LogDebug("Received envelope with Subject: {Subject}, Topic: {Topic}", envelope.Subject, envelope.Topic);
            var overallResult = ENotificationResponse.Ignored;

            // Iterate through each registration and handle the notification according to its delivery semantics.   
            _logger.LogDebug("Handling envelope with {RegistrationCount} registrations", registrations.Count);
            foreach (var registration in registrations)
            {
                // Check to see if the registration's delivery semantics requires guaranteed delivery. 

                if (registration.DeliverySemantics == EDeliverySemantics.ExactlyOnce || registration.DeliverySemantics == EDeliverySemantics.AtLeastOnce)
                {

                }


                var response = await DispatchNotification(registration, envelope, cancellationToken);
                CombineOverallResult(ref overallResult, response);
            }
            return overallResult == ENotificationResponse.Failed ? EInletResponse.Nack : EInletResponse.Ack;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, ex.Message);
            return EInletResponse.Nack;
        }
    }

    private async Task<ENotificationResponse> DispatchNotification(NotificationSubscriptionRegistration registration, NotificationEnvelope envelope, CancellationToken cancellationToken)
    {
        try
        {
            var notification = _notificationSerializer.Deserialize(envelope.Payload, registration.NotificationType);
            if (notification == null)
            {
                return ENotificationResponse.Ignored;
            }

            var response = await InvokeHandlerByRegistration(registration, notification, cancellationToken)
                .ConfigureAwait(false);
            return response;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError("Error dispatching notification of type {NotificationType} to handler {HandlerType} with envelope {MessageId}", registration.NotificationType, registration.HandlerType, envelope.MessageId);
            _logger.LogError(ex, ex.Message);
            return ENotificationResponse.Failed;
        }
    }

    private async Task<ENotificationResponse> InvokeHandlerByRegistration(NotificationSubscriptionRegistration registration, object notification, CancellationToken cancellationToken)
    {
        var invokeMethod = typeof(Hub)
            .GetMethod(nameof(InvokeHandler), BindingFlags.Instance | BindingFlags.NonPublic)
            ?.MakeGenericMethod(registration.NotificationType, registration.HandlerType);

        if (invokeMethod == null)
        {
            return ENotificationResponse.Failed;
        }
        var task = (Task<ENotificationResponse>?)invokeMethod.Invoke(this,
            [notification, cancellationToken]);

        if (task == null)
        {
            return ENotificationResponse.Failed;
        }

        return await task.ConfigureAwait(false);
    }

    private async Task<ENotificationResponse> InvokeHandler<TNotification, THandler>(TNotification notification, CancellationToken cancellationToken)
        where THandler : INotificationHandler<TNotification>
    {
        var handler = _resolver.ResolveNotificationHandler<TNotification, THandler>();

        if (handler == null)
        {
            return ENotificationResponse.Ignored;
        }

        return await handler.Handle(notification, cancellationToken).ConfigureAwait(false);
    }

    private void CombineOverallResult(ref ENotificationResponse overallResult, ENotificationResponse response)
    {
        switch (response)
        {
            case ENotificationResponse.Failed:
                overallResult = ENotificationResponse.Failed;
                return;
            case ENotificationResponse.Completed when
                overallResult != ENotificationResponse.Failed:
                overallResult = ENotificationResponse.Completed;
                return;
            default:
                return;
        }
    }

    private async Task PublishInternal<TNotification>(TNotification notification, NotificationMetaData metaData, NotificationAddress address, CancellationToken cancellationToken)
    {
        var envelope = new NotificationEnvelope
        {
            MessageId = metaData.MessageId,
            CausalityId = metaData.CausalityId,
            Headers = metaData.Headers,
            Subject = address.Subject,
            Topic = address.Topic,
            Payload = _notificationSerializer.Serialize(notification)
        };

        var outlets = _resolver.ResolveNotificationOutlets();
        foreach (var outlet in outlets)
        {
            await outlet.Publish(envelope, cancellationToken).ConfigureAwait(false);
        }
    }

    public Task<UseCaseResult> Run<TUseCase, TOutputPort>(in TUseCase useCase, in TOutputPort outputPort) where TUseCase : IUseCase<TOutputPort> => Execute(useCase, outputPort);

    public Task<UseCaseResult> Run<TUseCase, TOutputPort>(in TUseCase useCase, in TOutputPort outputPort, CancellationToken cancellationToken) where TUseCase : IUseCase<TOutputPort> => Execute(useCase, outputPort, cancellationToken);
}


public interface IHubOptions
{
    Func<object, NotificationRouteData>? ResolveNotificationRouteData { get; set; }
}

public class HubOptions : IHubOptions
{
    public Func<object, NotificationRouteData>? ResolveNotificationRouteData { get; set; }
}

public class NotificationRouteData
{
    public string RouteKey { get; set; } = string.Empty;
    public string Topic { get; set; } = string.Empty;
}

[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public class DeliverySemanticsAttribute : Attribute
{
    public EDeliverySemantics Semantics { get; }

    public DeliverySemanticsAttribute(EDeliverySemantics semantics)
    {
        Semantics = semantics;
    }
}