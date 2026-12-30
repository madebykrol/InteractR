using System;
using System.Text.Json;

namespace InteractR.Notifications;

public class SystemTextJsonNotificationSerializer : INotificationSerializer
{
    public TNotification? Deserialize<TNotification>(string serializedNotification)
    {
        return JsonSerializer.Deserialize<TNotification>(serializedNotification);
    }

    public object? Deserialize(string payload, Type notificationType)
    {
        return JsonSerializer.Deserialize(payload, notificationType);
    }

    public string Serialize<TNotification>(TNotification notification)
    {
        return JsonSerializer.Serialize(notification);
    }
}