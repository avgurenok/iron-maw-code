// 🐞 Browser console entry point for cheats (Development Build only — the C# side never calls
// this in release). After it runs, the DevTools console accepts:
//   cheat("help")
//   cheat("train.rush; persecutor.off")
// Every command goes through CheatManager.Run; the result is printed by Debug.Log.
mergeInto(LibraryManager.library, {
  IronMaw_InstallCheatConsole: function (gameObjectPtr) {
    var target = UTF8ToString(gameObjectPtr);
    window.cheat = function (command) {
      var send = typeof SendMessage === 'function' ? SendMessage : Module.SendMessage;
      send(target, 'Run', String(command === undefined ? 'help' : command));
    };
    console.log('[Cheats] Browser console ready: cheat("help")');
  }
});
