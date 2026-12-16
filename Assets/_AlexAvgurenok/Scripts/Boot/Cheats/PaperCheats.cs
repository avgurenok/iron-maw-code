using Avgurenok.API;
using Avgurenok.Gameplay;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>The locomotive printer: print any sheet now, clear the litter. Host only.</summary>
    public class PaperCheats : CheatModule
    {
        public override string Title => "Paper";

        /// <summary>Queues a sheet of <paramref name="kind"/> on the printer as if its trigger had fired.</summary>
        public void Print(PaperKind kind)
        {
            if (!Gate(nameof(Print)) || !TryPrinter(nameof(Print), out PaperPrinter printer)) return;
            printer.Server_Print(kind);
            Log($"queued {kind}");
        }

        /// <summary>Despawns every sheet that nobody holds.</summary>
        public void Clear()
        {
            if (!Gate(nameof(Clear))) return;
            PaperSheet.Server_TrimLitter(0);
            Log("sheets cleared");
        }

        public override string Status()
        {
            int sheets = Object.FindObjectsByType<PaperSheet>().Length;
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry) || !registry.TryGetFirst(out PaperPrinter printer))
                return sheets > 0 ? $"sheets={sheets}, no printer" : string.Empty;
            string queue = IsServer ? $" queued={printer.Server_QueueLength}" : string.Empty;
            return $"sheets={sheets} busy={printer.IsBusy}{queue}";
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "report", "print the leg report for the current station", () => Print(PaperKind.LegReport));
            Command(console, "dispatch", "print the dispatch for the next leg", () => Print(PaperKind.Dispatch));
            Command(console, "doodle", "print a doodle (symbol or rude word)", () => Print(PaperKind.Doodle));
            Command(console, "requisition", "issue and print a new requisition for the next leg", () => Print(PaperKind.Requisition));
            Command(console, "briefing", "print the run assignment sheet", () => Print(PaperKind.Briefing));
            Command(console, "clear", "despawn every sheet nobody holds", Clear);
        }

        private bool TryPrinter(string command, out PaperPrinter printer)
        {
            printer = null;
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out printer) && printer != null)
                return true;
            Refuse(command, "no printer (locomotive not spawned?)");
            return false;
        }
    }
}
