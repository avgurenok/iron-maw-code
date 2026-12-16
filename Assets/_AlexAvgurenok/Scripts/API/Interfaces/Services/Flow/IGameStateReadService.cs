using Avgurenok.API;
using System;

namespace Avgurenok.API
{
    public interface IGameStateReadService : IService
    {
        GameState CurrentState { get; }
        event Action<GameState> OnGameStateChanged;
    }
}