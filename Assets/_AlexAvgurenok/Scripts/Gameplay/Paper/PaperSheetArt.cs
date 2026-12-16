using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Draws a sheet's print into a point-filtered texture on the CPU, the same way on every machine.
    /// 178x252 is one texel per frame pixel when a read sheet fills 94% of the 270p frame (and keeps the 0.34x0.48 m
    /// sheet aspect), so the 8x16 font is never point-sampled down: 20 columns by ~15 lines, hence the terse sheets.
    /// Rules are drawn pixel lines, not text rows, to spare lines.
    /// Print defects (dropout, a faded head band, line jitter) come from <see cref="PaperContent.Seed"/>.
    /// </summary>
    public static class PaperSheetArt
    {
        public const int Width = 178;
        public const int Height = 252;
        private const int Margin = 9;
        private const int FooterTop = Height - 20;
        private const int Columns = (Width - 2 * Margin) / 8;

        /// <summary>CP437 symbols for doodles. One index past the end is a drawn star (the font has none).</summary>
        private const string DoodleSymbols = "♥♦♣♠☺☻♪♫☼▲►◄▼#*@&$%?!§¶⌂Ω∞≡π↕↔";

        private static readonly string[] DoodleWords =
        {
            "LOSER", "IDIOT", "NERD", "CLOWN", "BOZO", "NOOB", "DUMMY", "SLOWPOKE", "NICE TRY", "TRY HARDER",
            "GET A JOB", "YOU SMELL", "LOL", "NO", "WHY", "STOP IT", "WASTE OF PAPER", "BEHIND YOU",
        };

        private static readonly string[] RearSignals = { "CLEAR", "UNCONFIRMED", "MOVEMENT", "NOT CLEAR" };

        public static int DoodleSymbolCount => DoodleSymbols.Length + 1;
        public static int DoodleWordCount => DoodleWords.Length;
        public static int RearSignalCount => RearSignals.Length;

        // Same paper and ink as the menus, so a sheet from the fax looks like it came from the same office.
        private static readonly Color32 PaperColor = new(244, 222, 160, 255);
        // Signal orange: trail notes must catch the eye on snow from the train.
        public static readonly Color32 TrailPaperColor = new(236, 104, 28, 255);
        private static readonly Color32 InkColor = PaperPalette.Ink;
        /// <summary>Dark crimson: reads on the orange trail paper where bright red would melt into it.</summary>
        private static readonly Color32 RedInkColor = new(122, 6, 10, 255);
        // Pastel tints so the fax sheets are told apart at a glance: arrival green, weather blue, departure red.
        private static readonly Color32 ArrivalPaperColor = new(150, 226, 140, 255);
        private static readonly Color32 ConditionsPaperColor = new(140, 196, 244, 255);
        private static readonly Color32 DispatchPaperColor = new(250, 156, 138, 255);

        private static Color32 PaperFor(PaperKind kind) => kind switch
        {
            PaperKind.TrailNote or PaperKind.Requisition => TrailPaperColor,
            PaperKind.LegReport => ArrivalPaperColor,
            PaperKind.Conditions or PaperKind.Advisory => ConditionsPaperColor,
            PaperKind.Dispatch => DispatchPaperColor,
            _ => PaperColor,
        };

        /// <summary>Three rule pages (task, train, outside) and the controls.</summary>
        public const int ManualPageCount = 4;

        /// <summary>The assignment sheet (handed out on spawn) and the controls, the same list as the manual's last page.</summary>
        public const int BriefingPageCount = 2;

        /// <summary>Pages LMB turns through while reading; 1 = a single sheet.</summary>
        public static int PageCount(PaperKind kind) => kind switch
        {
            PaperKind.Manual => ManualPageCount,
            PaperKind.Briefing => BriefingPageCount,
            _ => 1,
        };

        /// <summary>Fahrenheit is the network unit; Russian readers get Celsius.</summary>
        private static string Temperature(int fahrenheit) =>
            Loc.Current == GameLanguage.Russian
                ? $"{Mathf.RoundToInt((fahrenheit - 32) * 5f / 9f)}°C"
                : $"{fahrenheit}°F";

        public static Texture2D Render(in PaperContent content, PaperFontSO font, int page = 0)
        {
            var sheet = new Sheet(font, content.Seed);
            switch (content.Kind)
            {
                case PaperKind.LegReport: DrawLegReport(sheet, content); break;
                case PaperKind.Dispatch: DrawDispatch(sheet, content); break;
                case PaperKind.Conditions: DrawConditions(sheet, content); break;
                case PaperKind.Doodle: DrawDoodle(sheet, content); break;
                case PaperKind.Manual: DrawManual(sheet, Mathf.Clamp(page, 0, ManualPageCount - 1)); break;
                case PaperKind.Card: DrawCard(sheet, content); break;
                case PaperKind.Note:
                case PaperKind.TrailNote: DrawNote(sheet, content); break;
                case PaperKind.Briefing: DrawBriefing(sheet, content, Mathf.Clamp(page, 0, BriefingPageCount - 1)); break;
                case PaperKind.Requisition: DrawRequisition(sheet, content); break;
                case PaperKind.Advisory: DrawAdvisory(sheet, content); break;
            }

            var texture = new Texture2D(Width, Height, TextureFormat.RGBA32, mipChain: true, linear: false)
            {
                name = $"PaperSheet_{content.Kind}_{content.JobId}",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                anisoLevel = 0,
            };
            Color32[] pixels = Compose(sheet.Ink, content.Seed, PaperFor(content.Kind), InkColor, 1f, false, sheet.Red);
            sheet.PaintSwatch(pixels);
            texture.SetPixels32(pixels);
            texture.Apply(updateMipmaps: true, makeNoLongerReadable: true);
            return texture;
        }

        /// <summary>
        /// The Route Advisory board's condition sheet of the leg out of <paramref name="station"/>: its own paper and ink,
        /// a big title, the clerical body. <paramref name="locked"/> = the train departed (the revision line says FINAL).
        /// </summary>
        public static Texture2D RenderCondition(LegConditionSO condition, int station, int revision, bool locked, PaperFontSO font)
        {
            int seed = station * 7919 + revision * 131 + 11;
            var sheet = new Sheet(font, seed);
            DrawConditionSheet(sheet, condition, station, revision, locked);
            var texture = new Texture2D(Width, Height, TextureFormat.RGBA32, mipChain: true, linear: false)
            {
                name = $"ConditionSheet_{(condition != null ? condition.Key : "none")}_{station}_{revision}",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                anisoLevel = 0,
            };
            Color32 paper = condition != null ? condition.Paper : PaperColor;
            Color32 ink = condition != null ? condition.Ink : InkColor;
            float strength = condition != null ? condition.InkStrength : 1f;
            texture.SetPixels32(Compose(sheet.Ink, seed, paper, ink, strength, condition != null && condition.FrostPattern));
            texture.Apply(updateMipmaps: true, makeNoLongerReadable: true);
            return texture;
        }

        // ─── Documents ─────────────────────────────────────────────────────────

        private static void DrawHeader(Sheet s, string title, int number)
        {
            s.Line(Spread(Loc.T(title), Loc.F("No.{0:00}", number)), 4);
            s.HRule(22, thick: true);
        }

        // In-world Repository number: the tutorial station (index 0) is Repository 001.
        public static int RepositoryNumber(int stationIndex) => stationIndex + 1;

        private static void DrawLegReport(Sheet s, in PaperContent c)
        {
            DrawHeader(s, "DAY REPORT", c.Station);
            s.Line(Loc.F("REPOSITORY {0:000}>{1:000}", RepositoryNumber(c.Station - 1), RepositoryNumber(c.Station)), 28);
            s.HRule(46);
            s.Line(Leader(Loc.T("TIME"), Clock(c.Seconds)), 52);
            s.HRule(70);

            // The Remnant payout of this station, term by term: what the crew gets or loses and why.
            s.Line(Leader(Loc.F("STREAK {0}", c.RateStreak), Percent(c.RateStreakPct)), 76);
            s.Line(Leader(Loc.T("LOST"), c.Deaths.ToString()), 92);
            int top = 108;
            s.HRule(top + 2);
            s.Line(Leader(Loc.T("PAYOUT"), Percent(c.RateTotalPct)), top + 8);
            top += 24;

            // Fines are money taken for good; bodies in the well only give back the streak.
            string fine = MoneyText.Format(-c.LegFines);
            string fineLabel = Loc.T("DEATH FINE");
            // A long translation drops the dots first, then falls back to the short form.
            if (fineLabel.Length + fine.Length + 1 > Columns) fineLabel = Loc.T("FINE");
            s.Line(fineLabel.Length + fine.Length + 3 > Columns ? Spread(fineLabel, fine) : Leader(fineLabel, fine), top);
            if (c.EmergencyFine > 0)
            {
                top += 16;
                s.Line(Leader(Loc.T("EMERGENCY FUEL"), MoneyText.Format(-c.EmergencyFine)), top);
            }
            s.HRule(top + 18);
            top += 24;

            if (c.Deaths > 0)
            {
                s.Line(Loc.T("RETURN ALL BODIES"), top);
                s.Line(Loc.T("TO KEEP THE STREAK."), top + 16);
                s.Line(Loc.T("THE FINE STAYS."), top + 32);
            }
            else s.Line(Loc.T("CREW COMPLETE."), top);

            DrawFooter(s, c);
        }

        private static readonly string[] ThreatWords = { "LOW", "ELEVATED", "HIGH", "SEVERE" };
        private static readonly string[] ThreatRemarks = { "QUIET LINE.", "STAY TOGETHER.", "STAY TOGETHER.", "DO NOT LINGER." };

        private static void DrawDispatch(Sheet s, in PaperContent c)
        {
            DrawHeader(s, "DISPATCH", c.Station + 1);
            s.Line(Loc.F("REPOSITORY {0:000}>{1:000}", RepositoryNumber(c.Station), RepositoryNumber(c.Station + 1)), 28);
            s.HRule(46);
            s.Line(Leader(Loc.T("DISTANCE"), Distance(c.Meters)), 52);
            s.Line(Leader(Loc.T("ROUTE TIME"), Clock(c.Seconds)), 68);
            s.Line(Leader(Loc.T("INFLATION"), Percent(c.PricePct)), 84);
            s.HRule(102);

            s.Line(Leader(Loc.T("CONTRIBUTED"), MoneyText.Format(c.Money)), 108);
            s.Line(Leader(Loc.T("PAYOUT RATE"), $"{c.PayoutPct}%"), 124);
            // The next station's rate if nobody is lost on the leg.
            s.Line(Leader(Loc.T("IF NO LOSSES"), $"{c.RateTotalPct}%"), 140);
            s.HRule(158);

            s.Line(Loc.T("SEE ROUTE ADVISORY."), 164); // the leg condition hangs on the station board
            DrawFooter(s, c);
        }

        /// <summary>The next leg's real levers; monsters only as one vague threat word.</summary>
        private static void DrawConditions(Sheet s, in PaperContent c)
        {
            DrawHeader(s, "CONDITIONS", c.Station + 1);
            s.Line(Loc.F("REPOSITORY {0:000}>{1:000}", RepositoryNumber(c.Station), RepositoryNumber(c.Station + 1)), 28);
            s.HRule(46);
            s.Line(Leader(Loc.T("OUTSIDE"), Temperature(c.TemperatureF)), 52);
            s.Line(Leader(Loc.T("WIND CHILL"), Percent(c.ChillPct)), 68);
            s.Line(Leader(Loc.T("BOILER DRAW"), Percent(c.DrainPct)), 84);
            s.Line(Leader(Loc.T("STOP TIME"), Clock(c.StopSeconds)), 100);
            s.Line(Leader(Loc.T("FAR YIELD"), Percent(c.YieldPct)), 116);
            s.Line(Leader(Loc.T("SITE RANGE"), Loc.F("+{0} M", c.SiteExtraMeters)), 132);
            int threat = Mathf.Clamp(c.Threat, 0, ThreatWords.Length - 1);
            s.Line(Leader(Loc.T("THREAT"), Loc.T(ThreatWords[threat])), 148);
            s.Line(Leader(Loc.T("REAR"), Loc.T(RearSignals[Mathf.Clamp(c.Rear, 0, RearSignals.Length - 1)])), 164);
            s.HRule(166);

            s.Line(Loc.T(c.Rear != 0 ? "DO NOT STOP." : ThreatRemarks[threat]), 188);
            DrawFooter(s, c);
        }

        /// <summary>Board static sheet: where, how far and how long, then the Conditions numbers. No fax footer.</summary>
        private static void DrawAdvisory(Sheet s, in PaperContent c)
        {
            DrawHeader(s, "LEG", c.Station + 1);
            s.Line(Loc.F("REPOSITORY {0:000}>{1:000}", RepositoryNumber(c.Station), RepositoryNumber(c.Station + 1)), 28);
            s.HRule(46);
            s.Line(Leader(Loc.T("DISTANCE"), Distance(c.Meters)), 50);
            s.Line(Leader(Loc.T("ROUTE TIME"), Clock(c.Seconds)), 66);
            s.Line(Leader(Loc.T("STOP TIME"), Clock(c.StopSeconds)), 82);
            s.HRule(100);
            s.Line(Leader(Loc.T("OUTSIDE"), Temperature(c.TemperatureF)), 104);
            s.Line(Leader(Loc.T("WIND CHILL"), Percent(c.ChillPct)), 120);
            s.Line(Leader(Loc.T("BOILER DRAW"), Percent(c.DrainPct)), 136);
            s.Line(Leader(Loc.T("FAR YIELD"), Percent(c.YieldPct)), 152);
            s.Line(Leader(Loc.T("SITE RANGE"), Loc.F("+{0} M", c.SiteExtraMeters)), 168);
            int threat = Mathf.Clamp(c.Threat, 0, ThreatWords.Length - 1);
            s.Line(Leader(Loc.T("THREAT"), Loc.T(ThreatWords[threat])), 184);
            s.Line(Leader(Loc.T("REAR"), Loc.T(RearSignals[Mathf.Clamp(c.Rear, 0, RearSignals.Length - 1)])), 200);
            s.HRule(218);
            s.Centered(Loc.T(c.Rear != 0 ? "DO NOT STOP." : ThreatRemarks[threat]), 224);
        }

        private static void DrawConditionSheet(Sheet s, LegConditionSO condition, int station, int revision, bool locked)
        {
            DrawHeader(s, "CONDITION", station);
            s.Line(Loc.F("REPOSITORY {0:000}>{1:000}", RepositoryNumber(station), RepositoryNumber(station + 1)), 28);
            s.HRule(46);
            int top = 54;
            if (condition != null)
            {
                // The title on one line: double size when it fits (up to 10 letters), else the normal print.
                // Bodies are written for 7 lines under a big title, 8 under a small one.
                string title = Loc.T(condition.Title);
                int scale = title.Length * s.Font.CellWidth * 2 <= Width - 2 * Margin ? 2 : 1;
                foreach (string line in scale == 2 ? new List<string> { title } : WrapNote(title))
                {
                    s.Centered(line, top, scale);
                    top += s.Font.CellHeight * scale + 2;
                }
                s.HRule(top + 2);
                top += 10;
                foreach (string line in Loc.T(condition.Description).Split('\n'))
                {
                    if (top > FooterTop - 18) break;
                    s.Line(line, top);
                    top += 16;
                }
            }
            s.Centered(locked ? Loc.T("- FINAL -") : Loc.F("- REVISION {0} -", revision + 1), FooterTop);
        }

        // One key per block (lines joined with \n), so the translator reflows it. Max 20 columns.
        private const string BriefingGoal = "SHIFT GOAL:\nGO AS FAR DOWN THE\nLINE AS YOU CAN.\nSELL REMNANTS AT\nEVERY REPOSITORY.";
        private const string BriefingTasks = "1 TAKE COAL FROM THE\n  PLATFORM BOX.\n2 FEED THE FURNACE.\n3 HOLD E ON THE CAB\n  LEVER TO DEPART.";

        /// <summary>
        /// The first sheet of a run, in hand on spawn: the goal of the whole shift, then the steps at the first Repository;
        /// page 2 = the controls (same list as the manual's).
        /// </summary>
        private static void DrawBriefing(Sheet s, in PaperContent c, int page)
        {
            if (page > 0)
            {
                s.Centered(Loc.T("ASSIGNMENT"), 4);
                s.HRule(22, thick: true);
                DrawControls(s, $"{page + 1}/{BriefingPageCount}");
                return;
            }
            DrawHeader(s, "ASSIGNMENT", RepositoryNumber(c.Station));
            int top = 28;
            foreach (string line in Loc.T(BriefingGoal).Split('\n')) { s.Line(line, top); top += 16; }
            s.HRule(top + 2);
            top += 8;
            s.Line(Loc.F("NOW, REPOSITORY {0:000}:", RepositoryNumber(c.Station)), top);
            top += 16;
            foreach (string line in Loc.T(BriefingTasks).Split('\n')) { s.Line(line, top); top += 16; }
            s.Centered(Loc.T("LMB: NEXT PAGE"), FooterTop);
        }

        // Requisition text: one key per block (\n lines, max 20 columns). Task: {0} = count, {1} = Remnant name.
        [NoAutoStaticsCleanup]
        private static readonly string[] RequisitionTasks =
        {
            "",
            "DELIVER TO THE WELL:\n{1} x{0}\nIDENTICAL ONLY.",
            "DELIVER TO THE WELL:\nMEAT x{0}",
            "FROM FROST FIELD\nCENTERS, THIS LEG:\nANY ITEM x{0}",
            "TRAIL NOTES OF THIS\nLEG, TO THE WELL:\nSHEETS x{0}",
        };

        // [type][preset], at most 4 lines (frost: 2, under the warning).
        [NoAutoStaticsCleanup]
        private static readonly string[][] RequisitionRemarks =
        {
            new[] { "" },
            new[]
            {
                "THE INSTITUTE IS\nCOMPLETING A SET.\nNO SUBSTITUTES.",
                "ONE IS AN ACCIDENT.\nTHREE ARE A RECORD.",
                "A MATCHED SAMPLE IS\nREQUIRED FOR THE\nARCHIVE.",
            },
            new[]
            {
                "ORGANIC MATTER IS\nREQUESTED FOR STUDY.\nDO NOT ASK WHY.",
                "THE FURNACE WANTS\nIT TOO. THE\nINSTITUTE ASKED\nFIRST.",
                "BIOLOGICAL INTAKE\nIS BELOW QUOTA.\nCORRECT THIS.",
            },
            new[]
            {
                "THE COLD KEEPS\nTHINGS. FETCH THEM.",
                "LEAVE THE ICE AS\nSOON AS YOU CAN.",
                "THE LAYER IS THIN\nTHERE. BE QUICK.",
            },
            new[]
            {
                "UNLOGGED INPUT MUST\nBE FILED. LEAVE\nNONE ON THE SNOW.",
                "SOMEONE WROTE\nTHESE. THE\nINSTITUTE WILL\nREAD THEM.",
                "PAPER IS PROPERTY\nOF THE INSTITUTE.\nALL OF IT.",
            },
        };

        private const string CrewMeatWarning = "CREW MEAT: VOID!";
        private const string FrostWarning = "NOT EVERY FIELD\nHOLDS ITEMS.";

        /// <summary>One Institute task for the next leg: what, how many, bonus money and the permanent rate term.</summary>
        private static void DrawRequisition(Sheet s, in PaperContent c)
        {
            DrawHeader(s, "REQUISITION", RepositoryNumber(c.Station));
            s.Line(Loc.F("DUE: REPOSITORY {0:000}", RepositoryNumber(c.Station)), 28);
            s.HRule(46);
            int type = Mathf.Clamp((int)c.ReqType, 0, RequisitionTasks.Length - 1);
            string item = Loc.T(c.ReqItem.ToString());
            int top = 52;
            foreach (string line in Loc.F(RequisitionTasks[type], c.ReqCount, item).Split('\n')) { s.Line(line, top); top += 16; }
            if (c.ReqType == RequisitionType.Meat) s.RedLine(Loc.T(CrewMeatWarning), top);
            s.HRule(102);
            s.Line(Leader(Loc.T("BONUS"), MoneyText.Format(c.Money)), 108);
            s.Line(Leader(Loc.T("PAYOUT RATE"), Percent(c.RateTotalPct)), 124);
            s.Line(Loc.T("RATE KEPT FOR GOOD."), 140);
            s.HRule(158);
            top = 164;
            if (c.ReqType == RequisitionType.FrostCenter)
                foreach (string line in Loc.T(FrostWarning).Split('\n')) { s.Line(line, top); top += 16; }
            string[] remarks = RequisitionRemarks[type];
            foreach (string line in Loc.T(remarks[c.ReqPreset % remarks.Length]).Split('\n'))
            {
                if (top > 212) break;
                s.Line(line, top);
                top += 16;
            }
            DrawFooter(s, c);
        }

        // ─── Manual ────────────────────────────────────────────────────────────
        // Plain words for players who do not read English well: verbs first, one idea per line.

        // Max 20 columns, at most 11 lines a page.
        [NoAutoStaticsCleanup]
        private static readonly (string Title, string[] Lines)[] ManualPages =
        {
            ("YOUR TASK", new[]
            {
                "1 FIND REMNANTS:",
                "  PRICED OLD ITEMS.",
                "2 DROP THEM IN THE",
                "  WELL AT A STATION.",
                "3 WAGES BUY TOOLS.",
                "  PRICES INFLATE.",
                "  COAL DOES NOT.",
                "4 DEATH = FINE, NO",
                "  RAISE THAT LEG.",
                "5 ALL BODIES IN THE",
                "  WELL: RAISE KEPT.",
            }),
            ("THE TRAIN", new[]
            {
                "1 FURNACE: SPEED AND",
                "  HEAT. FEED IT: E",
                "  WITH FUEL IN HAND.",
                "2 COAL BURNS BEST.",
                "  JUNK BURNS TOO.",
                "3 CAB LEVER, E: MAX,",
                "  MEDIUM, SLOW, STOP",
                "4 TO DEPART, HOLD E",
                "  ON THE LEVER.",
                "5 FREE COAL WAITS AT",
                "  EVERY STATION.",
            }),
            ("OUTSIDE", new[]
            {
                "1 COLD KILLS. WARM",
                "  UP ON THE TRAIN.",
                "2 DON'T RUN LATE.",
                "  IT FOLLOWS. ONLY",
                "  THE TRAIN IS SAFE.",
                "3 BRING A HOOK.",
                "4 ATTACK FROM ABOVE?",
                "  CROUCH OR DODGE.",
                "5 THE DEAD RETURN AT",
                "  THE NEXT STATION.",
                "6 HEAVY = SLOWER.",
            }),
        };

        [NoAutoStaticsCleanup]
        private static readonly (string Action, string Key)[] ManualControls =
        {
            ("MOVE", "WASD"),
            ("RUN", "SHIFT"),
            ("JUMP", "SPACE"),
            ("CROUCH", "C"),
            ("TAKE / USE", "E"),
            ("USE ITEM", "LMB"),
            ("ALT ACTION", "RMB/Q"),
            ("SWITCH", "WHEEL/Z/X"),
            ("DROP / THROW", "G"),
            ("MUTE MIC", "V"),
            ("MENU / BACK", "TAB"),
        };

        private static void DrawManual(Sheet s, int page)
        {
            s.Centered(Loc.T("CONTRIBUTOR MANUAL"), 4);
            s.HRule(22, thick: true);

            int top = 48;
            string number = $"{page + 1}/{ManualPageCount}";
            if (page < ManualPages.Length)
            {
                s.Line(Spread(Loc.T(ManualPages[page].Title), number), 28);
                // One key per page: the lines joined with \n, so the translator reflows the whole page.
                foreach (string line in Loc.T(string.Join("\n", ManualPages[page].Lines)).Split('\n')) { s.Line(line, top); top += 16; }
                s.Centered(Loc.T("LMB: NEXT PAGE"), FooterTop);
            }
            else DrawControls(s, number);
        }

        /// <summary>The controls page under a title rule: the manual's last page and the assignment sheet's second.</summary>
        private static void DrawControls(Sheet s, string number)
        {
            s.Line(Spread(Loc.T("CONTROLS"), number), 28);
            int top = 48;
            foreach (var (action, key) in ManualControls) { s.Line(Leader(Loc.T(action), Loc.T(key)), top); top += 16; }
            s.Centered(Loc.T("LMB: PUT IT AWAY"), FooterTop);
        }

        // ─── Personal card ─────────────────────────────────────────────────────
        // The menu card, cut to what a 20-column sheet holds: name, hair swatch, MAX (longest distance, the public number,
        // red like the menu's headlines) and the main numbers. Left out: days worked (only used for PER DAY) and max money per shift.

        // Same rounding as the menu card (StatsText.Km): down to 0.1 km.
        private static string Km(float meters) =>
            Loc.F("{0} KM", (Mathf.Floor(meters / 100f) / 10f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));

        private static void DrawCard(Sheet s, in PaperContent c)
        {
            s.Centered(Loc.T("CONTRIBUTOR CARD"), 4);
            s.HRule(22, thick: true);
            string name = c.CardName.ToString().ToUpperInvariant();
            s.Line(name.Length > Columns ? name[..Columns] : name, 32);
            s.Line(Loc.T("HAIR"), 52);
            if (c.CardHair >= 0 && c.CardHair < HairPalette.Count)
                s.Swatch(new RectInt(Margin + 5 * 8, 52, Width - 2 * Margin - 5 * 8, 12), HairPalette.ColorOf((byte)c.CardHair));
            s.HRule(74);

            int shifts = Mathf.Max(0, c.CardShifts);
            float average = shifts > 0 ? c.CardMeters / (float)shifts : 0f;
            s.RedLine(Leader(Loc.T("MAX"), Km(c.CardBestMeters)), 82);
            s.Line(Leader(Loc.T("AVERAGE"), Km(average)), 98);
            s.Line(Leader(Loc.T("TOTAL"), Km(c.CardMeters)), 114);
            s.Line(Leader(Loc.T("SHIFTS"), shifts.ToString()), 130);
            s.Line(Leader(Loc.T("LONGEST"), c.CardLongestDays == 1 ? Loc.T("1 DAY") : Loc.F("{0} DAYS", c.CardLongestDays)), 146);
            s.HRule(166);
            int perDay = c.CardDays > 0 ? Mathf.FloorToInt(c.CardMoney / (float)c.CardDays) : 0;
            s.Line(Leader(Loc.T("PER DAY"), MoneyText.Format(perDay)), 174);
            s.Line(Leader(Loc.T("PAID"), MoneyText.Format(c.CardMoney)), 190);
            s.Centered(Loc.T("- PERSONAL -"), FooterTop + 6);
        }

        // ─── Ghost note ────────────────────────────────────────────────────────
        // A dead contributor's handwritten text, fed through the fax: the machine heads it and won't log a sender.

        /// <summary>Hard cap on a note's characters (line breaks count).</summary>
        public const int NoteMaxChars = 200;
        /// <summary>UTF-8 budget of PaperContent.NoteText (FixedString512Bytes holds 510); Cyrillic is 2 bytes a letter.</summary>
        public const int NoteMaxBytes = 500;
        /// <summary>Body lines that fit between the header rule and the footer.</summary>
        public const int NoteMaxLines = 12;
        public const int NoteColumns = Columns;
        private const int NoteTop = 30;
        private const int NoteLineStep = 16;

        private static void DrawNote(Sheet s, in PaperContent c)
        {
            s.Centered(Loc.T("UNLOGGED INPUT"), 4);
            s.HRule(22, thick: true);
            // Notes travel in English and are translated here (landmark notes have ru rows; player notes stay as typed).
            List<string> lines = WrapNote(Loc.T(c.NoteText.ToString()));
            for (int i = 0; i < lines.Count && i < NoteMaxLines; i++) s.Line(lines[i], NoteTop + i * NoteLineStep);
            s.Centered(Loc.T("- NO SENDER -"), FooterTop);
        }

        /// <summary>
        /// Keeps what a note may hold: printable ASCII and line breaks (the fax font has no other letters), at most
        /// <see cref="NoteMaxChars"/> characters and <see cref="NoteMaxLines"/> wrapped lines. Used by the editor for every
        /// keystroke and by the server on the received text.
        /// </summary>
        public static string SanitizeNote(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new System.Text.StringBuilder(Mathf.Min(text.Length, NoteMaxChars));
            foreach (char raw in text)
            {
                char c = raw == '\r' ? '\n' : raw;
                if (c != '\n' && !IsNoteChar(c)) continue;
                sb.Append(c);
                if (!NoteFits(sb.ToString()))
                {
                    sb.Length--;
                    break;
                }
            }
            return sb.ToString();
        }

        /// <summary>Characters the baked paper font has: printable ASCII, Cyrillic, and the few punctuation marks Russian text needs.</summary>
        public static bool IsNoteChar(char c) =>
            (c >= ' ' && c <= '~') || (c >= 'А' && c <= 'я') || c == 'Ё' || c == 'ё'
            || c == '№' || c == '«' || c == '»' || c == '—';

        /// <summary>True when the text fits a sheet as is (the editor refuses keystrokes that would not).</summary>
        public static bool NoteFits(string text) =>
            text.Length <= NoteMaxChars
            && System.Text.Encoding.UTF8.GetByteCount(text) <= NoteMaxBytes
            && WrapNote(text).Count <= NoteMaxLines;

        /// <summary>Word wrap to <see cref="NoteColumns"/>: breaks at spaces, splits words longer than a line.</summary>
        public static List<string> WrapNote(string text)
        {
            var lines = new List<string>();
            foreach (string paragraph in (text ?? string.Empty).Split('\n'))
            {
                var line = new System.Text.StringBuilder(Columns);
                foreach (string word in paragraph.Split(' '))
                {
                    string rest = word;
                    if (line.Length > 0 && line.Length + 1 + rest.Length > Columns)
                    {
                        lines.Add(line.ToString());
                        line.Clear();
                    }
                    else if (line.Length > 0) line.Append(' ');

                    while (rest.Length > Columns)
                    {
                        if (line.Length > 0) { lines.Add(line.ToString()); line.Clear(); }
                        lines.Add(rest[..Columns]);
                        rest = rest[Columns..];
                    }
                    line.Append(rest);
                }
                lines.Add(line.ToString());
            }
            return lines;
        }

        private static void DrawFooter(Sheet s, in PaperContent c) =>
            s.Centered(Loc.F("- SHEET {0:0000} -", c.JobId % 10000), FooterTop);

        private static void DrawDoodle(Sheet s, in PaperContent c)
        {
            if (c.Doodle < 0)
            {
                DrawWord(s, DoodleWords[Mathf.Clamp(~c.Doodle, 0, DoodleWords.Length - 1)]);
                return;
            }

            int index = Mathf.Clamp(c.Doodle, 0, DoodleSymbols.Length);
            char symbol = index < DoodleSymbols.Length ? DoodleSymbols[index] : '\0';
            if (symbol != '\0' && s.Font.TryGetInkBounds(symbol, out RectInt ink)) s.BigGlyph(symbol, ink);
            else s.Star();
        }

        private static void DrawWord(Sheet s, string word)
        {
            string[] lines = Loc.T(word).Split(' ');
            int longest = 1;
            foreach (string line in lines) longest = Mathf.Max(longest, line.Length);

            int cellW = s.Font.CellWidth, cellH = s.Font.CellHeight;
            int scale = Mathf.Clamp(Mathf.Min((Width - 2 * Margin) / (longest * cellW), (Height - 4 * Margin) / (lines.Length * cellH)), 1, 7);
            int top = (Height - lines.Length * cellH * scale) / 2;
            for (int i = 0; i < lines.Length; i++) s.Centered(lines[i], top + i * cellH * scale, scale);
        }

        /// <summary>
        /// One line of paper-font print on a plate (the Route Advisory title): <paramref name="columns"/> cells wide plus
        /// a 2 px border, text centered, point filtered. Callers destroy the texture.
        /// </summary>
        public static Texture2D RenderLabel(string text, PaperFontSO font, int columns, Color32 plate, Color32 ink)
        {
            int cw = font.CellWidth, ch = font.CellHeight;
            int width = columns * cw + 4, height = ch + 4;
            var pixels = new Color32[width * height];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = plate;
            if (text.Length > columns) text = text[..columns];
            int left = 2 + (columns - text.Length) * cw / 2;
            for (int i = 0; i < text.Length; i++)
            {
                char c = font.Has(text[i]) ? text[i] : '?';
                if (c == ' ') continue;
                for (int gy = 0; gy < ch; gy++)
                for (int gx = 0; gx < cw; gx++)
                    if (font.Pixel(c, gx, gy)) pixels[(height - 1 - (2 + gy)) * width + left + i * cw + gx] = ink;
            }
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false, linear: false)
            {
                name = $"Label_{text}",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                anisoLevel = 0,
            };
            texture.SetPixels32(pixels);
            texture.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return texture;
        }

        // ─── Formatting ────────────────────────────────────────────────────────

        private static string Leader(string label, string value)
        {
            int dots = Mathf.Max(1, Columns - label.Length - value.Length - 2);
            return $"{label} {new string('.', dots)} {value}";
        }

        private static string Spread(string left, string right) =>
            left + new string(' ', Mathf.Max(1, Columns - left.Length - right.Length)) + right;

        private static string Clock(int seconds)
        {
            seconds = Mathf.Max(0, seconds);
            return seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60:00}:{seconds % 60:00}";
        }

        private static string Percent(int value) => value > 0 ? $"+{value}%" : value < 0 ? $"-{-value}%" : "0%";

        private static string Distance(int meters) => meters < 1000 ? Loc.F("{0} M", meters) : Loc.F("{0:0.0} KM", meters / 1000f);

        // ─── Raster ────────────────────────────────────────────────────────────

        /// <summary>Ink coverage, top-down rows, plus the pen.</summary>
        private sealed class Sheet
        {
            public readonly PaperFontSO Font;
            public readonly bool[] Ink = new bool[Width * Height];
            /// <summary>Pixels printed in the red ink (a subset of <see cref="Ink"/>).</summary>
            public readonly bool[] Red = new bool[Width * Height];
            private bool _redPen;
            private readonly int _seed;
            private RectInt _swatch;
            private Color32 _swatchColor;
            private bool _hasSwatch;

            public Sheet(PaperFontSO font, int seed)
            {
                Font = font;
                _seed = seed;
            }

            public void Line(string text, int top, int scale = 1) => Text(text, Margin + Jitter(top), top, scale);

            /// <summary>A line in the red ink: warnings that must not be missed.</summary>
            public void RedLine(string text, int top)
            {
                _redPen = true;
                Line(text, top);
                _redPen = false;
            }

            public void Centered(string text, int top, int scale = 1) =>
                Text(text, (Width - text.Length * Font.CellWidth * scale) / 2 + Jitter(top), top, scale);

            /// <summary>A framed block of real color (the only non-ink print): inked frame now, colored inside after composing.</summary>
            public void Swatch(RectInt rect, Color32 color)
            {
                Block(rect.x, rect.y, rect.width, 1);
                Block(rect.x, rect.yMax - 1, rect.width, 1);
                Block(rect.x, rect.y, 1, rect.height);
                Block(rect.xMax - 1, rect.y, 1, rect.height);
                _swatch = new RectInt(rect.x + 2, rect.y + 2, rect.width - 4, rect.height - 4);
                _swatchColor = color;
                _hasSwatch = true;
            }

            public void PaintSwatch(Color32[] pixels)
            {
                if (!_hasSwatch) return;
                for (int y = _swatch.y; y < _swatch.yMax; y++)
                for (int x = _swatch.x; x < _swatch.xMax; x++)
                    pixels[(Height - 1 - y) * Width + x] = _swatchColor;
            }

            /// <summary>A printed rule across the text column: 1 px, or a 1-gap-1 double rule.</summary>
            public void HRule(int top, bool thick = false)
            {
                int width = Columns * Font.CellWidth;
                Block(Margin, top, width, 1);
                if (thick) Block(Margin, top + 2, width, 1);
            }

            /// <summary>A feed hiccup: each printed line lands up to a pixel off.</summary>
            private int Jitter(int top) => (int)(Hash(_seed, top, 7) % 3) - 1;

            private void Text(string text, int left, int top, int scale)
            {
                for (int i = 0; i < text.Length; i++)
                {
                    char c = Font.Has(text[i]) ? text[i] : '?';
                    if (c == ' ') continue;
                    Glyph(c, new RectInt(0, 0, Font.CellWidth, Font.CellHeight), left + i * Font.CellWidth * scale, top, scale);
                }
            }

            /// <summary>One symbol blown up to fill the sheet, its ink box centered.</summary>
            public void BigGlyph(char c, RectInt ink)
            {
                int scale = Mathf.Max(1, Mathf.Min((Width - 4 * Margin) / ink.width, (Height - 6 * Margin) / ink.height));
                int left = (Width - ink.width * scale) / 2;
                int top = (Height - ink.height * scale) / 2;
                Glyph(c, ink, left, top, scale);
            }

            private void Glyph(char c, RectInt cell, int left, int top, int scale)
            {
                for (int gy = 0; gy < cell.height; gy++)
                for (int gx = 0; gx < cell.width; gx++)
                {
                    if (!Font.Pixel(c, cell.x + gx, cell.y + gy)) continue;
                    Block(left + gx * scale, top + gy * scale, scale);
                }
            }

            /// <summary>Five-point star on an 8 px grid, so it reads as the same chunky print as the font.</summary>
            public void Star()
            {
                const int cell = 8;
                Vector2 center = new(Width * 0.5f, Height * 0.5f);
                const float outer = Width * 0.42f, inner = outer * 0.41f;
                var points = new Vector2[10];
                for (int i = 0; i < 10; i++)
                {
                    float angle = Mathf.PI * 0.5f + i * Mathf.PI / 5f;
                    float radius = i % 2 == 0 ? outer : inner;
                    points[i] = center + new Vector2(Mathf.Cos(angle), -Mathf.Sin(angle)) * radius;
                }

                for (int y = 0; y < Height; y += cell)
                for (int x = 0; x < Width; x += cell)
                    if (Inside(points, new Vector2(x + cell * 0.5f, y + cell * 0.5f))) Block(x, y, cell);
            }

            private static bool Inside(Vector2[] polygon, Vector2 p)
            {
                bool inside = false;
                for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
                {
                    Vector2 a = polygon[i], b = polygon[j];
                    if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
                }
                return inside;
            }

            private void Block(int left, int top, int size) => Block(left, top, size, size);

            private void Block(int left, int top, int width, int height)
            {
                for (int y = Mathf.Max(0, top); y < Mathf.Min(Height, top + height); y++)
                for (int x = Mathf.Max(0, left); x < Mathf.Min(Width, left + width); x++)
                {
                    Ink[y * Width + x] = true;
                    if (_redPen) Red[y * Width + x] = true;
                }
            }
        }

        private static Color32[] Compose(bool[] ink, int seed, Color32 paper, Color32 inkColor, float inkStrength, bool frost, bool[] red = null)
        {
            var pixels = new Color32[Width * Height];

            // Half the sheets get a worn print head: a thin band where the toner barely takes.
            bool worn = (Hash(seed, 1, 1) & 1) == 0;
            int bandTop = Margin * 3 + (int)(Hash(seed, 2, 2) % (Height - Margin * 6));
            int bandHeight = 2 + (int)(Hash(seed, 3, 3) % 3);

            for (int y = 0; y < Height; y++)
            {
                bool inBand = worn && y >= bandTop && y < bandTop + bandHeight;
                for (int x = 0; x < Width; x++)
                {
                    float grain = Hash01(seed, x, y) - 0.5f;
                    Color32 color = Shade(paper, grain * 10f);
                    if (ink[y * Width + x])
                    {
                        float dropout = Hash01(seed ^ 0x5bd1e995, x, y);
                        float strength = dropout < (inBand ? 0.65f : 0.06f) ? 0.45f : 1f;
                        Color32 pen = red != null && red[y * Width + x] ? RedInkColor : inkColor;
                        color = Color32.Lerp(color, Shade(pen, grain * 14f), strength * inkStrength);
                    }
                    if (frost) color = Frost(color, seed, x, y);
                    // Texture rows run bottom-up; the sheet is drawn top-down.
                    pixels[(Height - 1 - y) * Width + x] = color;
                }
            }
            return pixels;
        }

        private static readonly Color32 FrostColor = new(232, 242, 252, 255);

        /// <summary>Rime grown in from the corners and edges: dense speckle where it starts, thinning toward the middle.</summary>
        private static Color32 Frost(Color32 color, int seed, int x, int y)
        {
            float cx = Mathf.Min(x, Width - 1 - x) / (float)Width, cy = Mathf.Min(y, Height - 1 - y) / (float)Height;
            float corner = Mathf.Sqrt(cx * cx + cy * cy);
            float edge = Mathf.Min(cx, cy);
            // Coarse 4 px cells make the crystals read as clumps at 270p, not as noise.
            float clump = Hash01(seed ^ 0x2f6b, x / 4, y / 4);
            float reach = 0.16f + 0.12f * clump;
            float amount = Mathf.Clamp01(1f - corner / reach) + Mathf.Clamp01(1f - edge / 0.05f) * 0.6f;
            float speck = Hash01(seed ^ 0x6d2b79f5, x, y);
            if (speck > amount) return color;
            return Color32.Lerp(color, FrostColor, 0.55f + 0.4f * amount);
        }

        private static Color32 Shade(Color32 c, float delta) => new(
            (byte)Mathf.Clamp(c.r + delta, 0f, 255f), (byte)Mathf.Clamp(c.g + delta, 0f, 255f), (byte)Mathf.Clamp(c.b + delta, 0f, 255f), 255);

        private static uint Hash(uint a)
        {
            a ^= a >> 16; a *= 0x7feb352d;
            a ^= a >> 15; a *= 0x846ca68b;
            a ^= a >> 16;
            return a;
        }

        private static uint Hash(int seed, int x, int y) => Hash((uint)seed ^ Hash((uint)x * 0x9E3779B1u ^ Hash((uint)y + 0x632BE5ABu)));

        private static float Hash01(int seed, int x, int y) => (Hash(seed, x, y) & 0xFFFFFF) / 16777216f;
    }
}
