// SS Download Manager (SSDM) — content script.
// Shows a floating "Download" button over HTML5 videos (including
// youtube.com and facebook.com, whose players replace <video> elements
// during SPA navigation). Original code; no page layout is changed —
// the button is a fixed-position overlay that follows the video.
'use strict';

(function () {
  const api = typeof browser !== 'undefined' ? browser : chrome;
  const host = location.hostname;
  let enabled = true;
  let siteDisabled = false;

  function refreshSettings() {
    try {
      api.storage.sync.get({ showVideoButton: true, disabledSites: [] }, (settings) => {
        enabled = settings.showVideoButton !== false;
        siteDisabled = (settings.disabledSites || []).some(
          (d) => host === d || host.endsWith('.' + d));
        if (!enabled || siteDisabled) hideButton();
      });
    } catch (e) { /* storage unavailable */ }
  }
  refreshSettings();
  if (api.storage && api.storage.onChanged) {
    api.storage.onChanged.addListener(refreshSettings);
  }

  // ---- Overlay button ----------------------------------------------------
  const button = document.createElement('button');
  button.textContent = '⬇ Download with SSDM';
  button.setAttribute('data-ssdm', 'video-button');
  Object.assign(button.style, {
    position: 'fixed',
    zIndex: '2147483647',
    display: 'none',
    padding: '7px 14px',
    border: 'none',
    borderRadius: '999px',
    background: 'linear-gradient(135deg,#0096aa,#005adc)',
    color: '#fff',
    font: '600 13px system-ui, sans-serif',
    cursor: 'pointer',
    boxShadow: '0 4px 16px rgba(0,0,0,.35)',
    opacity: '0.95'
  });

  const panel = document.createElement('div');
  panel.setAttribute('data-ssdm', 'stream-panel');
  Object.assign(panel.style, {
    position: 'fixed',
    zIndex: '2147483647',
    display: 'none',
    minWidth: '240px',
    maxWidth: '340px',
    maxHeight: '300px',
    overflowY: 'auto',
    background: '#16222e',
    color: '#fff',
    borderRadius: '12px',
    padding: '10px',
    font: '13px system-ui, sans-serif',
    boxShadow: '0 8px 28px rgba(0,0,0,.45)'
  });

  let currentVideo = null;
  let hideTimer = null;

  function ensureAttached() {
    const parent = document.fullscreenElement || document.body;
    if (!parent) return;
    if (button.parentNode !== parent) parent.appendChild(button);
    if (panel.parentNode !== parent) parent.appendChild(panel);
  }

  function positionButton() {
    if (!currentVideo || !document.contains(currentVideo)) { hideButton(); return; }
    const rect = currentVideo.getBoundingClientRect();
    if (rect.width < 160 || rect.height < 90 || rect.bottom < 0 || rect.top > innerHeight) {
      button.style.display = 'none';
      return;
    }
    ensureAttached();
    button.style.display = 'block';
    button.style.top = Math.max(8, rect.top + 12) + 'px';
    button.style.left = Math.max(8, rect.right - button.offsetWidth - 12) + 'px';
    if (panel.style.display === 'block') {
      panel.style.top = (parseFloat(button.style.top) + 42) + 'px';
      panel.style.left = Math.max(8, rect.right - panel.offsetWidth - 12) + 'px';
    }
  }

  function showFor(video) {
    if (!enabled || siteDisabled) return;
    currentVideo = video;
    clearTimeout(hideTimer);
    positionButton();
  }

  function hideButton() {
    button.style.display = 'none';
    panel.style.display = 'none';
    currentVideo = null;
  }

  function scheduleHide() {
    clearTimeout(hideTimer);
    hideTimer = setTimeout(() => {
      if (!button.matches(':hover') && !panel.matches(':hover')) hideButton();
    }, 600);
  }

  function attachToVideo(video) {
    if (video.dataset.ssdmWatched) return;
    video.dataset.ssdmWatched = '1';
    video.addEventListener('mouseenter', () => showFor(video));
    video.addEventListener('mousemove', () => showFor(video));
    video.addEventListener('mouseleave', scheduleHide);
    video.addEventListener('play', () => showFor(video));
  }

  function scanVideos() {
    document.querySelectorAll('video').forEach(attachToVideo);
  }

  // YouTube/Facebook swap <video> elements without reloading the page:
  // watch DOM mutations and SPA URL changes, then re-scan.
  const observer = new MutationObserver(() => scanVideos());
  function startObserver() {
    if (document.body) {
      observer.observe(document.body, { childList: true, subtree: true });
      scanVideos();
    } else {
      setTimeout(startObserver, 300);
    }
  }
  startObserver();

  let lastUrl = location.href;
  setInterval(() => {
    if (location.href !== lastUrl) {
      lastUrl = location.href;
      hideButton();
      scanVideos();
    }
    if (currentVideo) positionButton();
  }, 700);

  addEventListener('scroll', () => { if (currentVideo) positionButton(); }, { passive: true });
  addEventListener('resize', () => { if (currentVideo) positionButton(); });
  document.addEventListener('fullscreenchange', () => {
    ensureAttached();
    if (currentVideo) positionButton();
  });
  button.addEventListener('mouseenter', () => clearTimeout(hideTimer));
  button.addEventListener('mouseleave', scheduleHide);
  panel.addEventListener('mouseleave', scheduleHide);

  // ---- Stream choices ------------------------------------------------------

  function directVideoSources() {
    const sources = [];
    if (currentVideo) {
      const src = currentVideo.currentSrc || currentVideo.src;
      if (src && !src.startsWith('blob:')) sources.push({ url: src, label: 'Video file' });
      currentVideo.querySelectorAll('source').forEach((s) => {
        if (s.src && !s.src.startsWith('blob:')) sources.push({ url: s.src, label: 'Video source' });
      });
    }
    document.querySelectorAll('video[src], audio[src], source[src]').forEach((el) => {
      if (el.src && !el.src.startsWith('blob:') &&
          /\.(mp4|webm|m4v|mov|mp3|m4a|m3u8)(\?|#|$)/i.test(el.src)) {
        sources.push({ url: el.src, label: 'Media on page' });
      }
    });
    return sources;
  }

  async function collectStreams() {
    const byUrl = new Map();
    for (const s of directVideoSources()) byUrl.set(s.url, s);
    try {
      const response = await api.runtime.sendMessage({ type: 'ssdm-get-streams' });
      for (const s of (response && response.streams) || []) {
        if (!byUrl.has(s.url)) byUrl.set(s.url, s);
      }
    } catch (e) { /* background unavailable */ }
    return [...byUrl.values()];
  }

  function fileNameFor(url, label) {
    try {
      const name = decodeURIComponent(new URL(url).pathname.split('/').pop() || '');
      if (name && /\.[a-z0-9]{2,5}$/i.test(name)) return name;
    } catch (e) { /* ignore */ }
    const title = (document.title || 'video').replace(/[\\/:*?"<>|]/g, '').trim().slice(0, 80);
    return (title || 'video') + (label.includes('HLS') ? '.m3u8' : '.mp4');
  }

  async function downloadStream(stream) {
    panel.innerHTML = '<div style="padding:6px">Sending to SSDM…</div>';
    try {
      const response = await api.runtime.sendMessage({
        type: 'ssdm-download',
        url: stream.url,
        referer: location.href,
        filename: fileNameFor(stream.url, stream.label || '')
      });
      panel.innerHTML = response && response.ok
        ? '<div style="padding:6px">✔ Download started in SSDM</div>'
        : '<div style="padding:6px">SSDM app is not running. Open SS Download Manager, then try again.</div>';
    } catch (e) {
      panel.innerHTML = '<div style="padding:6px">SSDM app is not running. Open SS Download Manager, then try again.</div>';
    }
    setTimeout(hideButton, 2200);
  }

  button.addEventListener('click', async (event) => {
    event.preventDefault();
    event.stopPropagation();
    ensureAttached();
    panel.style.display = 'block';
    panel.innerHTML = '<div style="padding:6px">Looking for video streams…</div>';
    positionButton();
    const streams = await collectStreams();
    panel.innerHTML = '';
    const heading = document.createElement('div');
    heading.textContent = streams.length ? 'Download with SSDM' : 'No downloadable stream found yet — play the video for a few seconds, then try again.';
    Object.assign(heading.style, { fontWeight: '700', padding: '4px 6px 8px' });
    panel.appendChild(heading);
    for (const stream of streams.slice(0, 12)) {
      const item = document.createElement('button');
      item.textContent = '⬇ ' + (stream.label || 'Media file');
      Object.assign(item.style, {
        display: 'block', width: '100%', textAlign: 'left',
        padding: '8px 10px', margin: '2px 0', border: 'none',
        borderRadius: '8px', background: '#22364a', color: '#fff',
        font: '13px system-ui, sans-serif', cursor: 'pointer'
      });
      item.addEventListener('mouseenter', () => { item.style.background = '#2c4a66'; });
      item.addEventListener('mouseleave', () => { item.style.background = '#22364a'; });
      item.addEventListener('click', () => downloadStream(stream));
      panel.appendChild(item);
    }
    positionButton();
  });

  // ---- Messages from background/popup --------------------------------------

  api.runtime.onMessage.addListener((message, sender, sendResponse) => {
    if (message.type === 'ssdm-collect-links') {
      const links = [...document.querySelectorAll('a[href]')]
        .map((a) => a.href)
        .filter((href) => /^https?:/i.test(href) &&
          /\.(zip|rar|7z|tar|gz|pdf|doc|docx|xls|xlsx|ppt|pptx|mp3|wav|flac|mp4|mkv|avi|mov|webm|exe|msi|apk|iso|epub)(\?|#|$)/i.test(href));
      sendResponse({ links: [...new Set(links)] });
    } else if (message.type === 'ssdm-page-media') {
      collectStreams().then((streams) => sendResponse({ streams }));
      return true;
    }
  });
})();
