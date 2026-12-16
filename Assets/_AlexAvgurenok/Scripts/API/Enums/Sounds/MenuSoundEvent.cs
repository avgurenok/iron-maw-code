namespace Avgurenok.API
{
    /// <summary>
    /// What happened in the menu, not which clip plays. MenuSoundsSO maps each event to its sound.
    /// Values are serialized data: append only, never renumber.
    /// </summary>
    public enum MenuSoundEvent
    {
        Hover = 0,
        Click = 1,
        CardRaise = 2,
        CardCollapse = 3,
        Error = 4,
        Typing = 5,
        WaitEnded = 6,
        SheetShown = 7,
    }
}
