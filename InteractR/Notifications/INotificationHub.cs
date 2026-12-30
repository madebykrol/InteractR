using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace InteractR.Notifications;

/// <summary>
/// Coordinates notification delivery through registered inlets, in-process handlers, and out-of-process outlets.
/// </summary>
/// <remarks>Open all inlets before dispatching pending inbox notifications and open all outlets before publishing
/// pending outbox notifications.</remarks>
public interface INotificationHub
{
    /// <summary>
    ///     Opens all inlets for receiving notifications.
    ///     This will initialize all inlets so that the hub can start receiving notifications.
    ///     This should be called before attempting to dispatch notifications.
    ///     Throws an exception if any inlet fails to open.
    ///     To dispatch notifications, caller must make sure to call DispatchPendingNotifications.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    Task OpenInlets(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Opens all outlets for sending notifications.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    Task OpenOutlets(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Dispatch a batch of pending notifications from the inbox to the appropriate handlers.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    Task<int> DispatchPendingNotifications(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Publish a batch of pending notifications from the outbox to the appropriate outlets.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    Task<int> PublishPendingNotifications(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Publish a notification to in-process handlers and / or out-of-process subscribers through outlets.
    ///     Notifications will be routed based on naming conventions
    /// </summary>
    /// <typeparam name="TNotification"></typeparam>
    /// <param name="notification"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Publish a notification to in-process handlers and / or out-of-process subscribers through outlets with explicit subject, topic and optional headers for more advanced scenarios like filtering, routing, etc.
    /// </summary>
    /// <typeparam name="TNotification"></typeparam>
    /// <param name="notification"></param>
    /// <param name="subject"></param>
    /// <param name="topic"></param>
    /// <param name="headers"></param>
    /// <param name="deliverySemantics"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    Task Publish<TNotification>(TNotification notification, string subject, string topic, IDictionary<string, string>? headers = null,  CancellationToken cancellationToken = default);
}