namespace InteractR;

using Notifications;
using Microsoft.Extensions.DependencyInjection;


public static class HubExtensions
{
    public static IServiceCollection AddInteractR(this IServiceCollection services)
    {
        services.AddSingleton<IHubOptions, HubOptions>();
        services.AddSingleton<INotificationSubscriptionRegistry, NotificationSubscriptionRegistry>();
        services.AddSingleton<INotificationMetaDataResolver, NotificationMetaDataMap>();
        services.AddSingleton<INotificationSerializer, SystemTextJsonNotificationSerializer>();

        services.AddScoped<Hub>();
        services.AddScoped<IHub>(sp => sp.GetRequiredService<Hub>());
        services.AddScoped<IInteractorHub>(sp => sp.GetRequiredService<Hub>());
        services.AddScoped<INotificationHub>(sp => sp.GetRequiredService<Hub>());

        return services;
    }

    public static IServiceCollection AddInteractRWithDefault(this IServiceCollection services)
    {
        services.AddInteractR();
        return services;
    }
}

