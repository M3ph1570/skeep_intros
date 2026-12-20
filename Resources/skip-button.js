(function () {
  if (window.__nativeIntroSkipperLoaded) {
    return;
  }
  window.__nativeIntroSkipperLoaded = true;

  var currentItemId = null;
  var intro = null;
  var settings = { autoSkipMode: 'button', skipKey: 's' };
  var skippedFor = null;
  var button = null;

  function apiUrl(path) {
    if (window.ApiClient && ApiClient.getUrl) {
      return ApiClient.getUrl(path);
    }
    return '/' + path;
  }

  function authHeaders() {
    var headers = { Accept: 'application/json' };
    if (window.ApiClient && ApiClient.accessToken) {
      headers['X-Emby-Token'] = ApiClient.accessToken();
    }
    return headers;
  }

  function rememberItem(url) {
    if (!url) {
      return;
    }
    var match = String(url).match(/\/(?:Items|Videos|Audio)\/([0-9a-fA-F-]{32,36})\/PlaybackInfo/i)
      || String(url).match(/[?&](?:ItemId|itemId|id)=([0-9a-fA-F-]{32,36})/);
    if (match) {
      loadIntro(match[1]);
    }
  }

  var originalFetch = window.fetch;
  if (originalFetch) {
    window.fetch = function () {
      var input = arguments[0];
      var url = typeof input === 'string' ? input : (input && input.url);
      rememberItem(url);
      return originalFetch.apply(this, arguments);
    };
  }

  var originalOpen = XMLHttpRequest.prototype.open;
  XMLHttpRequest.prototype.open = function (method, url) {
    rememberItem(url);
    return originalOpen.apply(this, arguments);
  };

  function loadIntro(itemId) {
    if (!itemId || itemId === currentItemId) {
      return;
    }
    currentItemId = itemId;
    intro = null;
    skippedFor = null;
    hideButton();
    fetch(apiUrl('NativeIntroSkipper/ClientSettings'), { headers: authHeaders() })
      .then(function (response) { return response.ok ? response.json() : settings; })
      .then(function (data) { settings = data || settings; })
      .catch(function () {});
    fetch(apiUrl('NativeIntroSkipper/Episode/' + itemId), { headers: authHeaders() })
      .then(function (response) { return response.ok ? response.json() : null; })
      .then(function (data) {
        if (data && typeof data.introStart === 'number' && typeof data.introEnd === 'number') {
          intro = data;
        }
      })
      .catch(function () {});
  }

  function videoElement() {
    return document.querySelector('.htmlvideoplayer video, video');
  }

  function ensureButton() {
    if (button) {
      return button;
    }
    button = document.createElement('button');
    button.type = 'button';
    button.className = 'raised button-submit emby-button native-intro-skipper-button';
    button.textContent = 'Skip Intro';
    button.style.cssText = 'position:fixed;right:2rem;bottom:6rem;z-index:10000;display:none;';
    button.addEventListener('click', skipIntro);
    document.body.appendChild(button);
    return button;
  }

  function hideButton() {
    if (button) {
      button.style.display = 'none';
    }
  }

  function skipIntro() {
    var video = videoElement();
    if (!video || !intro) {
      return;
    }
    video.currentTime = intro.introEnd;
    skippedFor = currentItemId;
    hideButton();
  }

  function tick() {
    var video = videoElement();
    if (!video || !intro || video.paused) {
      hideButton();
      return;
    }
    var time = video.currentTime;
    var inside = time >= intro.introStart && time < intro.introEnd;
    if (!inside) {
      hideButton();
      return;
    }
    if (settings.autoSkipMode === 'autoskip' && skippedFor !== currentItemId) {
      skipIntro();
      return;
    }
    ensureButton().style.display = 'inline-flex';
  }

  document.addEventListener('keydown', function (event) {
    if (!intro || !button || button.style.display === 'none') {
      return;
    }
    var key = (settings.skipKey || 's').toLowerCase();
    if (event.key === 'Enter' || event.key.toLowerCase() === key) {
      skipIntro();
    }
  });

  setInterval(tick, 400);
})();
