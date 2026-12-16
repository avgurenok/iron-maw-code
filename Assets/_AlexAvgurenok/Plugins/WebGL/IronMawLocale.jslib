// Browser language preferences, comma separated ("en-US,en,ru"), for first-run language detection.
mergeInto(LibraryManager.library, {
  IronMaw_GetBrowserLanguages: function () {
    var list = [];
    try {
      if (navigator.languages && navigator.languages.length) list = Array.prototype.slice.call(navigator.languages);
      else if (navigator.language) list = [navigator.language];
      else if (navigator.userLanguage) list = [navigator.userLanguage];
    } catch (e) {
      console.warn('[Locale] Could not read browser languages: ' + e);
    }
    var text = list.join(',');
    var size = lengthBytesUTF8(text) + 1;
    var buffer = _malloc(size);
    stringToUTF8(text, buffer, size);
    return buffer;
  }
});
