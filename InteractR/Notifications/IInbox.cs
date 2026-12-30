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
    Task<IReadOnlyList<NotificationEnvelope>> Receive(CancellationToken cancellationToken = default);
    Task MarkAsRead(NotificationEnvelope envelope, CancellationToken cancellationToken = default);
    Task Delete(NotificationEnvelope envelope, CancellationToken cancellationToken = default);
    Task<bool> MarkAsUnread(NotificationEnvelope envelope, CancellationToken cancellationToken = default);
}