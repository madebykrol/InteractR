
using System;
using System.Threading;
using System.Threading.Tasks;

namespace InteractR.Notifications;

public interface IOutbox
{
    Task<int> GetPendingCount(CancellationToken cancellationToken = default);
    Task Publish(CancellationToken cancellationToken = default);
    Task Delete(NotificationEnvelope envelope, CancellationToken cancellationToken = default);
}