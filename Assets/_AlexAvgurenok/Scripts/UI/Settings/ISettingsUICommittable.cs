namespace Avgurenok.UI
{
    /// <summary>
    /// A settings form line whose value lives outside SettingsData (it has its own store and must survive a
    /// settings reset). SettingsHost calls Commit on APPLY; CANCEL just closes, so nothing changes.
    /// </summary>
    public interface ISettingsUICommittable
    {
        void Commit();
    }
}
