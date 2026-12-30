using System;

namespace InteractR.Notifications;

public interface INotificationSerializer
{
    string Serialize<TNotification>(TNotification notification);
    TNotification? Deserialize<TNotification>(string payload);
    object? Deserialize(string payload, Type notificationType);
}