(function () {
  'use strict';

  const apiRoot = window.ApiClient && typeof window.ApiClient.getUrl === 'function'
    ? window.ApiClient.getUrl('/Webshare/api')
    : new URL('./api', window.location.href).pathname;
  const statusElement = document.getElementById('status');
  const resultsElement = document.getElementById('results');
  const downloadsElement = document.getElementById('downloads');
  const activePollers = new Set();

  function token() {
    if (window.ApiClient && typeof window.ApiClient.accessToken === 'function') return window.ApiClient.accessToken();
    try {
      const credentials = JSON.parse(localStorage.getItem('jellyfin_credentials') || '{}');
      const servers = credentials.Servers || credentials.servers || [];
      const matching = servers.find(server => server.AccessToken || server.accessToken);
      return matching && (matching.AccessToken || matching.accessToken);
    } catch (_) { return null; }
  }

  async function api(path, options) {
    const accessToken = token();
    if (!accessToken) throw new Error('Could not find your Jellyfin login token. Open this page from the Jellyfin Web client and sign in again.');
    const authHeader = 'MediaBrowser Token="' + accessToken + '", Client="Jellyfin Webshare", Device="Browser", DeviceId="jellyfin-webshare-ui", Version="0.1.0.0"';
    const headers = Object.assign({ 'Authorization': authHeader, 'X-Emby-Token': accessToken }, options && options.headers || {});
    if (options && options.body) headers['Content-Type'] = 'application/json';
    const response = await fetch(apiRoot + path, Object.assign({}, options || {}, { headers }));
    if (!response.ok) {
      let payload = {};
      try { payload = await response.json(); } catch (_) { }
      throw new Error(payload.error || response.statusText || ('HTTP ' + response.status));
    }
    if (response.status === 204) return null;
    return response.json();
  }

  function field(item, lower, upper) { return item[lower] !== undefined ? item[lower] : item[upper]; }
  function setStatus(message, failed) {
    statusElement.textContent = message;
    statusElement.classList.toggle('error', Boolean(failed));
  }
  function formatSize(size) {
    if (!Number.isFinite(Number(size)) || Number(size) <= 0) return 'Size unavailable';
    const units = ['B', 'KB', 'MB', 'GB', 'TB'];
    let value = Number(size), index = 0;
    while (value >= 1024 && index < units.length - 1) { value /= 1024; index++; }
    return value.toFixed(index === 0 ? 0 : 1) + ' ' + units[index];
  }

  function normalizeItem(item) {
    return {
      ident: field(item, 'ident', 'Ident'),
      name: field(item, 'name', 'Name'),
      size: field(item, 'size', 'Size') || 0,
      image: field(item, 'image', 'Image') || null,
      isPasswordProtected: field(item, 'isPasswordProtected', 'IsPasswordProtected') || false
    };
  }

  function makeCard(item) {
    const card = document.createElement('article');
    card.className = 'card';
    if (item.image) {
      const image = document.createElement('img');
      image.loading = 'lazy';
      image.src = /^https?:\/\//i.test(item.image) ? item.image : 'https://webshare.cz' + (item.image.startsWith('/') ? '' : '/') + item.image;
      image.alt = '';
      card.appendChild(image);
    }
    const title = document.createElement('h3');
    title.textContent = item.name || 'Unknown file';
    const details = document.createElement('div');
    details.className = 'muted';
    details.textContent = formatSize(item.size) + (item.isPasswordProtected ? ' · Password protected' : '');
    const actions = document.createElement('div');
    actions.className = 'card-actions';
    const downloadButton = document.createElement('button');
    downloadButton.type = 'button';
    downloadButton.textContent = 'Download to library';
    downloadButton.addEventListener('click', () => startDownload(item, downloadButton));
    actions.appendChild(downloadButton);
    card.append(title, details, actions);
    return card;
  }

  function showEmpty(target, message) {
    target.replaceChildren();
    const empty = document.createElement('div');
    empty.className = 'empty';
    empty.textContent = message;
    target.appendChild(empty);
  }

  async function search(query, offset) {
    setStatus('Searching Webshare.');
    try {
      const result = await api('/search', {
        method: 'POST',
        body: JSON.stringify({ Query: query, Sort: document.getElementById('sort').value, Limit: 30, Offset: offset || 0 })
      });
      resultsElement.replaceChildren();
      const files = field(result, 'files', 'Files') || [];
      if (files.length === 0) showEmpty(resultsElement, 'No results found.');
      files.map(normalizeItem).forEach(item => resultsElement.appendChild(makeCard(item)));
      setStatus((field(result, 'total', 'Total') || 0) + ' results found.');
    } catch (error) {
      showEmpty(resultsElement, 'Search failed.');
      setStatus(error.message, true);
    }
  }

  function isActive(job) {
    const state = field(job, 'state', 'State');
    return state === 'Queued' || state === 'Downloading' || state === 'Indexing';
  }

  function renderJob(job) {
    const id = field(job, 'jobId', 'JobId');
    const row = document.createElement('div');
    row.className = 'job';
    const name = document.createElement('strong');
    name.textContent = field(job, 'name', 'Name') || 'Webshare download';
    const state = field(job, 'state', 'State');
    const downloaded = Number(field(job, 'bytesDownloaded', 'BytesDownloaded') || 0);
    const total = Number(field(job, 'totalBytes', 'TotalBytes') || 0);
    const details = document.createElement('div');
    details.className = 'muted';
    details.textContent = state === 'Downloading'
      ? 'Downloading: ' + formatSize(downloaded) + (total > 0 ? ' of ' + formatSize(total) : '')
      : (state === 'Indexing' ? 'Download complete. Waiting for Jellyfin to index the file.' : state);
    row.append(name, details);

    if (state === 'Downloading') {
      const progress = document.createElement('progress');
      if (total > 0) { progress.max = total; progress.value = Math.min(downloaded, total); }
      row.appendChild(progress);
    }
    if (state === 'Failed') {
      const error = document.createElement('div');
      error.className = 'error';
      error.textContent = field(job, 'error', 'Error') || 'The download failed.';
      row.appendChild(error);
    }
    if (state === 'Completed') {
      const itemId = field(job, 'libraryItemId', 'LibraryItemId');
      if (itemId) {
        const link = document.createElement('a');
        link.textContent = 'Open in library';
        const webUrl = window.ApiClient && typeof window.ApiClient.getUrl === 'function'
          ? window.ApiClient.getUrl('/web/index.html')
          : '../web/index.html';
        link.href = webUrl + '#!/details?id=' + encodeURIComponent(itemId);
        row.appendChild(link);
      } else {
        const note = document.createElement('div');
        note.className = 'muted';
        note.textContent = 'Downloaded. Jellyfin has not indexed it yet; check that the download folder is included in a library.';
        row.appendChild(note);
      }
    }
    if (state === 'Queued' || state === 'Downloading') {
      const cancel = document.createElement('button');
      cancel.type = 'button';
      cancel.textContent = 'Cancel';
      cancel.addEventListener('click', async () => {
        cancel.disabled = true;
        try { await api('/download/' + encodeURIComponent(id), { method: 'DELETE' }); await refreshJob(id); }
        catch (error) { setStatus('Could not cancel download: ' + error.message, true); }
      });
      row.appendChild(cancel);
    }
    return row;
  }

  function updateJob(job) {
    const id = field(job, 'jobId', 'JobId');
    const existing = downloadsElement.querySelector('[data-job-id="' + id + '"]');
    const row = renderJob(job);
    row.dataset.jobId = id;
    if (existing) existing.replaceWith(row);
    else downloadsElement.prepend(row);
  }

  async function refreshJob(id) {
    const job = await api('/download/' + encodeURIComponent(id));
    updateJob(job);
    return job;
  }

  function pollJob(id) {
    if (activePollers.has(id)) return;
    activePollers.add(id);
    (async () => {
      try {
        let job;
        do {
          await new Promise(resolve => window.setTimeout(resolve, 2000));
          job = await refreshJob(id);
        } while (isActive(job));
      } catch (error) {
        setStatus('Could not update download progress: ' + error.message, true);
      } finally { activePollers.delete(id); }
    })();
  }

  async function startDownload(item, button) {
    button.disabled = true;
    const request = { Ident: item.ident, Name: item.name, Size: Number(item.size) || 0 };
    setStatus('Starting download: ' + item.name);
    try {
      const result = await api('/download', { method: 'POST', body: JSON.stringify(request) });
      const id = field(result, 'jobId', 'JobId');
      const job = await refreshJob(id);
      if (isActive(job)) pollJob(id);
      setStatus('Download queued: ' + item.name);
    } catch (error) {
      setStatus('Could not start download: ' + error.message, true);
      button.disabled = false;
    }
  }

  async function loadDownloads() {
    const jobs = await api('/downloads');
    downloadsElement.replaceChildren();
    if (!jobs.length) showEmpty(downloadsElement, 'No recent downloads.');
    jobs.forEach(job => {
      updateJob(job);
      if (isActive(job)) pollJob(field(job, 'jobId', 'JobId'));
    });
  }

  document.getElementById('searchForm').addEventListener('submit', event => {
    event.preventDefault();
    const query = document.getElementById('query').value.trim();
    if (query) search(query, 0);
  });

  document.getElementById('backToJellyfin').addEventListener('click', () => {
    const webHome = window.ApiClient && typeof window.ApiClient.getUrl === 'function'
      ? window.ApiClient.getUrl('/web/index.html')
      : new URL('../web/', window.location.href).toString();
    window.location.href = webHome;
  });

  document.getElementById('openSettings').addEventListener('click', () => {
    const webHome = window.ApiClient && typeof window.ApiClient.getUrl === 'function'
      ? window.ApiClient.getUrl('/web/index.html')
      : new URL('../web/index.html', window.location.href).toString();
    window.location.href = webHome + '#!/configurationpage?name=' + encodeURIComponent('websharesettings');
  });

  loadDownloads().then(() => setStatus('Ready. Search Webshare and download files to your Jellyfin library.'))
    .catch(error => setStatus(error.message, true));
})();
