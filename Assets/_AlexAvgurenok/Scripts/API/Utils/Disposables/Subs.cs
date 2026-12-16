using System;

namespace Avgurenok.API
{
    public static class Subs
    {
        /// <summary>
        /// Subscribes to an event or callback and ensures the subscription is automatically removed when the specified
        /// disposables are disposed.
        /// </summary>
        /// <remarks>This method is typically used to manage event subscriptions in a way that ensures
        /// they are properly cleaned up, preventing memory leaks. The subscription is active until the provided
        /// <paramref name="disposables"/> is disposed.</remarks>
        /// <param name="add">The action that adds the subscription. This delegate is invoked to perform the subscription logic.</param>
        /// <param name="remove">The action that removes the subscription. This delegate is invoked to unsubscribe when the associated
        /// disposables are disposed.</param>
        /// <param name="disposables">A collection of disposables that manages the lifetime of the subscription. The subscription is removed when
        /// this collection is disposed.</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="add"/>, <paramref name="remove"/>, or <paramref name="disposables"/> is null.</exception>
        public static void Subscribe(
    Action add,
    Action remove,
    CompositeDisposable disposables)
        {
            if (add == null)
                throw new ArgumentNullException(nameof(add));
            if (remove == null)
                throw new ArgumentNullException(nameof(remove));
            if (disposables == null)
                throw new ArgumentNullException(nameof(disposables));

            add();

            disposables.Add(new DisposableAction(remove));
        }
    }
}