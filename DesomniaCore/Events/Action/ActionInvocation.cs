using System.Reflection;

namespace MadWizard.Desomnia.Events
{
    internal readonly struct ActionInvocation(EventMetaObject actor, MethodInfo method, object?[] parameters, CancellationToken cancellationToken)
    {
        internal EventMetaObject Actor { get; init; } = actor;

        internal MethodInfo Method { get; init; } = method;

        internal object?[] Parameters { get; init; } = parameters;

        public async Task InvokeAsync()
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (Method.Invoke(Actor, Parameters) is Task task)
                {
                    await task;
                }
            }
            catch (Exception exception) when (IsLifetimeCancellation(exception))
            {
                // Disposing the executing actor is normal completion, not an action error.
            }
        }

        private bool IsLifetimeCancellation(Exception exception)
        {
            if (exception is TargetInvocationException { InnerException: Exception inner })
                exception = inner;

            return exception is OperationCanceledException cancelled
                && cancellationToken.IsCancellationRequested
                && cancelled.CancellationToken == cancellationToken;
        }
    }
}
