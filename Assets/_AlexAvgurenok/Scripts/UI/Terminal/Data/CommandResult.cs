namespace Avgurenok.API
{
    public struct CommandResult
    {
        public bool Success;
        public string Message;
        public OverlayInstruction Overlay;
        public int Code;
        public static CommandResult Ok(string msg) => new() { Success = true, Message = msg, Code = 0 };
        public static CommandResult Fail(string msg) => new() { Success = false, Message = msg, Code = 1 };
        public static CommandResult Cancelled(string msg) => new() { Success = false, Message = msg, Code = 2 };
    }
}