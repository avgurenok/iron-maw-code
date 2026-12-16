namespace Avgurenok.API
{
    public interface IDependerOfTerminalManager
    {
        void InjectTerminal(ITerminalManager terminalManager);
    }
}