using Avgurenok.API;
using Avgurenok.Gameplay;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>Crew money, the altar payout rate and the station shop (host only).</summary>
    public class EconomyCheats : CheatModule
    {
        public override string Title => "Economy";

        /// <summary>Forces the Remnant payout coefficient, %.</summary>
        public void SetRate(int percent)
        {
            if (!Gate(nameof(SetRate)) || !TryGet(out RemnantPayoutRate rate)) return;
            rate.Server_SetPercent(percent, "cheat");
            Log($"Payout rate {RemnantPayoutRate.Format(rate.Percent)}");
        }

        /// <summary>Adds money to the crew wallet.</summary>
        public void AddMoney(int amount)
        {
            if (!Gate(nameof(AddMoney)) || !TryGet(out MoneyWallet wallet)) return;
            wallet.Server_Add(amount, "cheat");
            Log($"Balance {wallet.Balance}");
        }

        /// <summary>Puts the current station's goods back and resets its dispenser prices.</summary>
        public void Restock()
        {
            if (!Gate(nameof(Restock)) || !TryGet(out StationShop shop)) return;
            shop.Server_CheatRestock();
            Log("Shop restocked");
        }

        /// <summary>Fills the current station's free coal box again.</summary>
        public void RefillCoal()
        {
            if (!Gate(nameof(RefillCoal)) || !TryGet(out StationShop shop)) return;
            shop.Server_CheatRefillCoal();
            Log("Coal box refilled");
        }

        /// <summary>Fills the live requisition at once (bonus money + permanent rate).</summary>
        public void FillRequisition()
        {
            if (!Gate(nameof(FillRequisition)) || !TryGet(out RequisitionDirector director)) return;
            if (!director.Server_CheatFill(director.transform.position)) Refuse(nameof(FillRequisition), "no open requisition");
            else Log($"Filled {director.Server_Active}");
        }

        public override string Status()
        {
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return string.Empty;
            string balance = registry.TryGetFirst(out MoneyWallet wallet) ? wallet.Balance.ToString() : "-";
            string rate = registry.TryGetFirst(out RemnantPayoutRate r) ? RemnantPayoutRate.Format(r.Percent) : "-";
            string req = registry.TryGetFirst(out RequisitionDirector d) && d.IsServer
                ? $" req={d.Server_Active} {d.Server_Progress}/{d.Server_Active.Count}{(d.Server_Filled ? " FILLED" : "")}" : "";
            return $"money={balance} rate={rate}{req}";
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "rate", "<percent>", "force the Remnant payout rate", a => { SetRate(a.Int(0)); return null; });
            Command(console, "add", "<money>", "add money to the crew wallet", a => { AddMoney(a.Int(0, 100)); return null; });
            Command(console, "restock", "", "put the station shop's goods back, reset dispenser prices", _ => { Restock(); return null; });
            Command(console, "reqfill", "", "fill the live requisition (bonus money + permanent rate)", _ => { FillRequisition(); return null; });
            Command(console, "coal","", "fill the station's free coal box again", _ => { RefillCoal(); return null; });
        }

        private bool TryGet<T>(out T component) where T : IRuntimable
        {
            component = default;
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out component)) return true;
            Refuse(nameof(TryGet), $"no {typeof(T).Name} spawned");
            return false;
        }
    }
}
