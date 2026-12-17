// SS Download Manager (SSDM) extension — background service worker.
// Original code. Talks only to the SSDM desktop app on 127.0.0.1:48765.
'use strict';

const SSDM_ENDPOINT = 'http://127.0.0.1:48765';
const api = typeof browser !== 'undefined' ? browser : chrome;

// Per-tab sniffed media streams: tabId -> Map(url -> {url, label, at})
const tabStreams = new Map();

const ITAG_QUALITY = {
  18: '360p MP4', 22: '720p MP4', 37: '1080p MP4', 38: '3072p MP4',
  133: '240p video', 134: '360p video', 135: '480p video', 136: '720p video',
  137: '1080p video', 140: 'audio M4A', 160: '144p video', 242: '240p video',
  243: '360p video', 244: '480p video', 247: '720p video', 248: '1080p video',
  249: 'audio WebM', 250: 'audio WebM', 251: 'audio WebM', 278: '144p video',
  298: '720p60 video', 299: '1080p60 video', 302: '720p60 video', 303: '1080p60 video',
  308: '1440p60 video', 313: '2160p video', 315: '2160p60 video'
};

function qualityLabel(url) {
  try {
    const u = new URL(url);
    const itag = u.searchParams.get('itag');
    if (itag && ITAG_QUALITY[itag]) return ITAG_QUALITY[itag];
    if (/\.m3u8(\?|$)/i.test(url)) return 'HLS stream (.m3u8)';
    if (/\.mpd(\?|$)/i.test(url)) return 'DASH stream (.mpd)';
    const height = u.searchParams.get('height') || u.searchParams.get('h');
    if (height) return height + 'p';
    if (/\.mp4(\?|$)/i.test(url)) return 'MP4 video';
    if (/\.webm(\?|$)/i.test(url)) return 'WebM video';
    if (/\.(mp3|m4a|aac|ogg)(\?|$)/i.test(url)) return 'Audio';
    if (u.hostname.includes('fbcdn')) return 'Facebook video';
    if (u.hostname.includes('googlevideo')) return 'Video stream';
  } catch (e) { /* ignore */ }
  return 'Media file';
}

function isMediaUrl(url) {
  return /\.(mp4|webm|m4v|mov|mkv|mp3|m4a|aac|ogg|m3u8|mpd)(\?|#|$)/i.test(url) ||
    /googlevideo\.com\/videoplayback/i.test(url) ||
    (/fbcdn\.net/i.test(url) && /\.(mp4|m3u8)/i.test(url));
}

function rememberStream(tabId, url) {
  if (tabId < 0 || !isMediaUrl(url)) return;
  if (!tabStreams.has(tabId)) tabStreams.set(tabId, new Map());
  const streams = tabStreams.get(tabId);
  // Deduplicate by URL without volatile range parameters.
  const key = url.replace(/([?&])(range|rn|rbuf)=[^&]*/g, '$1');
  if (!streams.has(key)) {
    streams.set(key, { url, label: qualityLabel(url), at: Date.now() });
    if (streams.size > 60) {
      const oldest = [...streams.entries()].sort((a, b) => a[1].at - b[1].at)[0][0];
      streams.delete(oldest);
    }
  }
}

if (api.webRequest && api.webRequest.onBeforeRequest) {
  api.webRequest.onBeforeRequest.addListener(
    (details) => { rememberStream(details.tabId, details.url); },
    { urls: ['<all_urls>'] }
  );
}

api.tabs.onRemoved.addListener((tabId) => tabStreams.delete(tabId));
api.tabs.onUpdated.addListener((tabId, changeInfo) => {
  if (changeInfo.url) tabStreams.delete(tabId); // SPA/full navigation: fresh list
});

async function cookiesFor(url) {
  try {
    const cookies = await api.cookies.getAll({ url });
    if (!cookies || cookies.length === 0) return undefined;
    return cookies.map((c) => `${c.name}=${c.value}`).join('; ');
  } catch (e) {
    return undefined;
  }
}

async function sendToSsdm(url, referer, filename) {
  const cookies = await cookiesFor(url);
  const response = await fetch(SSDM_ENDPOINT + '/add', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ url, referer, filename, cookies })
  });
  if (!response.ok) throw new Error('SSDM returned ' + response.status);
  return true;
}

function fileNameFromUrl(url) {
  try {
    const name = decodeURIComponent(new URL(url).pathname.split('/').pop() || '');
    return name || undefined;
  } catch (e) {
    return undefined;
  }
}

// Context menus
api.runtime.onInstalled.addListener(() => {
  api.contextMenus.create({
    id: 'ssdm-link',
    title: 'Download with SSDM',
    contexts: ['link', 'video', 'audio']
  });
  api.contextMenus.create({
    id: 'ssdm-page-media',
    title: 'Download this video with SSDM',
    contexts: ['page', 'video']
  });
  api.contextMenus.create({
    id: 'ssdm-all-links',
    title: 'Download all links with SSDM',
    contexts: ['page']
  });
});

api.contextMenus.onClicked.addListener(async (info, tab) => {
  try {
    if (info.menuItemId === 'ssdm-link') {
      const url = info.linkUrl || info.srcUrl;
      if (url) await sendToSsdm(url, info.pageUrl, fileNameFromUrl(url));
    } else if (info.menuItemId === 'ssdm-page-media') {
      const streams = [...(tabStreams.get(tab.id)?.values() || [])];
      const url = info.srcUrl || (streams.length ? streams[streams.length - 1].url : null);
      if (url) await sendToSsdm(url, info.pageUrl, fileNameFromUrl(url));
    } else if (info.menuItemId === 'ssdm-all-links') {
      const response = await api.tabs.sendMessage(tab.id, { type: 'ssdm-collect-links' });
      const links = (response && response.links) || [];
      for (const link of links.slice(0, 100)) {
        await sendToSsdm(link, info.pageUrl, fileNameFromUrl(link));
      }
    }
  } catch (e) {
    // SSDM desktop app not running — the popup explains how to start it.
    console.warn('SSDM:', e.message);
  }
});

// Messages from content script and popup
api.runtime.onMessage.addListener((message, sender, sendResponse) => {
  (async () => {
    try {
      if (message.type === 'ssdm-get-streams') {
        const tabId = message.tabId ?? sender.tab?.id;
        const streams = [...(tabStreams.get(tabId)?.values() || [])]
          .sort((a, b) => b.at - a.at);
        sendResponse({ streams });
      } else if (message.type === 'ssdm-download') {
        await sendToSsdm(message.url, message.referer, message.filename || fileNameFromUrl(message.url));
        sendResponse({ ok: true });
      } else if (message.type === 'ssdm-ping') {
        const response = await fetch(SSDM_ENDPOINT + '/ping');
        sendResponse({ ok: response.ok });
      } else {
        sendResponse({ ok: false, error: 'unknown message' });
      }
    } catch (e) {
      sendResponse({ ok: false, error: e.message });
    }
  })();
  return true; // async response
});
