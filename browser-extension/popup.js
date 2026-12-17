'use strict';
const api = typeof browser !== 'undefined' ? browser : chrome;

const statusEl = document.getElementById('status');
const streamsEl = document.getElementById('streams');
const showButtonEl = document.getElementById('showButton');
const disableSiteEl = document.getElementById('disableSite');

let currentTab = null;

async function init() {
  const [tab] = await api.tabs.query({ active: true, currentWindow: true });
  currentTab = tab;

  try {
    const ping = await api.runtime.sendMessage({ type: 'ssdm-ping' });
    if (ping && ping.ok) {
      statusEl.textContent = '✔ Connected to SS Download Manager';
      statusEl.className = 'ok';
    } else {
      throw new Error('not connected');
    }
  } catch (e) {
    statusEl.textContent = 'SSDM app is not running. Open SS Download Manager on your PC first.';
    statusEl.className = 'bad';
  }

  const settings = await api.storage.sync.get({ showVideoButton: true, disabledSites: [] });
  showButtonEl.checked = settings.showVideoButton !== false;
  let host = '';
  try { host = new URL(tab.url).hostname; } catch (e) { /* ignore */ }
  disableSiteEl.checked = (settings.disabledSites || []).includes(host);

  showButtonEl.addEventListener('change', () =>
    api.storage.sync.set({ showVideoButton: showButtonEl.checked }));
  disableSiteEl.addEventListener('change', async () => {
    const current = await api.storage.sync.get({ disabledSites: [] });
    const sites = new Set(current.disabledSites || []);
    if (disableSiteEl.checked) sites.add(host); else sites.delete(host);
    api.storage.sync.set({ disabledSites: [...sites] });
  });

  await loadStreams(tab);
}

async function loadStreams(tab) {
  const byUrl = new Map();
  try {
    const sniffed = await api.runtime.sendMessage({ type: 'ssdm-get-streams', tabId: tab.id });
    for (const s of (sniffed && sniffed.streams) || []) byUrl.set(s.url, s);
  } catch (e) { /* ignore */ }
  try {
    const page = await api.tabs.sendMessage(tab.id, { type: 'ssdm-page-media' });
    for (const s of (page && page.streams) || []) {
      if (!byUrl.has(s.url)) byUrl.set(s.url, s);
    }
  } catch (e) { /* content script not on this page */ }

  const streams = [...byUrl.values()];
  streamsEl.innerHTML = '';
  if (streams.length === 0) {
    streamsEl.innerHTML = '<div class="empty">No media found yet. Play the video for a few seconds, then reopen this popup.</div>';
    return;
  }
  for (const stream of streams.slice(0, 15)) {
    const row = document.createElement('div');
    row.className = 'stream';
    const label = document.createElement('span');
    label.textContent = stream.label || 'Media file';
    label.title = stream.url;
    const button = document.createElement('button');
    button.className = 'dl';
    button.textContent = 'Download';
    button.addEventListener('click', async () => {
      button.textContent = 'Sending…';
      try {
        const response = await api.runtime.sendMessage({
          type: 'ssdm-download',
          url: stream.url,
          referer: tab.url
        });
        button.textContent = response && response.ok ? '✔ Started' : 'App not running';
      } catch (e) {
        button.textContent = 'App not running';
      }
    });
    row.append(label, button);
    streamsEl.appendChild(row);
  }
}

init();
