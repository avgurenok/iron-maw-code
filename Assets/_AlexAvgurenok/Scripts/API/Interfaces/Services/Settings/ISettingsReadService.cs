using Avgurenok.API;

namespace Avgurenok.API
{
    public interface ISettingsReadService : IService
    {
        int MinFPS { get; }
        int MaxFPS { get; }
        SettingsData CurrentSettings { get; }
        SettingsData DefaultSettings { get; }
    }
}