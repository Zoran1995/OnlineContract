// Run with: node --test "Tests/js/*.test.mjs"
// Loads the real wwwroot/js/shared.js into jsdom with a fake fetch.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { JSDOM, VirtualConsole } from 'jsdom';

const sharedJs = readFileSync(new URL('../../wwwroot/js/shared.js', import.meta.url), 'utf8');

function jsonResponse(body, status = 200) {
  return { ok: status >= 200 && status < 300, status, statusText: 'OK', json: async () => body, text: async () => JSON.stringify(body) };
}

async function loadShared(whoami) {
  const state = { closed: false };
  const virtualConsole = new VirtualConsole();
  // Page errors are reported while the test runs; observers firing after window.close() are ignored.
  virtualConsole.on('jsdomError', err => { if (!state.closed) console.error(err); });
  const dom = new JSDOM(
    '<!DOCTYPE html><html><head></head><body><div class="navbar"><div class="flex-none"></div></div><main></main></body></html>',
    { url: 'http://localhost/home', runScripts: 'outside-only', pretendToBeVisual: true, virtualConsole });
  dom.state = state;
  const calls = [];
  dom.window.fetch = async (url, options = {}) => {
    calls.push({ url: String(url), options });
    if (String(url).startsWith('/whoami')) return jsonResponse(whoami);
    return jsonResponse({ items: [], totalCount: 0 });
  };
  dom.window.eval(sharedJs);
  // shared.js initializes on DOMContentLoaded while the document is still loading.
  await waitFor(() => typeof dom.window.syncAuthFromServer === 'function');
  return { dom, calls };
}

async function closeDom(dom) {
  // Let pending observers/timers settle before tearing down the window.
  await new Promise(r => setTimeout(r, 50));
  dom.state.closed = true;
  dom.window.close();
}

async function waitFor(predicate, timeoutMs = 2000) {
  const started = Date.now();
  while (Date.now() - started < timeoutMs) {
    const value = predicate();
    if (value) return value;
    await new Promise(r => setTimeout(r, 10));
  }
  throw new Error('Timed out waiting for condition');
}

test('syncAuthFromServer parses the user id claim as a decimal number', async () => {
  const { dom } = await loadShared({
    isAuthenticated: true,
    name: 'admin',
    roleId: 8,
    claims: [
      { Type: 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier', Value: '124' },
      { Type: 'http://schemas.microsoft.com/ws/2008/06/identity/claims/role', Value: '8' }
    ]
  });
  try {
    const auth = await dom.window.syncAuthFromServer();
    // parseInt('124', 2) used to return 1 (binary parsing stops at the digit 2).
    assert.equal(auth.userId, 124);
    assert.equal(auth.roleId, 8);
  } finally {
    await closeDom(dom);
  }
});

test('store details modal sends property names that the API binds (PhoneNumber, WorkingHours)', async () => {
  const { dom, calls } = await loadShared({ isAuthenticated: true, name: 'admin', roleId: 8, claims: [] });
  try {
    const doc = dom.window.document;
    dom.window.ensureAdminChangeStoreModal();
    const select = doc.getElementById('storeSelect');
    const option = doc.createElement('option');
    option.value = '1';
    option.textContent = 'Store 1';
    select.appendChild(option);
    select.value = '1';
    doc.getElementById('storeName').value = 'Main store';
    doc.getElementById('storeAddress').value = 'Knez Mihailova 10';
    doc.getElementById('storePhone').value = '+381111234567';
    doc.getElementById('storeEmail').value = 'store@example.com';

    doc.getElementById('adminStoreOk').click();

    const put = await waitFor(() => calls.find(c => c.url.startsWith('/api/stores/1') && c.options.method === 'PUT'));
    const payload = JSON.parse(put.options.body);
    assert.equal(payload.PhoneNumber, '+381111234567');
    assert.equal(typeof payload.WorkingHours, 'string');
    assert.ok(payload.WorkingHours.length > 0);
    assert.equal(payload.Name, 'Main store');
    assert.equal('Phone_Number' in payload, false);
    assert.equal('Working_Hours' in payload, false);
  } finally {
    await closeDom(dom);
  }
});
