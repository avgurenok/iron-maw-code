// 🌐 Keeps the Unity main loop alive while the browser tab is hidden.
//
// Unity's web player drives its frame loop with requestAnimationFrame, which browsers stop
// completely in hidden tabs. No frames means no Unity Transport updates: Relay keep-alives stop,
// and after DisconnectTimeoutMS the host drops every client (or a client drops from the host).
// While the tab is hidden, we switch the loop to setTimeout. Browsers throttle that to about 1 Hz
// instead of stopping it. Chrome's harsher 1-per-minute throttling doesn't apply to pages that
// are playing audio. When the tab is visible again, we restore the timing Unity had set.
mergeInto(LibraryManager.library, {
  IronMaw_InstallBackgroundTicking__deps: ['emscripten_set_main_loop_timing', 'emscripten_get_main_loop_timing'],
  IronMaw_InstallBackgroundTicking: function (hiddenIntervalMs) {
    if (Module.ironMawBackgroundTicking) return;

    var state = { saved: false, mode: 1, value: 1, buf: _malloc(8) };
    Module.ironMawBackgroundTicking = state;

    document.addEventListener('visibilitychange', function () {
      if (document.hidden) {
        if (state.saved) return;
        _emscripten_get_main_loop_timing(state.buf, state.buf + 4);
        state.mode = HEAP32[state.buf >> 2];
        state.value = HEAP32[(state.buf >> 2) + 1];
        state.saved = true;
        _emscripten_set_main_loop_timing(0 /* EM_TIMING_SETTIMEOUT */, hiddenIntervalMs);
      } else if (state.saved) {
        state.saved = false;
        _emscripten_set_main_loop_timing(state.mode, state.value);
      }
    });
  }
});
