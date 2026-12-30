using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace InteractR.Notifications;


/// <summary>
/// Registers notification subscriptions and resolves notification route addresses.
/// </summary>
/// <remarks>Supports convention-based and explicit routes, delivery semantics, subscription headers, and wildcard
/// route matching.</remarks>
public sealed class NotificationSubscriptionRegistry : INotificationSubscriptionRegistry
{
    private readonly Dictionary<Type, NotificationAddress> _typeToAddress = new();

    private readonly List<NotificationSubscriptionRegistration> _handlerRegistrations = new();

    
    public NotificationSubscriptionRegistration RegisterSubscription<TNotification, THandler>(EDeliverySemantics? deliverySemantics = null) where THandler : INotificationHandler<TNotification>
    {
        var address = ResolveAddress(typeof(TNotification));

        return RegisterSubscription<TNotification, THandler>(address.Subject, address.Topic, null, deliverySemantics);
    }

    public void Register(Type notificationType)
    {
        var address = ResolveAddressInternal(notificationType);
        Register(notificationType, address.Subject, address.Topic);
    }

    public void Register(Type notificationType, string subject, string topic)
    {
        var normalizedSubject = NormalizeSubject(subject);
        var normalizedTopic = NormalizeTopic(topic);

        _typeToAddress[notificationType] = new NotificationAddress
        {
            Subject = normalizedSubject,
            Topic = normalizedTopic
        };
    }

    public void Register<TNotification>()
        => Register(typeof(TNotification));


    public NotificationSubscriptionRegistration RegisterSubscription<TNotification, THandler>(string subject, string topic, IDictionary<string, string>? headers = null, EDeliverySemantics? deliverySemantics = null) where THandler : INotificationHandler<TNotification>
    {
        var normalizedSubject = NormalizeSubject(subject);
        var normalizedTopic = NormalizeTopic(topic);

        Register(typeof(TNotification), normalizedSubject, normalizedTopic);

        var registration = _handlerRegistrations.FirstOrDefault(r =>
                r.NotificationType == typeof(TNotification) &&
                r.HandlerType == typeof(THandler) &&
                string.Equals(r.Subject, normalizedSubject, StringComparison.Ordinal) &&
                string.Equals(r.Topic, normalizedTopic, StringComparison.Ordinal));
  
        if (registration != null)
        {
            return registration;
        }

        if (deliverySemantics == null)
        {
            // Here we'll look for a delivery semantics configuration or attribute on the handler type
            var attribute = typeof(THandler).GetCustomAttribute<DeliverySemanticsAttribute>();
            if (attribute != null)
            {
                deliverySemantics = attribute.Semantics;
            }
        }

        var newRegistration = new NotificationSubscriptionRegistration(
            typeof(TNotification),
            typeof(THandler),
            normalizedSubject,
            normalizedTopic,
            headers == null ? null : new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase),
            deliverySemantics ?? EDeliverySemantics.NoGuarantee);
        _handlerRegistrations.Add(newRegistration);
        return newRegistration;
    }

    public IReadOnlyList<NotificationSubscriptionRegistration> GetAllRegistrations()
    {
        return _handlerRegistrations;
    }

    public NotificationAddress ResolveAddress(Type notificationType) => 
        _typeToAddress.TryGetValue(notificationType, out var explicitAddress) 
            ? explicitAddress 
            : ResolveAddressInternal(notificationType);

    private static NotificationAddress ResolveAddressInternal(Type notificationType)
    {
        var attr = notificationType.GetCustomAttribute<NotificationRouteAttribute>();
        if (attr != null)
        {
            var attrSubject = notificationType.Namespace ?? string.Empty;
            var attrTopic = notificationType.Name;

            if (!string.IsNullOrEmpty(attr.Subject))
            {
                attrSubject = attr.Subject;
            }

            if (!string.IsNullOrEmpty(attr.Topic))
            {
                attrTopic = attr.Topic;
            }

            if (!string.IsNullOrEmpty(attr.Subject) || !string.IsNullOrEmpty(attr.Topic))
            {
                return new NotificationAddress
                {
                    Subject = NormalizeSubject(attrSubject),
                    Topic = NormalizeTopic(attrTopic)
                };
            }
        }

        var splitTypeName = SplitByCapitalLetters(notificationType.Name);
        if (splitTypeName.Length > 0)
        {
            var subject = splitTypeName[0];
            var topic = ToDotNotation(splitTypeName.Skip(1).ToArray());

            return new NotificationAddress
            {
                Subject = NormalizeSubject(subject),
                Topic = NormalizeTopic(topic)
            };
        }

        return new NotificationAddress
        {
            Subject = NormalizeSubject(notificationType.Namespace ?? string.Empty),
            Topic = NormalizeTopic(notificationType.Name)
        };
    }

    private static string ToDotNotation(string[] topic)
        => string.Join(".", topic.Select(x => x.ToLowerInvariant()));


    private static string[] SplitByCapitalLetters(string notificationTypeName)
    {
        if (notificationTypeName == null)
        {
            return [];
        }

        var words = Regex.Split(notificationTypeName, @"(?=\p{Lu})", RegexOptions.Compiled)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToArray();

        if (words.Length > 1 &&
            (words[^1].Equals("Notification", StringComparison.OrdinalIgnoreCase) ||
             words[^1].Equals("Event", StringComparison.OrdinalIgnoreCase)))
        {
            Array.Resize(ref words, words.Length - 1);
        }

        return words;
    }


    public IReadOnlyList<NotificationSubscriptionRegistration> GetRegistrations(string subject, string topic)
    {
        var normalizedSubject = NormalizeSubject(subject);
        var normalizedTopic = NormalizeTopic(topic);

        return _handlerRegistrations
            .Where(r => RoutePatternMatches(r.Subject, normalizedSubject) && RoutePatternMatches(r.Topic, normalizedTopic))
            .ToList();
    }

    /// <summary>
    /// Determines whether a given value matches a route pattern.
    /// </summary>
    /// <param name="pattern"></param>
    /// <param name="value"></param>
    /// <returns></returns>
    private static bool RoutePatternMatches(string pattern, string value)
    {
        var patternParts = SplitRoute(pattern);
        var valueParts = SplitRoute(value);
        return MatchRoute(patternParts, 0, valueParts, 0);
    }
    
    /// <summary>
    /// Normalizes the subject string by trimming and converting it to lowercase.
    /// </summary>
    /// <param name="subject">The subject string to normalize.</param>
    /// <returns>The normalized subject string.</returns>
    private static string NormalizeSubject(string subject)
        => (subject ?? string.Empty).Trim().ToLowerInvariant();

    /// <summary>
    /// Normalizes the topic string by trimming, removing spaces, and converting it to lowercase.
    /// </summary>
    /// <param name="topic">The topic string to normalize.</param>
    /// <returns>The normalized topic string.</returns>
    private static string NormalizeTopic(string topic)
    {
        if (string.IsNullOrWhiteSpace(topic))
        {
            return string.Empty;
        }

        var value = topic.Trim().Replace(" ", string.Empty, StringComparison.Ordinal);
        if (value.Contains('.', StringComparison.Ordinal) || value.Contains('*', StringComparison.Ordinal) || value.Contains('#', StringComparison.Ordinal))
        {
            return value.Trim('.').ToLowerInvariant();
        }

        return string.Join('.', SplitCamelCase(value));
    }

    /// <summary>
    /// Matches a route pattern against a given value route, supporting wildcards '*' and '#'.
    /// </summary>
    /// <param name="patternParts"></param>
    /// <param name="patternIndex"></param>
    /// <param name="valueParts"></param>
    /// <param name="valueIndex"></param>
    /// <returns></returns>
    private static bool MatchRoute(string[] patternParts, int patternIndex, string[] valueParts, int valueIndex)
    {
        if (patternIndex == patternParts.Length)
        {
            return valueIndex == valueParts.Length;
        }

        var pattern = patternParts[patternIndex];

        if (pattern == "#")
        {
            if (patternIndex == patternParts.Length - 1)
            {
                return true;
            }

            for (var i = valueIndex; i <= valueParts.Length; i++)
            {
                if (MatchRoute(patternParts, patternIndex + 1, valueParts, i))
                {
                    return true;
                }
            }

            return false;
        }

        if (valueIndex >= valueParts.Length)
        {
            return false;
        }

        if (pattern == "*" || string.Equals(pattern, valueParts[valueIndex], StringComparison.OrdinalIgnoreCase))
        {
            return MatchRoute(patternParts, patternIndex + 1, valueParts, valueIndex + 1);
        }

        return false;
    }

    /// <summary>
    /// Splits a route string into its individual parts based on the '.' delimiter.
    /// </summary>
    /// <param name="route">The route string to split.</param>
    /// <returns>An array of route parts extracted from the route string.</returns>
    private static string[] SplitRoute(string route)
        => string.IsNullOrWhiteSpace(route)
            ? []
            : route
                .Split('.', StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Trim())
                .Where(part => part.Length > 0)
                .ToArray();

    /// <summary>
    /// Splits a camel-cased string into individual words.
    /// </summary>
    /// <param name="value">The camel-cased string to split.</param>
    /// <returns>An array of lowercase words extracted from the camel-cased string. </returns>
    private static string[] SplitCamelCase(string value)
        => Regex.Split(value, @"(?=\p{Lu})", RegexOptions.Compiled)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.ToLowerInvariant())
            .ToArray();
}
