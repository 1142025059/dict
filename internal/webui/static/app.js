const state = { source: 'auto', busy: false, apiKey: '', models: [], timer: null };
const $ = (id) => document.getElementById(id);

function authHeaders(extra = {}) {
  return state.apiKey ? { ...extra, Authorization: `Bearer ${state.apiKey}` } : extra;
}

async function api(path, opts = {}) {
  const headers = authHeaders(opts.body ? { 'Content-Type': 'application/json' } : {});
  const res = await fetch(path, { ...opts, headers, cache: 'no-store' });
  const data = await res.json().catch(() => ({}));
  if (!res.ok) {
    if (res.status === 401) showNotice('访问密钥无效或未填写，请点击右上角“访问设置”。', true);
    throw new Error(data.error || `请求失败 (HTTP ${res.status})`);
  }
  return data;
}

function showNotice(msg, isError = false) {
  const el = $('globalNotice');
  if (!msg) { el.classList.add('hidden'); return; }
  el.textContent = msg;
  el.classList.toggle('error', isError);
  el.classList.remove('hidden');
}

function fmtMB(bytes) { return `${(bytes / 1048576).toFixed(1)} MB`; }

function renderStatus(data) {
  const eng = data.engine || {};
  const badge = $('engineBadge');
  badge.className = 'badge ' + (eng.available ? 'ok' : 'warn');
  badge.textContent = eng.available ? '本地推理就绪' : '推理启动 / 连接中';

  state.models = data.models || [];
  for (const m of state.models) {
    const card = document.querySelector(`.model-card[data-model="${m.direction}"]`);
    if (!card) continue;
    const pill = card.querySelector('[data-role="state"]');
    const bar = card.querySelector('[data-role="bar"]');
    const bytes = card.querySelector('[data-role="bytes"]');
    const btn = card.querySelector('button');
    card.querySelector('[data-role="desc"]').textContent = m.display_name;
    pill.className = 'status-pill';
    if (m.downloading) {
      const pct = Math.max(0, Math.min(100, Math.round((m.progress || 0) * 100)));
      pill.textContent = `下载中 ${pct}%`; pill.classList.add('loading');
      bar.style.width = `${pct}%`; bytes.textContent = `${fmtMB(m.downloaded_bytes || 0)} / ${fmtMB(m.total_bytes)}`;
      btn.disabled = true; btn.textContent = '正在下载…';
    } else if (m.installed || m.state === 'done') {
      pill.textContent = '已安装'; pill.classList.add('ready'); bar.style.width = '100%';
      bytes.textContent = fmtMB(m.total_bytes); btn.disabled = true; btn.textContent = '已安装';
    } else if (m.state === 'error') {
      pill.textContent = '下载失败'; pill.classList.add('error');
      btn.disabled = false; btn.textContent = '重试下载';
      showNotice(m.error || '模型下载失败', true);
    } else {
      pill.textContent = '未安装'; bar.style.width = '0%'; bytes.textContent = `约 ${fmtMB(m.total_bytes)}`;
      btn.disabled = false; btn.textContent = '下载 / 安装模型';
    }
    const loaded = (eng.loaded_models || []).includes(m.direction);
    card.querySelector('[data-role="loaded"]').textContent = loaded ? '已驻留内存（热态）' : '未加载到内存';
  }

  const rt = data.runtime || {};
  $('runtimeMode').textContent = eng.mode === 'local' ? 'Go HTTP + 本地常驻 Worker' : 'Go 网关 + 远程推理池';
  $('workerRSS').textContent = eng.worker_rss_mb ? `${eng.worker_rss_mb.toFixed(1)} MB` : (rt.worker?.state === 'starting' ? '正在启动…' : '—');
  $('loadedModels').textContent = (eng.loaded_models || []).length ? eng.loaded_models.join(', ') : '无';
  const active = (eng.endpoints || []).reduce((n, e) => n + (e.in_flight || 0), 0);
  $('inFlight').textContent = `${active} 个执行中`;
}

async function refreshStatus() {
  try {
    const data = await api('/api/v1/status');
    renderStatus(data);
  } catch (err) {
    $('engineBadge').className = 'badge warn'; $('engineBadge').textContent = '网关不可达';
  }
}

async function translate() {
  const text = $('inputText').value.trim();
  if (!text || state.busy) return;
  state.busy = true;
  $('translateBtn').disabled = true;
  const btnOriginal = $('translateBtn').innerHTML;
  $('translateBtn').textContent = '处理中…';
  $('actionHint').textContent = '正在推理；若首次下载模型（约 160 MB/语言），可在下方查看进度。';
  const started = performance.now();
  try {
    const res = await api('/api/v1/translate', {
      method: 'POST',
      body: JSON.stringify({ text, source: state.source, target: 'zh' })
    });
    $('outputText').textContent = res.text;
    $('outputText').classList.remove('empty');
    $('metrics').innerHTML = '';
    const labels = [[`方向 ${res.direction}`], [`端到端 ${res.total_ms} ms`], [`推理累计 ${res.inference_ms} ms`], [`排队累计 ${res.queue_ms} ms`]];    for (const [label] of labels) { const s = document.createElement('span'); s.textContent = label; $('metrics').appendChild(s); }
    showNotice('');
  } catch (err) {
    showNotice(err.message, true);
    $('actionHint').textContent = `耗时 ${Math.round(performance.now() - started)} ms · 出错`;
  } finally {
    state.busy = false;
    $('translateBtn').disabled = false;
    $('translateBtn').innerHTML = btnOriginal;
    if (!showErrorHint()) $('actionHint').textContent = '快捷键：Ctrl + Enter · 段落换行会保留';
    refreshStatus();
  }
}

function showErrorHint() { return !$('globalNotice').classList.contains('hidden'); }

for (const btn of document.querySelectorAll('.seg')) {
  btn.addEventListener('click', () => {
    document.querySelectorAll('.seg').forEach(b => b.classList.remove('active'));
    btn.classList.add('active'); state.source = btn.dataset.source;
    $('sourceLabel').textContent = state.source === 'ja' ? '日文原文' : state.source === 'en' ? '英文原文' : '原文（自动识别）';
  });
}

$('inputText').addEventListener('input', () => { $('charCount').textContent = `${$('inputText').value.length} 字`; });
$('inputText').addEventListener('keydown', e => { if ((e.ctrlKey || e.metaKey) && e.key === 'Enter') { e.preventDefault(); translate(); } });
$('translateBtn').addEventListener('click', translate);
$('clearBtn').addEventListener('click', () => { $('inputText').value = ''; $('outputText').textContent = '译文会显示在这里'; $('outputText').classList.add('empty'); $('metrics').innerHTML = ''; $('charCount').textContent = '0 字'; $('inputText').focus(); });
$('copyBtn').addEventListener('click', async () => {
  if ($('outputText').classList.contains('empty')) return;
  try { await navigator.clipboard.writeText($('outputText').textContent); $('copyBtn').textContent = '已复制'; setTimeout(() => $('copyBtn').textContent = '复制译文', 1200); } catch { showNotice('浏览器未允许自动复制，请手动选中译文复制。', true); }
});
for (const chip of document.querySelectorAll('.chip')) {
  chip.addEventListener('click', () => {
    const ja = chip.dataset.sample === 'ja';
    $('inputText').value = ja ? 'このツールは日本語と英語を中国語に翻訳します。明日の会議は午前十時から始まります。' : 'This lightweight tool translates Japanese and English into Chinese offline. The user interface starts quickly and does not upload any text.';
    $('inputText').dispatchEvent(new Event('input'));
    document.querySelector(`.seg[data-source="${ja ? 'ja' : 'en'}"]`).click();
  });
}
for (const btn of document.querySelectorAll('[data-download]')) {
  btn.addEventListener('click', async () => {
    try { await api('/api/v1/models/download', { method: 'POST', body: JSON.stringify({ direction: btn.dataset.download }) }); showNotice('模型下载任务已开始，请稍候。'); setTimeout(refreshStatus, 300); }
    catch (err) { showNotice(err.message, true); }
  });
}
$('unloadBtn').addEventListener('click', async () => { try { await api('/api/v1/models/unload', { method: 'POST', body: '{}' }); await refreshStatus(); } catch (err) { showNotice(err.message, true); } });

$('settingsBtn').addEventListener('click', () => { $('apiKeyInput').value = state.apiKey; $('settingsDialog').showModal(); });
$('saveKeyBtn').addEventListener('click', () => { state.apiKey = $('apiKeyInput').value.trim(); setTimeout(refreshStatus, 50); });

$('exitBtn').addEventListener('click', async () => {
  if (!confirm('确定退出本地翻译服务吗？Go 网关和后台推理进程都会停止。')) return;
  try { await api('/api/v1/local/shutdown', { method: 'POST', body: '{}' }); } catch (_) {}
  clearInterval(state.timer);
  $('engineBadge').className = 'badge neutral'; $('engineBadge').textContent = '服务已退出';
  $('translateBtn').disabled = true;
  showNotice('本地翻译服务已安全退出，可以直接关闭此浏览器页面。');
});

(async () => {
  try {
    const cfg = await api('/api/v1/settings');
    if (cfg.mode === 'local') $('exitBtn').classList.remove('hidden');
    if (cfg.auth_required) showNotice('该服务启用了 API Key 保护，请在右上角“访问设置”中填写密钥。');
  } catch (_) {}
  await refreshStatus();
  state.timer = setInterval(refreshStatus, 2000);
})();
