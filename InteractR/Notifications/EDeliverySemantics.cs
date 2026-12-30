namespace InteractR.Notifications;

public enum EDeliverySemantics
{
    /// <summary>
    /// Messages are not persisted to the inbox and are sent to the handler without any guarantee of delivery.
    /// Failure to deliver the message will result in message loss.
    ///
    /// The message can be delivered zero, one, or multiple times, without any guarantee of delivery.
    /// </summary>
    NoGuarantee,
    /// <summary>
    /// Persists the message to the inbox and attempts to deliver it to the handler.
    /// Messages that fail to be delivered will be retried until they are successfully delivered.
    ///
    /// Messages that are successfully delivered will not be delivered again.
    /// Deduplication happens at the inbox level and is guaranteed to prevent duplicate deliveries across multiple hosted instances of the same application.
    ///
    /// The message should be delivered exactly once. 1 time only.
    /// </summary>
    ExactlyOnce,
    /// <summary>
    /// Persists the message to the inbox and attempts to deliver it to the handler.
    /// Messages that fail to be delivered will be retried until they are successfully delivered.
    ///
    /// Deduplication is not guaranteed, so handlers should be idempotent to handle potential duplicate deliveries.
    ///
    /// The message should be delivered at least once. 1 or more times.
    /// </summary>
    AtLeastOnce,
    /// <summary>
    /// Persists the message to the inbox and attempts to deliver it to the handler.
    /// If the delivery fails, the message is not retried and is considered lost.
    /// This is suitable for scenarios where occasional message loss is acceptable.
    ///
    /// Duplicates are possible
    /// 
    /// The message should be delivered at most once. 0 or 1 times.
    /// </summary>
    AtMostOnce
}