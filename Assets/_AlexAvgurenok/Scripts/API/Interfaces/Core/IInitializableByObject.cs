using UnityEngine;

namespace Avgurenok.API
{
    public interface IInitializable
    {
        bool IsInitialized { get; }
        void Initialize();
    }
}

namespace Avgurenok.API
{
    public interface IInitializableByObject<T>
    {
        bool IsInitialized { get; }
        void Initialize(T value);
    }
}