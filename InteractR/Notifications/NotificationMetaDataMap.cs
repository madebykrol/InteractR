using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace InteractR.Notifications;


public sealed class NotificationMetaDataMap : INotificationMetaDataResolver
{
    private readonly List<(Type Type, Func<object, NotificationMetaData> Resolver)> _mappings = new();
    private readonly ConcurrentDictionary<Type, Func<object, NotificationMetaData>> _cache = new();
    
    public NotificationMetaDataMap Map<TNotification>(Func<TNotification, NotificationMetaData> resolver)
    {
        if (resolver == null)
        {
            throw new ArgumentNullException(nameof(resolver));
        }

        _mappings.Add((typeof(TNotification), x => resolver((TNotification)x)));
        _cache.Clear();
        return this;
    }

    public NotificationMetaData Resolve(object notification)
    {
        if (notification == null)
        {
            throw new ArgumentNullException(nameof(notification));
        }

        var resolver = _cache.GetOrAdd(notification.GetType(), BuildResolverFor);
        return resolver(notification);
    }

    private Func<object, NotificationMetaData> BuildResolverFor(Type concreteType) => 
        _mappings.FirstOrDefault(m => m.Type == concreteType || m.Type.IsAssignableFrom(concreteType))
            .Resolver ?? (x => ResolveByShape(x, concreteType));

    private static NotificationMetaData ResolveByShape(object notification, Type notificationType)
    {
        var messageId =
            ReadString(notification, notificationType, "MessageId", null) ??
            ReadString(notification, notificationType, "Id", null) ??
            ReadString(notification, notificationType, "EventId", null) ??
            Guid.NewGuid().ToString("D");

        var causalityId =
            ReadString(notification, notificationType, "CausalityId", null) ??
            Guid.NewGuid().ToString("D");

        var correlationId =
            ReadString(notification, notificationType, "CorrelationId", null) ??
            ReadString(notification, notificationType, "DiagnosticsId", null) ??
            Guid.NewGuid().ToString("D");

        var setAtValue = 
            ReadString(notification, notificationType, "SentAt", null) ??
            ReadString(notification, notificationType, "CreatedAt", null);


        if(DateTime.TryParse(
            setAtValue,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var sentAt) == false)
        {
            sentAt = DateTime.UtcNow;
        }


        var headers =
            ReadHeaders(notification, notificationType, "Headers") ??
            new Dictionary<string, string>();

        return new NotificationMetaData
        {
            MessageId = messageId,
            CausalityId = causalityId,
            CorrelationId = correlationId,
            SentAt = sentAt,
            Headers = headers
        };
    }

    private static string? ReadString(object notification, Type notificationType, string propertyName, string? defaultValue = null)
    {
        var property = notificationType.GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public);
        if (property?.CanRead != true)
        {
            return defaultValue;   
        }

        var value = property.GetValue(notification);

        if (value == null)
        {
            return defaultValue;
        }

        return value switch
        {
            string text => text,
            Guid guid => guid.ToString("D"), //D means 32 digits separated by hyphens,
            DateTime dateTime => dateTime.ToString("O"), // O means round-trip date/time pattern, preserves exact value
            TimeSpan ts => ts.ToString("c"), // c means constant format, preserves exact value
            long l => l.ToString("D"), // D means decimal format, preserves exact value
            double d => d.ToString("G"), // G means general format, preserves exact value
            decimal dec => dec.ToString("G"), // G means general format, preserves exact value
            bool b => b ? "true" : "false", // Converts boolean to string representation
            int i => i.ToString("D"), // D means decimal format, preserves exact value
            _ => defaultValue
        };

        // Removed redundant return statement as the switch expression already handles all cases.
    }

    private static IDictionary<string, string> ReadHeaders(object notification, Type notificationType, string propertyName)
    {
        var property = notificationType.GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public);
        if (property?.CanRead != true)
        {
            return null;
        }

        if (property.GetValue(notification) is IDictionary<string, string> dictionary)
        {
            return new Dictionary<string, string>(dictionary);
        }

        return null;
    }
}
