using System;
using System.Collections.Generic;

namespace InteractR.Notifications;

/// <summary>
/// Maintains the mapping between notification routing addresses (Subject/Topic)
/// and CLR types. Populated at startup, queried at dispatch time.
/// Supports convention-based and explicit routes, delivery semantics, subscription headers, and wildcard
/// </summary>
public interface INotificationSubscriptionRegistry
{
    /// <summary>
    /// Registers a notification handler for a notification type.
    /// </summary>
    /// <typeparam name="TNotification">The notification type handled by the subscription.</typeparam>
    /// <typeparam name="THandler">The notification handler type.</typeparam>
    /// <param name="deliverySemantics">The delivery semantics used for the subscription, or null to use the default.</param>
    /// <returns>The registration for the notification subscription.</returns>
    NotificationSubscriptionRegistration RegisterSubscription<TNotification, THandler>(EDeliverySemantics? deliverySemantics = null) where THandler : INotificationHandler<TNotification>;
    
    /// <summary>
    /// Registers a notification subscription for an inbox or broker route.
    /// </summary>
    /// <typeparam name="TNotification">The notification type handled by the subscription.</typeparam>
    /// <typeparam name="THandler">The notification handler type.</typeparam>
    /// <param name="subject">The subject used to identify the notification route.</param>
    /// <param name="topic">The topic used to route the notification.</param>
    /// <param name="headers">Optional headers associated with the subscription.</param>
    /// <param name="deliverySemantics">Optional delivery semantics for the subscription.</param>
    /// <returns>A notification subscription registration.</returns>
    NotificationSubscriptionRegistration RegisterSubscription<TNotification, THandler>(string subject, string topic, IDictionary<string, string>? headers = null, EDeliverySemantics? deliverySemantics = null) where THandler : INotificationHandler<TNotification>;
    
    /// <summary>
    /// Gets the notification subscription registrations associated with the specified subject and topic.
    /// </summary>
    /// <param name="subject">The notification subject.</param>
    /// <param name="topic">The notification topic.</param>
    /// <returns>A read-only list of matching subscription registrations.</returns>
    IReadOnlyList<NotificationSubscriptionRegistration> GetRegistrations(string subject, string topic);

    /// <summary>
    /// Gets all registered notification subscriptions.
    /// </summary>
    /// <returns>A read-only list of notification subscription registrations.</returns>
    IReadOnlyList<NotificationSubscriptionRegistration> GetAllRegistrations();

    /// <summary>
    /// Resolves the routing address for a given notification type.
    /// Uses <see cref="NotificationRouteAttribute"/> when present,
    /// otherwise falls back to namespace ? Subject, type name ? Topic.
    /// </summary>
    NotificationAddress ResolveAddress(Type notificationType);
}
