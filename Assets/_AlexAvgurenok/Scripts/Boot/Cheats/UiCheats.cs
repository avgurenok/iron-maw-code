using Avgurenok.API;
using Avgurenok.UI;
using Cysharp.Threading.Tasks;
using System;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>
    /// Menu navigation for playtests: leave Game for MainMenu (the pause LEAVE path) and open any menu sheet by
    /// name, as its button would. Local to this machine; works on clients too (a client leaves alone, the host
    /// ends the session for everyone, exactly like the pause button).
    /// </summary>
    [Serializable]
    public class UiCheats : CheatModule
    {
        public override string Title => "UI";

        private static readonly string[] MainMenuSheets =
            { "settings", "wardrobe", "hair", "list", "joincode", "password", "name", "consent", "mic", "signin", "signup" };
        private static readonly string[] PauseSheets = { "pause", "settings", "leave" };

        public override string Status()
        {
            if (TryMainMenu(out MainMenuUIHost menu))
                return $"main menu, top={TopName(menu.Menu.Stack.Top)}";
            return TryPause(out PauseMenuController pause) ? pause.Dev_Describe() : "no menu UI";
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "menu", "", "leave Game for MainMenu like pause LEAVE (host: ends the session for everyone)",
                _ => LeaveToMenu());
            Command(console, "open", "[sheet]",
                $"open a menu sheet as its button would; MainMenu: {string.Join("|", MainMenuSheets)}; Game: {string.Join("|", PauseSheets)} (no arg: list)",
                a => Open(a.String(0, string.Empty)));
            Command(console, "close", "", "close the top menu sheet (Game: the pause menu when at its root)", _ => Close());
        }

        /// <summary>Same path as the pause menu's confirmed LEAVE (PauseMenuFlowCoordinator).</summary>
        public string LeaveToMenu()
        {
            const string command = "menu";
            if (!Gate(command, requireServer: false)) return null;
            if (TryMainMenu(out _))
            {
                Refuse(command, "already in the main menu.");
                return null;
            }
            if (!TryPause(out PauseMenuController pause))
            {
                Refuse(command, "no Game UI (Game not loaded yet?).");
                return null;
            }
            if (!pause.Dev_Leave())
            {
                Refuse(command, "already leaving.");
                return null;
            }
            Log("Leaving to MainMenu.");
            return "leaving to MainMenu...";
        }

        public string Open(string sheet)
        {
            const string command = "open";
            if (!Gate(command, requireServer: false)) return null;
            sheet = sheet.Trim().ToLowerInvariant();

            if (TryMainMenu(out MainMenuUIHost menu))
            {
                if (sheet.Length == 0) return "main menu sheets: " + string.Join(", ", MainMenuSheets);
                if (sheet == "list") return OpenLobbyList(command);
                if (sheet == "wardrobe")
                {
                    if (!menu.Menu.Stack.IsInRoot) menu.Menu.Stack.ReturnToRoot();
                    menu.OpenWardrobe();
                    return Status();
                }
                UIPanel panel = MainMenuPanel(menu.Panels, sheet);
                if (panel == null)
                {
                    Refuse(command, $"unknown main menu sheet '{sheet}' ({string.Join(", ", MainMenuSheets)}).");
                    return null;
                }
                menu.Menu.Open(panel);
                return Status();
            }

            if (TryPause(out PauseMenuController pause))
            {
                if (sheet.Length == 0) return "pause sheets: " + string.Join(", ", PauseSheets);
                if (Array.IndexOf(PauseSheets, sheet) < 0)
                {
                    Refuse(command, $"unknown pause sheet '{sheet}' ({string.Join(", ", PauseSheets)}).");
                    return null;
                }
                if (!pause.Dev_Open(sheet))
                {
                    Refuse(command, "the pause menu refused (intro fade or leaving).");
                    return null;
                }
                return pause.Dev_Describe();
            }

            Refuse(command, "no menu UI in this scene.");
            return null;
        }

        public string Close()
        {
            const string command = "close";
            if (!Gate(command, requireServer: false)) return null;
            if (TryMainMenu(out MainMenuUIHost menu))
            {
                menu.Menu.Stack.Back();
                return Status();
            }
            if (TryPause(out PauseMenuController pause))
            {
                pause.Dev_Close();
                return pause.Dev_Describe();
            }
            Refuse(command, "no menu UI in this scene.");
            return null;
        }

        // FIND A CREW: the real flow (wait slip + one refresh), so the list is filled.
        private string OpenLobbyList(string command)
        {
            if (DevLaunchSettingsSO.BootedOffline)
            {
                Refuse(command, "booted with Offline Netcode: no lobbies to list.");
                return null;
            }
            Bootstrapper boot = UnityEngine.Object.FindAnyObjectByType<Bootstrapper>();
            GameFlow.LobbyFlowCoordinator flow = boot != null ? boot.LobbyFlow : null;
            if (flow == null)
            {
                Refuse(command, "no LobbyFlowCoordinator (Bootstrapper missing or failed).");
                return null;
            }
            flow.DevOpenLobbyListAsync().Forget(ex => Debug.LogException(ex));
            return "opening the crew list...";
        }

        private static UIPanel MainMenuPanel(MainMenuPanels p, string sheet) => sheet switch
        {
            "settings" => p.Settings,
            "hair" => p.HairColor,
            "joincode" => p.JoinCodeEntryPanel,
            "password" => p.HostPasswordEntryPanel,
            "name" => p.NameEntry,
            "consent" => p.AnalyticsConsent,
            "mic" => p.MicNotice,
            "signin" => p.SignIn,
            "signup" => p.SignUp,
            _ => null,
        };

        private static bool TryMainMenu(out MainMenuUIHost host)
        {
            host = null;
            return ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out host)
                                                                            && host != null && host.Menu != null;
        }

        private static bool TryPause(out PauseMenuController pause)
        {
            pause = null;
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry) || !registry.TryGetFirst(out GameUIHost host) || host == null)
                return false;
            pause = host.PauseMenu;
            return pause != null;
        }

        private static string TopName(UIPanel panel) => panel != null ? panel.name : "none";
    }
}
