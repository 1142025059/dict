// Optional browser interaction test (Node 22+ + Chromium/Edge started with --remote-debugging-port).
import fs from 'node:fs';

const baseURL = process.argv[2] || 'http://127.0.0.1:18792';
const cdpPort = Number(process.argv[3] || 18793);
const screenshotPath = process.argv[4] || 'ui-test.png';

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

let pageTarget = null;
for (let i = 0; i < 60; i++) {
  try {
    const list = await (await fetch(`http://127.0.0.1:${cdpPort}/json`)).json();
    pageTarget = list.find((t) => t.type === 'page' && t.url.startsWith(baseURL)) || list.find((t) => t.type === 'page');
    if (pageTarget) break;
  } catch {}
  await sleep(250);
}
if (!pageTarget) throw new Error('CDP page target not found');

const ws = new WebSocket(pageTarget.webSocketDebuggerUrl);
await new Promise((resolve, reject) => { ws.onopen = resolve; ws.onerror = reject; });
let nextId = 1;
const pending = new Map();
ws.onmessage = (event) => {
  const msg = JSON.parse(event.data);
  if (msg.id && pending.has(msg.id)) {
    const { resolve, reject } = pending.get(msg.id);
    pending.delete(msg.id);
    if (msg.error) reject(new Error(JSON.stringify(msg.error))); else resolve(msg.result);
  }
};
function send(method, params = {}) {
  const id = nextId++;
  return new Promise((resolve, reject) => { pending.set(id, { resolve, reject }); ws.send(JSON.stringify({ id, method, params })); });
}
async function evaluate(expression) {
  const out = await send('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true });
  if (out.exceptionDetails) throw new Error(JSON.stringify(out.exceptionDetails));
  return out.result.value;
}
async function waitFor(expression, timeoutMs = 30000) {
  const start = Date.now();
  while (Date.now() - start < timeoutMs) {
    if (await evaluate(expression)) return;
    await sleep(250);
  }
  throw new Error(`Timed out waiting for: ${expression}`);
}

await send('Page.enable');
await send('Runtime.enable');
await send('Emulation.setDeviceMetricsOverride', { width: 1360, height: 960, deviceScaleFactor: 1, mobile: false });
await evaluate(`location.href = ${JSON.stringify(baseURL + '/')}`);
await sleep(800);
await waitFor(`document.querySelectorAll('.model-card [data-role="state"]').length === 2 && document.querySelector('.model-card[data-model="ja-zh"] [data-role="state"]').textContent.includes('已安装')`);
await evaluate(`document.querySelector('.chip[data-sample="en"]').click(); document.getElementById('translateBtn').click(); true`);
await waitFor(`!document.getElementById('outputText').classList.contains('empty') && document.getElementById('outputText').textContent.includes('中文') && !document.getElementById('translateBtn').disabled`);
const enOutput = await evaluate(`document.getElementById('outputText').textContent`);

await evaluate(`document.querySelector('.chip[data-sample="ja"]').click(); document.getElementById('outputText').classList.add('empty'); document.getElementById('translateBtn').click(); true`);
await waitFor(`!document.getElementById('outputText').classList.contains('empty') && document.getElementById('metrics').textContent.includes('ja-zh') && !document.getElementById('translateBtn').disabled`);
const jaOutput = await evaluate(`document.getElementById('outputText').textContent`);
await sleep(300);

const shot = await send('Page.captureScreenshot', { format: 'png', fullPage: false });
fs.writeFileSync(screenshotPath, Buffer.from(shot.data, 'base64'));
const report = {
  enOutput,
  jaOutput,
  badge: await evaluate(`document.getElementById('engineBadge').textContent`),
  metrics: await evaluate(`document.getElementById('metrics').textContent`),
  workerRSS: await evaluate(`document.getElementById('workerRSS').textContent`),
  exitButtonVisible: await evaluate(`!document.getElementById('exitBtn').classList.contains('hidden')`),
};
console.log(JSON.stringify(report, null, 2));
ws.close();
