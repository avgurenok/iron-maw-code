// Points the GameAnalytics JS SDK (GameAnalytics.jspre, same scope) at our Cloudflare relay
// (Tools/LogRelay, /g/ route): api.gameanalytics.com is unreachable from some networks.
var IronMawStatsRoute = {
  IronMawStats_Route: function (baseUrlPtr) {
    var base = UTF8ToString(baseUrlPtr).replace(/\/+$/, '');
    try {
      var api = gameanalytics.http.GAHTTPApi.instance;
      api.baseUrl = base + '/' + api.version;
      api.remoteConfigsBaseUrl = base + '/remote_configs/' + api.remoteConfigsVersion;
      return 1;
    } catch (e) {
      console.error('[IronMawStatsRoute] Could not reroute the statistics SDK: ' + e);
      return 0;
    }
  },
};
mergeInto(LibraryManager.library, IronMawStatsRoute);
