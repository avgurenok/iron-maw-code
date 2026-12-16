using System;

namespace Avgurenok.API
{
    public interface ILifeCycler : IDisposable, IInitializable
    {
        void OnEnable(); 

        void Start(); 

        void Update(float deltaTime);

        void OnDisable();
    }
}