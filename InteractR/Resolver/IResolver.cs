using InteractR.Interactor;
using InteractR.Notifications;
using System.Collections.Generic;

namespace InteractR.Resolver;

public interface IResolver
{
    IInteractor<TUseCase, TOutputPort> ResolveInteractor<TUseCase, TOutputPort>(TUseCase useCase)
        where TUseCase : IUseCase<TOutputPort>;
    IReadOnlyList<IMiddleware<TUseCase, TOutputPort>> ResolveMiddleware<TUseCase, TOutputPort>(TUseCase useCase)
        where TUseCase : IUseCase<TOutputPort>;

    IReadOnlyList<IMiddleware<TUseCase>> ResolveMiddleware<TUseCase>();
    IReadOnlyList<IMiddleware> ResolveGlobalMiddleware();
    IReadOnlyList<INotificationHandler<TNotification>> ResolveHandlersForNotification<TNotification>();
    THandler? ResolveNotificationHandler<TNotification, THandler>();
    IReadOnlyList<INotificationOutlet> ResolveNotificationOutlets();
    IReadOnlyList<INotificationInlet> ResolveNotificationInlets();

    IInbox? ResolveNotificationInbox();
    IOutbox? ResolveNotificationOutbox();
}
