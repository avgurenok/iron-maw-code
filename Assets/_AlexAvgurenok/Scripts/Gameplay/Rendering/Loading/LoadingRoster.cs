using Avgurenok.API;
using System.Collections.Generic;
using System.Text;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Formats the crew of the run for the loading screen. Reads the synced PlayerRegistry (fills in during
    /// the load on clients, so callers poll); a solo run with an empty registry shows the local signature.
    /// </summary>
    public sealed class LoadingRoster
    {
        private readonly List<PlayerInfo> _players = new();
        private readonly StringBuilder _builder = new();
        private readonly StringBuilder _recordBuilder = new();

        /// <summary>
        /// Rich-text blocks: dim title line, then numbered names; <paramref name="records"/> is the matching right-hand
        /// column (LONGEST DISTANCE title, then each one in km). Both empty when no name is known yet.
        /// </summary>
        public string Build(string dimColorHex, out string records)
        {
            _players.Clear();
            if (ServiceLocator.TryResolve<IPlayerRegistry>(out var registry) && registry.IsActive)
                registry.ForEach(info => _players.Add(info));

            _builder.Clear();
            _builder.Append("<color=").Append(dimColorHex).Append('>')
                .Append(Loc.T(LoadingScreenCopy.RosterTitle)).Append("</color>");
            _recordBuilder.Clear();
            _recordBuilder.Append("<color=").Append(dimColorHex).Append('>')
                .Append(Loc.T(LoadingScreenCopy.RosterRecordTitle)).Append("</color>");

            int line = 0;
            foreach (PlayerInfo player in _players)
            {
                string name = player.Nickname.ToString();
                if (string.IsNullOrWhiteSpace(name)) continue;
                AppendLine(++line, name, !player.IsConnected, dimColorHex);
                AppendRecord(player.HasBestMeters ? player.BestMeters : -1);
            }

            if (line == 0 && ServiceLocator.TryResolve<IPlayerLocalProfile>(out var profile)
                && !string.IsNullOrWhiteSpace(profile.Nickname))
            {
                AppendLine(++line, profile.Nickname, false, dimColorHex);
                AppendRecord(ServiceLocator.TryResolve(out IPlayerStatsService stats) ? stats.Current.PublicBestMeters : -1);
            }

            records = line == 0 ? string.Empty : _recordBuilder.ToString();
            return line == 0 ? string.Empty : _builder.ToString();
        }

        private void AppendRecord(int best) =>
            _recordBuilder.Append('\n').Append(best >= 0 ? Loc.F("{0} KM", (System.Math.Floor(best / 100.0) / 10.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)) : "--");

        private void AppendLine(int number, string name, bool contactLost, string dimColorHex)
        {
            _builder.Append('\n').Append(number.ToString("00")).Append("  ")
                .Append("<noparse>").Append(name.ToUpperInvariant()).Append("</noparse>");
            if (contactLost)
                _builder.Append("  <color=").Append(dimColorHex).Append('>').Append(Loc.T(LoadingScreenCopy.RosterContactLost)).Append("</color>");
        }
    }
}
