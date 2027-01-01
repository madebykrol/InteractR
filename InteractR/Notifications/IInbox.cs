using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace InteractR.Notifications;

/// <summary>
///     Represents the configuration for a notification inlet.
/// </summary>

/// <summary>
///     Inbox for enabling exactly-once, atleast-once, or at-most-once message delivery semantics.
///     Implementations of this interface should handle message delivery according to the chosen semantics.
/// </summary>
public interface IInbox
{
    Task<int> GetPendingCount(CancellationToken cancellationToken = default);



    /// <summary>
    ///    
    /// </summary>
    /// <param name="status">The status of the items to receive.</param>
    /// <param name="cancellationToken">A cancellation token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation, containing the list of received notification envelopes.</returns>
    Task<IReadOnlyList<NotificationEnvelope>> Receive(NotificationAddress address, string handler, CancellationToken cancellationToken = default);
    Task MarkAsRead(string messageId, string handler, CancellationToken cancellationToken = default);
    Task Delete(NotificationEnvelope envelope, CancellationToken cancellationToken = default);
    Task<bool> MarkAsUnread(string messageId, string handler, CancellationToken cancellationToken = default);
}


public class InboxItemCheckout
{

}