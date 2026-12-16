using UnityEngine;

namespace Avgurenok.API
{
    public interface IRenderResolutionWriteService : IService
    {
        void RegisterCamera(Camera camera, bool renderPixelated);
        void UnregisterCamera(Camera camera);
        void Refresh();
    }
}