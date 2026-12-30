namespace InteractR.Notifications;

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

internal class VolatileInbox
{
    private readonly ConcurrentQueue<NotificationEnvelope> _queue = new ConcurrentQueue<NotificationEnvelope>();
    public void Enqueue(NotificationEnvelope envelope)
    {
        _queue.Enqueue(envelope);
    }
    
    public IReadOnlyList<NotificationEnvelope> GetAll() 
        => _queue.ToList();

    public IReadOnlyList<NotificationEnvelope> GetBatch(int maxBatchSize)
    {
        var batch = new List<NotificationEnvelope>(maxBatchSize);
        while (batch.Count < maxBatchSize && _queue.TryDequeue(out var envelope))
        {
            batch.Add(envelope);
        }

        return batch;
    }
}