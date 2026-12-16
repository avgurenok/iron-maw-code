using Avgurenok.API;
using System;
using System.Globalization;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;
using Avgurenok.Gameplay;

namespace Avgurenok.UI
{
    /// <summary>
    /// The incident report a contributor gets after a lost run, laid over the crew form. Read-only: the statistics
    /// were written before it opened, so the only line is FILE AND CLOSE.
    /// </summary>
    public class ShiftReportUIPanel : UIPanel
    {
        private const int RowWidth = 58;
        /// <summary>Manifest rows reserved above the NEW RECORD line, so a full crew of four never pushes it.</summary>
        private const int ManifestRows = 4;

        [SerializeField, RequiredValue] private TMP_Text _numberText;
        [SerializeField, RequiredValue] private TMP_Text _bodyText;
        [Tooltip("Bottom line: Sovereigns this contributor's account earned during the run.")]
        [SerializeField, RequiredValue, FormerlySerializedAs("_recordText"), FormerlySerializedAs("_ratingText")] private TMP_Text _sovereignsText;
        [SerializeField, RequiredValue] private Button _closeButton;

        private static readonly string Faded = Hex(PaperPalette.FadedInk);
        private static readonly string Stamp = Hex(PaperPalette.Stamp);
        private static readonly string Green = Hex(PaperPalette.GreenInk);

        protected override void OnInitialize() => _closeButton.onClick.AddListener(RequestClose);

        private void OnDestroy() => _closeButton.onClick.RemoveAllListeners();

        public void Show(ShiftReport report)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            _numberText.text = Loc.F("NO. {0}", report.IncidentNumber.ToString("0000", CultureInfo.InvariantCulture));
            _bodyText.text = BuildBody(report);
            _sovereignsText.text = BuildSovereigns(report);
        }

        private static string BuildBody(ShiftReport r)
        {
            var sb = new StringBuilder();
            Section(sb, Loc.T("CREW OUTCOME"));
            sb.Append("<color=").Append(Stamp).Append('>').Append(TeamCauseText(r.TeamCause)).Append("</color>\n\n");

            Section(sb, Loc.T("YOUR RECORD"));
            Row(sb, Loc.T("CAUSE OF DISCONTINUATION"), Loc.T(r.PersonalFate));
            sb.Append('\n');

            Section(sb, Loc.T("SHIFT FIGURES"));
            if (!r.ShiftRecorded)
            {
                sb.Append("<color=").Append(Faded).Append(">").Append(Loc.T("THE CARRIER NEVER LEFT ITS REPOSITORY. NO SHIFT WAS RECORDED.")).Append("</color>\n\n");
            }
            else
            {
                Row(sb, Loc.T("DAYS WORKED"), r.DaysWorked.ToString(CultureInfo.InvariantCulture));
                Row(sb, Loc.T("DISTANCE COVERED"), StatsText.Km(r.Meters));
                Row(sb, Loc.T("LAST REPOSITORY"), (r.LastRepository + 1).ToString( // tutorial station 0 is Repository 001
"000", CultureInfo.InvariantCulture));
                Row(sb, Loc.T("TIME ON THE LINE"), FormatTime(r.Seconds));
                Row(sb, Loc.T("PAID TO THE CREW"), r.MoneyIssued.ToString(CultureInfo.InvariantCulture));
                sb.Append('\n');
            }

            Section(sb, Loc.T("CREW MANIFEST"));
            if (r.Crew.Count == 0) sb.Append("<color=").Append(Faded).Append(">").Append(Loc.T("NO ENTRIES.")).Append("</color>\n");
            foreach (ShiftReportCrewLine line in r.Crew)
                Row(sb, line.IsLocal ? Loc.F("{0} (YOU)", Clip(line.Name, 16)) : Clip(line.Name, 22), Loc.T(line.Fate));
            if (r.NewRecord) AppendNewRecord(sb, r, Math.Max(1, r.Crew.Count));
            return sb.ToString();
        }

        /// <summary>Big stamped line under the manifest, at the same height for any crew size up to four.</summary>
        private static void AppendNewRecord(StringBuilder sb, ShiftReport r, int manifestRows)
        {
            sb.Append('\n', Math.Max(0, ManifestRows - manifestRows) + 1);
            sb.Append("<align=center><size=170%><color=").Append(Stamp).Append('>')
              .Append(Loc.F("NEW RECORD: {0}", StatsText.Km(r.RecordMeters))).Append("</color></size>\n");
            sb.Append("<color=").Append(Faded).Append('>')
              .Append(r.PreviousRecordMeters >= 1.0
                  ? Loc.F("LONGEST DISTANCE OF ONE SHIFT. PREVIOUS: {0}", StatsText.Km(r.PreviousRecordMeters))
                  : Loc.T("LONGEST DISTANCE OF ONE SHIFT. FIRST ENTRY."))
              .Append("</color></align>\n");
        }

        private static string BuildSovereigns(ShiftReport r)
        {
            int earned = Math.Max(0, r.SovereignsEarned);
            string line = Loc.F("+{0} SOVEREIGNS", earned.ToString(CultureInfo.InvariantCulture));
            return "<color=" + (earned > 0 ? Green : Faded) + ">" + line + "</color>";
        }

        private static string TeamCauseText(CrewLossCause cause) => cause switch
        {
            CrewLossCause.CarrierDevoured =>
                Loc.T("THE CARRIER WAS TAKEN BY THE PERSECUTOR. EVERY CONTRIBUTOR STILL ON THE LINE WAS TAKEN WITH IT."),
            CrewLossCause.CrewLost =>
                Loc.T("NO CONTRIBUTOR REMAINED ON DUTY BETWEEN REPOSITORIES. THE CARRIER CONTINUED WITHOUT A CREW."),
            _ => Loc.T("THE SHIFT WAS DISCONTINUED. THE CAUSE IS UNDER REVIEW."),
        };

        private static void Section(StringBuilder sb, string title) =>
            sb.Append("<color=").Append(Faded).Append('>').Append(title).Append("</color>\n");

        /// <summary>"LABEL ........ VALUE" in the monospace paper font; the value is never cut, the label pads with dots.</summary>
        private static void Row(StringBuilder sb, string label, string value)
        {
            int dots = Math.Max(2, RowWidth - label.Length - value.Length - 2);
            sb.Append(label).Append(' ').Append('.', dots).Append(' ').Append(value).Append('\n');
        }

        private static string Clip(string text, int max) => text.Length <= max ? text : text.Substring(0, max - 1) + ".";

        private static string FormatTime(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0.0, seconds));
            return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        }

        private static string Hex(Color32 c) => "#" + ColorUtility.ToHtmlStringRGBA(c);
    }
}
