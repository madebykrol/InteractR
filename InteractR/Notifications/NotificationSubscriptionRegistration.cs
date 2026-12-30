using System;
using System.Collections.Generic;

namespace InteractR.Notifications;
public sealed class NotificationSubscriptionRegistration
{
    public NotificationSubscriptionRegistration(
        Type notificationType,
        Type handlerType,
        string subject,
        string topic,
        IReadOnlyDictionary<string, string>? headers,
        EDeliverySemantics deliverySemantics)
    {
        NotificationType = notificationType;
        HandlerType = handlerType;
        Subject = subject;
        Topic = topic;
        Headers = headers;
        DeliverySemantics = deliverySemantics;
    }

    public Type NotificationType { get; }
    public Type HandlerType { get; }
    public string Subject { get; }
    public string Topic { get; }
    public IReadOnlyDictionary<string, string>? Headers { get; }
    public EDeliverySemantics DeliverySemantics { get; }

    public NotificationSubscriptionRegistration WithInbox()
    {
        return this;
    }
}

