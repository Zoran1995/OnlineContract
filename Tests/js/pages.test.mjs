// Run with: node --test "Tests/js/*.test.mjs"
// Loads real wwwroot pages and their scripts into jsdom with a fake fetch, and checks that OK/Save in popups
// closes the popup and refreshes the grid, that server errors keep the popup open, and that user content is
// rendered as text.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { JSDOM, VirtualConsole } from 'jsdom';

const wwwroot = new URL('../../wwwroot/', import.meta.url);
const read = (path) => readFileSync(new URL(path, wwwroot), 'utf8');

function jsonResponse(body, status = 200) {
  return {
    ok: status >= 200 && status < 300,
    status,
    statusText: '',
    headers: { get: (name) => (String(name).toLowerCase() === 'content-type' ? 'application/json; charset=utf-8' : null) },
    json: async () => body,
    text: async () => JSON.stringify(body)
  };
}

function emptyResponse(status) {
  return {
    ok: status >= 200 && status < 300,
    status,
    statusText: '',
    headers: { get: () => null },
    json: async () => { throw new SyntaxError('Unexpected end of JSON input'); },
    text: async () => ''
  };
}

function installDialogPolyfill(window) {
  // jsdom does not implement showModal()/close()
  const proto = window.HTMLDialogElement.prototype;
  proto.showModal = function () { this.setAttribute('open', ''); };
  proto.show = proto.showModal;
  proto.close = function () {
    if (!this.hasAttribute('open')) return;
    this.removeAttribute('open');
    this.dispatchEvent(new window.Event('close'));
  };
}

async function waitFor(predicate, message = 'condition', timeoutMs = 3000) {
  const started = Date.now();
  while (Date.now() - started < timeoutMs) {
    const value = predicate();
    if (value) return value;
    await new Promise(r => setTimeout(r, 10));
  }
  throw new Error(`Timed out waiting for ${message}`);
}

const settle = (ms = 60) => new Promise(r => setTimeout(r, ms));

/**
 * Loads a page from wwwroot. Page scripts listed in `scripts` are evaluated after parsing (their <script src> tags
 * are not loaded); with runInlineScripts the page's inline scripts run as in a browser. Stylesheets listed in `styles`
 * are added as <style> elements (jsdom does not load <link> stylesheets).
 */
async function loadPage({ html, url, scripts = [], styles = [], route, storage = {}, runInlineScripts = false, fastTimers = false }) {
  const state = { closed: false };
  const virtualConsole = new VirtualConsole();
  const pageErrors = [];
  virtualConsole.on('jsdomError', err => { if (!state.closed) pageErrors.push(err); });
  const calls = [];
  const toasts = [];
  const recordToast = (type, message) => toasts.push({ type, message: String(message ?? '') });
  const dom = new JSDOM(read(html), {
    url,
    pretendToBeVisual: true,
    virtualConsole,
    runScripts: runInlineScripts ? 'dangerously' : 'outside-only',
    beforeParse(window) {
      installDialogPolyfill(window);
      for (const [key, value] of Object.entries(storage)) window.localStorage.setItem(key, value);
      window.showToast = recordToast;
      if (fastTimers) {
        // Long delays (e.g. 5 s polling) run almost immediately
        const realSetTimeout = window.setTimeout.bind(window);
        window.setTimeout = (fn, ms, ...args) => realSetTimeout(fn, ms >= 1000 ? 5 : ms, ...args);
      }
      window.fetch = async (input, options = {}) => {
        const method = String(options.method || 'GET').toUpperCase();
        const requestUrl = String(input);
        let body;
        if (typeof options.body === 'string') { try { body = JSON.parse(options.body); } catch { body = options.body; } }
        calls.push({ method, url: requestUrl, body });
        const response = route(method, requestUrl, body);
        return response ?? jsonResponse({ items: [], totalCount: 0, totalPages: 1 });
      };
    }
  });
  for (const style of styles) {
    const element = dom.window.document.createElement('style');
    element.textContent = read(style);
    dom.window.document.head.appendChild(element);
  }
  for (const script of scripts) {
    dom.window.eval(read(script));
    // shared.js defines its own showToast; keep recording the toasts
    dom.window.showToast = recordToast;
  }
  return {
    dom,
    window: dom.window,
    document: dom.window.document,
    calls,
    toasts,
    pageErrors,
    async close() {
      await settle(50);
      state.closed = true;
      dom.window.close();
    }
  };
}

const isOpen = (dialog) => dialog.hasAttribute('open');
const errorToasts = (page) => page.toasts.filter(t => t.type === 'error' || t.type === 'warning');

// ---------------------------------------------------------------------------------------------------------------
// Tasks page
// ---------------------------------------------------------------------------------------------------------------

function tasksRoute(state) {
  return (method, url, body) => {
    if (url.startsWith('/api/tasks/lookups')) {
      return jsonResponse({
        priority: [{ id: 26, name: 'Urgent' }, { id: 29, name: 'Low' }],
        status: [{ id: 31, name: 'Started' }, { id: 35, name: 'Completed' }]
      });
    }
    if (method === 'GET' && url.startsWith('/api/tasks?')) {
      state.searches++;
      return jsonResponse({
        items: [{
          id: 7, subject: 'Call customer', comment: state.comment, entryDate: '2026-01-01', initiatedByUserCode: 'admin',
          contractId: null, priorityText: state.priorityText, statusText: state.statusText, assignedToUserId: 125, initiatedByUserId: 124
        }],
        totalCount: 1,
        totalPages: 1
      });
    }
    if (method === 'GET' && url === '/api/tasks/7') {
      return jsonResponse({ id: 7, subject: 'Call customer', comments: state.comment, priority: 29, statusText: state.statusText, entryDate: '2026-01-01', contractId: null, initiatedByUserCode: 'admin', isApprovalTask: !!state.isApproval });
    }
    if (method === 'PUT' && url === '/api/tasks/7') return state.put(body);
    if (method === 'GET' && url === '/api/tasks/7/status/modal-data') {
      return jsonResponse({ currentStatus: state.statusText, nextStatuses: [{ id: 35, name: 'Completed' }] });
    }
    if (method === 'POST' && url === '/api/tasks/7/status') return state.setStatus(body);
    return undefined;
  };
}

async function openTasksPageWithTask(state) {
  const page = await loadPage({
    html: 'tasks.html', url: 'http://localhost/tasks', scripts: ['js/tasks.js'],
    storage: { isLoggedIn: 'true', roleId: '8' }, route: tasksRoute(state)
  });
  const doc = page.document;
  await waitFor(() => page.calls.some(c => c.url.startsWith('/api/tasks/lookups')), 'tasks page init');
  doc.getElementById('filterTaskId').value = '7';
  doc.getElementById('btnSearch').click();
  await waitFor(() => doc.querySelector('#grid tbody tr td')?.textContent === '7', 'task row');
  doc.querySelector('#grid tbody tr').click();
  doc.getElementById('btnOpen').click();
  await waitFor(() => isOpen(doc.getElementById('taskModal')), 'task modal');
  return page;
}

const cellText = (row, index) => row?.querySelectorAll('td')[index]?.textContent;

test('tasks: Save closes the task modal, refreshes the grid and keeps the task selected', async () => {
  const state = {
    searches: 0, comment: 'Old', statusText: 'Started', priorityText: 'Low',
    put: (body) => { state.comment = body.Comments; return jsonResponse({ success: true }); }
  };
  const page = await openTasksPageWithTask(state);
  try {
    const doc = page.document;
    doc.getElementById('tComments').value = 'New comment';
    doc.getElementById('tSave').click();

    await waitFor(() => !isOpen(doc.getElementById('taskModal')), 'task modal to close');
    await waitFor(() => state.searches === 2, 'grid refresh');
    const row = await waitFor(() => doc.querySelector('#grid tbody tr.active'), 'selected row');
    assert.equal(cellText(row, 0), '7');
    assert.equal(cellText(row, 2), 'New comment');
    assert.equal(page.calls.find(c => c.method === 'PUT').body.Comments, 'New comment');
    assert.ok(page.toasts.some(t => t.type === 'info' && t.message === 'Task has been saved.'));
    assert.deepEqual(errorToasts(page), []);
  } finally {
    await page.close();
  }
});

test('tasks: a rejected Save keeps the task modal open and shows why', async () => {
  const state = { searches: 0, comment: 'Old', statusText: 'Started', priorityText: 'Low', put: () => emptyResponse(404) };
  const page = await openTasksPageWithTask(state);
  try {
    const doc = page.document;
    doc.getElementById('tSave').click();

    const toast = await waitFor(() => page.toasts.find(t => t.type === 'error'), 'error toast');
    assert.equal(toast.message, 'The task was not found or you are not allowed to change it.');
    assert.ok(isOpen(doc.getElementById('taskModal')));
    assert.equal(state.searches, 1);
  } finally {
    await page.close();
  }
});

test('tasks: OK in the status popup closes both popups and refreshes the grid with the new status', async () => {
  const state = {
    searches: 0, comment: 'Old', statusText: 'Started', priorityText: 'Low',
    setStatus: () => { state.statusText = 'Completed'; return jsonResponse({ success: true, newStatusName: 'Completed' }); }
  };
  const page = await openTasksPageWithTask(state);
  try {
    const doc = page.document;
    doc.getElementById('tStatusBtn').click();
    await waitFor(() => isOpen(doc.getElementById('taskStatusModal')), 'status modal');
    doc.getElementById('tsNext').value = '35';
    doc.getElementById('tsOk').click();

    await waitFor(() => !isOpen(doc.getElementById('taskStatusModal')) && !isOpen(doc.getElementById('taskModal')), 'both modals to close');
    await waitFor(() => state.searches === 2, 'grid refresh');
    const row = await waitFor(() => doc.querySelector('#grid tbody tr.active'), 'selected row');
    assert.equal(cellText(row, 7), 'Completed');
    assert.deepEqual(page.calls.find(c => c.method === 'POST').body, { nextStatusId: 35, comment: '' });
    assert.deepEqual(errorToasts(page), []);
  } finally {
    await page.close();
  }
});

test('tasks: a rejected status change keeps both popups open and shows the server message', async () => {
  const message = 'The refund could not be processed: No completed payment was found for this contract. The task status was not changed.';
  const state = {
    searches: 0, comment: 'Old', statusText: 'Started', priorityText: 'Low',
    setStatus: () => jsonResponse({ success: false, message }, 400)
  };
  const page = await openTasksPageWithTask(state);
  try {
    const doc = page.document;
    doc.getElementById('tStatusBtn').click();
    await waitFor(() => isOpen(doc.getElementById('taskStatusModal')), 'status modal');
    doc.getElementById('tsNext').value = '35';
    doc.getElementById('tsOk').click();

    const toast = await waitFor(() => page.toasts.find(t => t.type === 'error'), 'error toast');
    assert.equal(toast.message, message);
    assert.ok(isOpen(doc.getElementById('taskStatusModal')));
    assert.ok(isOpen(doc.getElementById('taskModal')));
    assert.equal(state.searches, 1);
  } finally {
    await page.close();
  }
});

test('tasks: the details of an approval request are read-only and Save changes only the priority', async () => {
  const state = {
    searches: 0, comment: 'Refund Amount: 1500.00 RSD', statusText: 'Started', priorityText: 'Low', isApproval: true,
    put: () => jsonResponse({ success: true })
  };
  const page = await openTasksPageWithTask(state);
  try {
    const doc = page.document;
    assert.equal(doc.getElementById('tComments').readOnly, true);
    doc.getElementById('tPrioritySel').value = '26';
    doc.getElementById('tSave').click();

    await waitFor(() => !isOpen(doc.getElementById('taskModal')), 'task modal to close');
    const put = page.calls.find(c => c.method === 'PUT');
    assert.equal(put.body.PriorityId, 26);
    assert.equal(put.body.Comments, null);
  } finally {
    await page.close();
  }
});

test('tasks: when the changed task was the only row on the last page, the grid shows the remaining page instead of "No results"', async () => {
  const completed = new Set();
  const page = await loadPage({
    html: 'tasks.html', url: 'http://localhost/tasks', scripts: ['js/tasks.js'],
    storage: { isLoggedIn: 'true', roleId: '8' },
    route: (method, url) => {
      if (url.startsWith('/api/tasks/lookups')) {
        return jsonResponse({ priority: [{ id: 29, name: 'Low' }], status: [{ id: 31, name: 'Started' }, { id: 35, name: 'Completed' }] });
      }
      if (method === 'GET' && url.startsWith('/api/tasks?')) {
        // Filter "Started": 11 tasks until one of them is completed
        const params = new URL(url, 'http://localhost').searchParams;
        const pageNo = Number(params.get('page'));
        const size = Number(params.get('pageSize'));
        const matching = Array.from({ length: 11 }, (_, i) => i + 1).filter(id => !completed.has(id));
        const rows = matching.slice((pageNo - 1) * size, pageNo * size).map(id => ({
          id, subject: `Task ${id}`, comment: '', entryDate: '', initiatedByUserCode: 'admin', contractId: null,
          priorityText: 'Low', statusText: 'Started', assignedToUserId: 125, initiatedByUserId: 124
        }));
        return jsonResponse({ items: rows, totalCount: matching.length, totalPages: Math.ceil(matching.length / size) });
      }
      const detail = url.match(/^\/api\/tasks\/(\d+)$/);
      if (method === 'GET' && detail) {
        return jsonResponse({ id: Number(detail[1]), subject: 'Task', comments: '', priority: 29, statusText: 'Started', entryDate: '', contractId: null, initiatedByUserCode: 'admin' });
      }
      if (method === 'GET' && url.endsWith('/status/modal-data')) {
        return jsonResponse({ currentStatus: 'Started', nextStatuses: [{ id: 35, name: 'Completed' }] });
      }
      const status = url.match(/^\/api\/tasks\/(\d+)\/status$/);
      if (method === 'POST' && status) {
        completed.add(Number(status[1]));
        return jsonResponse({ success: true, newStatusName: 'Completed' });
      }
      return undefined;
    }
  });
  try {
    const doc = page.document;
    const rows = () => Array.from(doc.querySelectorAll('#grid tbody tr'));
    await waitFor(() => doc.getElementById('filterStatus').options.length === 3, 'status filter options');
    doc.getElementById('filterStatus').value = '31';
    doc.getElementById('btnSearch').click();
    await waitFor(() => rows().length === 10, 'first page');
    doc.getElementById('nextPage').click();
    await waitFor(() => rows().length === 1 && cellText(rows()[0], 0) === '11', 'second page');
    rows()[0].click();
    doc.getElementById('btnOpen').click();
    await waitFor(() => isOpen(doc.getElementById('taskModal')), 'task modal');
    doc.getElementById('tStatusBtn').click();
    await waitFor(() => isOpen(doc.getElementById('taskStatusModal')), 'status modal');
    doc.getElementById('tsNext').value = '35';
    doc.getElementById('tsOk').click();

    await waitFor(() => !isOpen(doc.getElementById('taskModal')), 'task modal to close');
    await waitFor(() => rows().length === 10, 'remaining page');
    assert.equal(cellText(rows()[0], 0), '1');
    assert.match(doc.getElementById('pageInfo').textContent, /Page 1 of 1/);
    assert.equal(doc.getElementById('pageCountInfo').textContent, 'Total records: 10');
  } finally {
    await page.close();
  }
});

// ---------------------------------------------------------------------------------------------------------------
// Contract details page (staff)
// ---------------------------------------------------------------------------------------------------------------

function contractDetailsRoute(state) {
  return (method, url, body) => {
    if (method === 'GET' && url === '/api/contracts/55') {
      state.detailLoads++;
      return jsonResponse({ id: 55, entryDate: '2026-01-01', customerFullName: 'Ana', contractStateText: state.contractState, inputUserCode: 'ana', lastModifiedByCode: 'ana' });
    }
    if (url.startsWith('/api/tasks/contract-pending')) return jsonResponse({ hasPending: false, count: 0 });
    if (method === 'GET' && url.startsWith('/api/contracts/55/items')) {
      state.itemLoads++;
      return jsonResponse({
        items: [{ id: 501, productName: 'Dress', size: 'M', color: 'Red', quantity: 1, amount: 10, amtGross: 10, itemStateText: state.itemState, isActive: true, inputDt: '' }],
        totalCount: 1,
        totalPages: 1
      });
    }
    if (method === 'GET' && url.startsWith('/api/contracts/55/notes')) {
      state.noteLoads++;
      return jsonResponse({ items: [], totalCount: 0, totalPages: 1 });
    }
    if (method === 'GET' && url === '/api/contracts/55/state/modal-data') {
      return jsonResponse({ currentStateName: state.contractState, nextStates: [{ id: 11, name: 'Accepted' }] });
    }
    if (method === 'POST' && url === '/api/contracts/55/state') { state.statePosts++; return state.setState(body); }
    if (method === 'GET' && url === '/api/contracts/items/501/state/modal-data') {
      return jsonResponse({ currentStateName: state.itemState, nextStates: [{ id: 24, name: 'Accepted' }], isEndState: false });
    }
    if (method === 'POST' && url === '/api/contracts/items/501/state/set') { state.itemPosts++; return state.setItemState(body); }
    if (method === 'PUT' && url === '/api/contracts/55/notes') return state.saveNotes(body);
    return undefined;
  };
}

function newContractState(overrides = {}) {
  return { contractState: 'Submitted', itemState: 'Submitted', detailLoads: 0, itemLoads: 0, noteLoads: 0, statePosts: 0, itemPosts: 0, ...overrides };
}

async function openContractDetails(state) {
  const page = await loadPage({
    html: 'contract-details.html', url: 'http://localhost/contracts/55', scripts: ['js/contract-details.js'],
    storage: { isLoggedIn: 'true', roleId: '8' }, route: contractDetailsRoute(state)
  });
  await waitFor(() => state.noteLoads === 1, 'contract details init');
  await settle(20);
  return page;
}

test('contract details: Set State sends one request even after reopening the popup, closes it and reloads the page', async () => {
  const state = newContractState({
    setState: () => { state.contractState = 'Accepted'; return jsonResponse({ success: true, newStateName: 'Accepted', message: 'Contract state updated successfully.' }); }
  });
  const page = await openContractDetails(state);
  try {
    const doc = page.document;
    const dialog = doc.getElementById('contractStateModal');
    doc.getElementById('btnContractState').click();
    await waitFor(() => isOpen(dialog), 'state modal');
    doc.getElementById('ctwCancel').click();
    assert.equal(isOpen(dialog), false);
    doc.getElementById('btnContractState').click();
    await waitFor(() => isOpen(dialog), 'state modal (second time)');

    doc.getElementById('ctwSetState').click();

    await waitFor(() => !isOpen(dialog), 'state modal to close');
    await waitFor(() => state.detailLoads === 2 && state.itemLoads === 2 && state.noteLoads === 2, 'page reload');
    await settle();
    assert.equal(state.statePosts, 1);
    assert.match(doc.getElementById('btnContractState').textContent, /Accepted/);
    assert.ok(page.toasts.some(t => t.type === 'info' && t.message === 'Contract state updated successfully.'));
    assert.deepEqual(errorToasts(page), []);
  } finally {
    await page.close();
  }
});

test('contract details: a rejected contract state change keeps the popup open and shows the server message', async () => {
  const state = newContractState({
    setState: () => jsonResponse({ message: 'The requested next state is not permitted for the current state.' }, 400)
  });
  const page = await openContractDetails(state);
  try {
    const doc = page.document;
    const dialog = doc.getElementById('contractStateModal');
    doc.getElementById('btnContractState').click();
    await waitFor(() => isOpen(dialog), 'state modal');
    doc.getElementById('ctwSetState').click();

    const toast = await waitFor(() => page.toasts.find(t => t.type === 'error'), 'error toast');
    assert.equal(toast.message, 'The requested next state is not permitted for the current state.');
    assert.ok(isOpen(dialog));
    assert.equal(state.detailLoads, 1);
  } finally {
    await page.close();
  }
});

test('contract details: OK only closes the contract state popup', async () => {
  const state = newContractState({ setState: () => jsonResponse({ success: true }) });
  const page = await openContractDetails(state);
  try {
    const doc = page.document;
    const dialog = doc.getElementById('contractStateModal');
    doc.getElementById('btnContractState').click();
    await waitFor(() => isOpen(dialog), 'state modal');
    assert.equal(doc.getElementById('ctwOk').disabled, false);

    doc.getElementById('ctwOk').click();

    assert.equal(isOpen(dialog), false);
    await settle();
    assert.equal(state.statePosts, 0);
  } finally {
    await page.close();
  }
});

test('contract details: item Set State sends one request, closes the popup and reloads the items keeping the selection', async () => {
  const state = newContractState({
    setItemState: () => { state.itemState = 'Accepted'; return jsonResponse({ updated: true, newStateName: 'Accepted' }); }
  });
  const page = await openContractDetails(state);
  try {
    const doc = page.document;
    const dialog = doc.getElementById('changeStateModal');
    doc.querySelector('#itemsTable tbody tr').click();
    doc.getElementById('btnChangeState').click();
    await waitFor(() => isOpen(dialog), 'item modal');
    doc.getElementById('cswCancel').click();
    doc.getElementById('btnChangeState').click();
    await waitFor(() => isOpen(dialog), 'item modal (second time)');

    doc.getElementById('cswSetState').click();

    await waitFor(() => !isOpen(dialog), 'item modal to close');
    await waitFor(() => state.itemLoads === 2, 'items reload');
    await settle();
    assert.equal(state.itemPosts, 1);
    const row = doc.querySelector('#itemsTable tbody tr.active');
    assert.ok(row, 'the item stays selected');
    assert.equal(cellText(row, 6), 'Accepted');
    assert.deepEqual(errorToasts(page), []);
  } finally {
    await page.close();
  }
});

test('contract details: a rejected item state change keeps the popup open', async () => {
  const state = newContractState({ setItemState: () => emptyResponse(400) });
  const page = await openContractDetails(state);
  try {
    const doc = page.document;
    const dialog = doc.getElementById('changeStateModal');
    doc.querySelector('#itemsTable tbody tr').click();
    doc.getElementById('btnChangeState').click();
    await waitFor(() => isOpen(dialog), 'item modal');
    doc.getElementById('cswSetState').click();

    const toast = await waitFor(() => page.toasts.find(t => t.type === 'error'), 'error toast');
    assert.equal(toast.message, 'Next state not allowed');
    assert.ok(isOpen(dialog));
    assert.equal(state.itemLoads, 1);
  } finally {
    await page.close();
  }
});

test('contract details: a note the server did not save (success:false) keeps the note popup open', async () => {
  const state = newContractState({
    saveNotes: () => jsonResponse({ success: false, message: 'Note 3 could not be saved because another user has changed it.' })
  });
  const page = await openContractDetails(state);
  try {
    const doc = page.document;
    doc.getElementById('btnAddNote').click();
    const dialog = await waitFor(() => doc.getElementById('contractNoteModal'), 'note modal');
    doc.getElementById('contractNoteSubject').value = 'Subject';
    doc.getElementById('contractNoteComment').value = 'Comment';
    doc.getElementById('contractNoteSave').click();

    const toast = await waitFor(() => page.toasts.find(t => t.type === 'error'), 'error toast');
    assert.equal(toast.message, 'Note 3 could not be saved because another user has changed it.');
    assert.ok(isOpen(dialog));
    assert.equal(page.toasts.some(t => t.message.includes('successfully')), false);
  } finally {
    await page.close();
  }
});

// ---------------------------------------------------------------------------------------------------------------
// Contracts list (refund)
// ---------------------------------------------------------------------------------------------------------------

test('contracts: a successful refund closes the popup and reloads the grid without an error', async () => {
  const state = { loads: 0, stateText: 'Cancelled' };
  const page = await loadPage({
    html: 'contracts.html', url: 'http://localhost/contracts', scripts: ['js/contracts.js'],
    storage: { isLoggedIn: 'true', roleId: '8' },
    route: (method, url) => {
      if (url.startsWith('/whoami')) return jsonResponse({ isAuthenticated: true, roleId: 8 });
      if (method === 'GET' && url.startsWith('/api/contracts?')) {
        state.loads++;
        return jsonResponse({
          items: [{ id: 31, customerFullName: 'Ana', amount: 100, amtMatched: 100, contractStateText: state.stateText, entryDate: '2026-01-01' }],
          totalCount: 1,
          totalPages: 1
        });
      }
      if (url === '/api/payments/by-contract/31') return jsonResponse({ success: true, paymentId: 9 });
      if (method === 'POST' && url === '/api/payments/9/refund') {
        state.stateText = 'Refunded';
        return jsonResponse({ success: true, message: 'Refund processed successfully' });
      }
      return undefined;
    }
  });
  try {
    const doc = page.document;
    await waitFor(() => doc.querySelector('#grid tbody tr td')?.textContent === '31', 'contract row');
    doc.querySelector('#grid tbody tr').click();
    doc.getElementById('btnRefund').click();
    const dialog = await waitFor(() => doc.getElementById('refundModal'), 'refund modal');
    doc.getElementById('refundAmount').value = '50';
    doc.getElementById('refundOk').click();

    await waitFor(() => state.loads === 2, 'grid reload');
    await settle();
    assert.equal(isOpen(dialog), false);
    assert.deepEqual(errorToasts(page), []);
    assert.ok(page.toasts.some(t => t.type === 'info' && t.message === 'Refund processed successfully'));
    assert.ok(doc.querySelector('#grid tbody tr.active'), 'the refunded contract stays selected');
  } finally {
    await page.close();
  }
});

// ---------------------------------------------------------------------------------------------------------------
// Notes page
// ---------------------------------------------------------------------------------------------------------------

test('notes: Add Note answered with success:false keeps the popup open and shows the reason', async () => {
  const page = await loadPage({
    html: 'notes.html', url: 'http://localhost/notes', scripts: ['js/notes.js'],
    storage: { isLoggedIn: 'true', roleId: '8' },
    route: (method, url) => {
      if (method === 'POST' && url === '/api/notes') return jsonResponse({ success: false, message: 'Failed to save the note. Please try again later.' });
      return undefined;
    }
  });
  try {
    const doc = page.document;
    await settle(30);
    doc.getElementById('btnAddNote').click();
    const dialog = doc.getElementById('addNoteModal');
    await waitFor(() => isOpen(dialog), 'note modal');
    doc.getElementById('newSubject').value = 'Subject';
    doc.getElementById('newComment').value = 'Comment';
    doc.getElementById('newContractIdInput').value = '5';
    doc.getElementById('addNoteSave').click();

    const toast = await waitFor(() => page.toasts.find(t => t.type === 'warning'), 'warning toast');
    assert.equal(toast.message, 'Failed to save the note. Please try again later.');
    assert.ok(isOpen(dialog));
    assert.equal(page.toasts.some(t => t.message.includes('successfully')), false);
  } finally {
    await page.close();
  }
});

// ---------------------------------------------------------------------------------------------------------------
// Customer order details (contracts history)
// ---------------------------------------------------------------------------------------------------------------

function orderRoute(state) {
  return (method, url) => {
    if (method === 'GET' && url === '/api/contracts/77') return jsonResponse({ id: 77, contractState: 'Draft', stamp: 1, inputDt: '2026-01-01T00:00:00' });
    if (method === 'GET' && url.startsWith('/api/contracts/77/items')) return jsonResponse({ items: [], totalCount: 0, totalPages: 1 });
    if (method === 'POST' && url === '/api/contracts/77/save') return state.save();
    if (method === 'POST' && url.startsWith('/api/contracts/77/submit?method=online')) {
      return jsonResponse({ success: true, redirectUrl: '/payments/wspay/mock?ref=R1', reference: 'R1' });
    }
    if (method === 'POST' && url === '/api/payments/wspay/mock-callback') { state.callbacks++; return state.callback(); }
    return undefined;
  };
}

async function openOrder(state) {
  const page = await loadPage({
    html: 'contractshistory-details.html', url: 'http://localhost/contractshistory/77', scripts: ['js/contractshistory-details.js'],
    storage: { isLoggedIn: 'true', roleId: '5', userId: '123' }, route: orderRoute(state)
  });
  await waitFor(() => page.calls.some(c => c.url.startsWith('/api/contracts/77/items')), 'order init');
  await settle(20);
  return page;
}

test('order details: Save answered with success:false (e.g. insufficient stock) shows the error instead of success', async () => {
  const state = { callbacks: 0, save: () => jsonResponse({ success: false, message: 'Insufficient stock: requested 3, available 1.' }) };
  const page = await openOrder(state);
  try {
    page.document.getElementById('btnSave').click();

    const toast = await waitFor(() => page.toasts.find(t => t.type === 'error'), 'error toast');
    assert.equal(toast.message, 'Insufficient stock: requested 3, available 1.');
    assert.equal(page.toasts.some(t => t.type === 'info'), false);
  } finally {
    await page.close();
  }
});

test('order details: the payment simulation popup sends one request per click, also after reopening and after a failure', async () => {
  const state = {
    callbacks: 0,
    save: () => jsonResponse({ success: true }),
    callback: () => jsonResponse({ success: false, message: 'Payment failed. Please try again.' })
  };
  const page = await openOrder(state);
  try {
    const { window, document: doc } = page;
    const dialog = doc.getElementById('simulatePaymentModal');
    window.submitOrderOnline();
    await waitFor(() => isOpen(dialog), 'simulation modal');
    dialog.close();
    // Submitting online again is allowed after the 5 s guard
    const realNow = window.Date.now.bind(window.Date);
    window.Date.now = () => realNow() + 6000;
    window.submitOrderOnline();
    await waitFor(() => isOpen(dialog), 'simulation modal (second time)');

    doc.getElementById('btnSimPaySuccess').click();
    await waitFor(() => state.callbacks >= 1, 'first callback');
    await settle();
    assert.equal(state.callbacks, 1);

    // The failed attempt can be retried from the same popup
    doc.getElementById('btnSimPaySuccess').click();
    await waitFor(() => state.callbacks >= 2, 'second callback');
    await settle();
    assert.equal(state.callbacks, 2);
    assert.ok(isOpen(dialog));
  } finally {
    await page.close();
  }
});

// ---------------------------------------------------------------------------------------------------------------
// Processes page (manual run of a long process)
// ---------------------------------------------------------------------------------------------------------------

test('processes: Run of a background process shows it started, follows it until it finishes and keeps the row selected', async () => {
  const state = { phase: 'idle', loads: 0, runningLoads: 0 };
  const row = () => {
    const base = { id: 2, name: 'Draft Contract Purge', description: 'Purge', isActive: true, nextRunDt: '2026-01-03T03:00:00', durationFmt: '' };
    if (state.phase === 'idle') return { ...base, isRunning: false, lastStartDt: '2026-01-01T03:00:00', lastEndDt: '2026-01-01T03:00:05' };
    if (state.phase === 'running') return { ...base, isRunning: true, lastStartDt: '2026-01-02T10:00:00', lastEndDt: null };
    return { ...base, isRunning: false, lastStartDt: '2026-01-02T10:00:00', lastEndDt: '2026-01-02T10:00:30' };
  };
  const page = await loadPage({
    html: 'processes.html', url: 'http://localhost/processes', scripts: ['js/processes.js'], fastTimers: true,
    storage: { isLoggedIn: 'true', roleId: '8' },
    route: (method, url) => {
      if (method === 'GET' && url.startsWith('/api/processes?')) {
        state.loads++;
        const current = row();
        if (state.phase === 'running' && ++state.runningLoads >= 2) state.phase = 'done';
        return jsonResponse({ items: [current], totalCount: 1, totalPages: 1 });
      }
      if (method === 'POST' && url === '/api/processes/2/run') {
        state.phase = 'running';
        return jsonResponse({ success: true, processName: 'Draft Contract Purge', status: 'Started', message: "The 'Draft Contract Purge' process has been started in the background." }, 202);
      }
      return undefined;
    }
  });
  try {
    const doc = page.document;
    await waitFor(() => doc.querySelector('#grid tbody tr td')?.textContent === '2', 'process row');
    doc.querySelector('#grid tbody tr').click();
    doc.getElementById('btnRun').click();

    await waitFor(() => page.toasts.some(t => t.message.includes('started in the background')), 'started toast');
    await waitFor(() => page.toasts.some(t => t.message.includes('has finished')), 'finished toast');
    const loadsWhenFinished = state.loads;
    await settle(100);
    assert.equal(state.loads, loadsWhenFinished, 'polling stops when the run has finished');
    assert.ok(doc.querySelector('#grid tbody tr.active'), 'the process stays selected');
    assert.deepEqual(errorToasts(page), []);
  } finally {
    await page.close();
  }
});

// ---------------------------------------------------------------------------------------------------------------
// Public pages: user content is rendered as text
// ---------------------------------------------------------------------------------------------------------------

test('home: reviews are rendered as text (no HTML/script injection) and anonymous reviews still render', async () => {
  const page = await loadPage({
    html: 'home.html', url: 'http://localhost/home', runInlineScripts: true,
    route: (method, url) => {
      if (method === 'GET' && url.startsWith('/api/reviews?')) {
        return jsonResponse({
          averageRating: 4, totalReviews: 2, totalPages: 1,
          items: [
            { userCode: '<img src=x onerror="window.__xss = 1">', comment: '<b id="injected">bold</b><img src=y onerror="window.__xss = 2">', mark: 5, inputDt: '2026-01-01T10:00:00' },
            { userCode: null, comment: 'Plain text', mark: 3, inputDt: '2026-01-02T10:00:00' }
          ]
        });
      }
      if (method === 'POST' && url === '/api/reviews') return jsonResponse({ success: true });
      return undefined;
    }
  });
  try {
    const doc = page.document;
    const list = doc.getElementById('reviewsList');
    await waitFor(() => list.children.length === 2, 'two reviews');
    assert.equal(list.querySelectorAll('img').length, 0);
    assert.equal(doc.getElementById('injected'), null);
    assert.ok(list.textContent.includes('<img src=x onerror="window.__xss = 1">'));
    assert.ok(list.textContent.includes('<b id="injected">bold</b>'));
    assert.ok(list.children[1].textContent.includes('Anonymous'));
    assert.equal(page.window.__xss, undefined);
    assert.deepEqual(page.pageErrors, []);

    // Submitting a review now gives feedback (it called a function that does not exist)
    doc.querySelector('#starRating .star[data-value="4"]').click();
    doc.getElementById('reviewComment').value = 'Nice';
    doc.getElementById('reviewForm').dispatchEvent(new page.window.Event('submit', { cancelable: true }));
    await waitFor(() => page.toasts.some(t => t.message === 'Review submitted successfully!'), 'review toast');
  } finally {
    await page.close();
  }
});

test('collections: product names, comments, sizes and colors are rendered as text and the image opens without inline script', async () => {
  const fileName = "dress');window.__xss=2;//.png";
  const page = await loadPage({
    html: 'collections.html', url: 'http://localhost/collections', runInlineScripts: true,
    route: (method, url) => {
      if (url.startsWith('/api/products/filter-options')) {
        return jsonResponse({ sizes: ['<img src=s onerror="window.__xss=3">'], colors: ['Red"><img src=c>'], minPrice: 0, maxPrice: 5000 });
      }
      if (url.startsWith('/api/products/cards')) {
        return jsonResponse([{ productId: 1, productName: '<img src=a onerror="window.__xss=1">Dress', mainComment: '<b id="injected">Soft</b>', photoFileName: fileName, minAmount: 1500 }]);
      }
      return undefined;
    }
  });
  try {
    const doc = page.document;
    const card = await waitFor(() => doc.querySelector('#productGrid .product-card'), 'product card');
    assert.equal(card.querySelector('h3').textContent, '<img src=a onerror="window.__xss=1">Dress');
    assert.equal(card.querySelector('p').textContent, '<b id="injected">Soft</b>');
    assert.equal(doc.getElementById('injected'), null);
    const images = card.querySelectorAll('img');
    assert.equal(images.length, 1);
    assert.equal(images[0].getAttribute('src'), '/product-images/' + encodeURIComponent(fileName));
    assert.equal(card.querySelector('.img-container').hasAttribute('onclick'), false);
    assert.equal(card.querySelector('.btn-add-to-cart').dataset.productName, '<img src=a onerror="window.__xss=1">Dress');

    await waitFor(() => doc.getElementById('filterSize').options.length === 2, 'size options');
    assert.equal(doc.getElementById('filterSize').options[1].textContent, '<img src=s onerror="window.__xss=3">');
    assert.equal(doc.getElementById('filterColor').options[1].value, 'Red"><img src=c>');
    assert.equal(doc.querySelectorAll('#filterSize img, #filterColor img').length, 0);

    card.querySelector('.img-container').click();
    assert.ok(doc.getElementById('modalImage').getAttribute('src').endsWith(encodeURIComponent(fileName)));
    assert.equal(page.window.__xss, undefined);
  } finally {
    await page.close();
  }
});

// ---------------------------------------------------------------------------------------------------------------
// System Process Log: Status column (bug 2) and search when the page opens (bug 3)
// ---------------------------------------------------------------------------------------------------------------

const queryOf = (url) => Object.fromEntries(new URL(url, 'http://localhost').searchParams);
const gridRows = (doc) => Array.from(doc.querySelectorAll('#grid tbody tr'));
const isoDate = (d) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
const whoamiAdmin = () => jsonResponse({ isAuthenticated: true, name: 'admin', roleId: 8, claims: [] });
const loadingHidden = (doc) => doc.getElementById('loadingOverlay').classList.contains('hidden');
const searchHint = 'Use the filters above and click Search to view process log entries.';

function processLogRow(id, status, statusText) {
  return { id, process: 'Draft Contract Purge', description: `Run ${id}`, status, statusText, initiatedBy: 'System', entryDate: '31.12.2026 10:00:00' };
}

// Waits for a page to be ready; a page that never gets there is closed, so its timers cannot keep the test run alive
async function whenReady(page, ready, what) {
  try {
    await waitFor(ready, what);
    await settle();
    return page;
  } catch (err) {
    await page.close();
    throw err;
  }
}

// Loads the page with shared.js and login.css, as in the browser, and waits for the search that runs when it opens
async function openProcessLog(state) {
  state.searches = [];
  state.posts = [];
  const page = await loadPage({
    html: 'processlog.html', url: 'http://localhost/processlog', scripts: ['js/shared.js', 'js/processlog.js'], styles: ['css/login.css'],
    storage: { isLoggedIn: 'true', roleId: '8' },
    route: (method, url) => {
      if (url.startsWith('/whoami')) return whoamiAdmin();
      if (method === 'GET' && url.startsWith('/api/processlog?')) {
        state.searches.push(url);
        if (state.respond) return state.respond(url, state.searches.length);
        const items = state.items ?? [];
        return jsonResponse({ items, totalCount: state.totalCount ?? items.length, totalPages: state.totalPages ?? 1 });
      }
      if (method !== 'GET') state.posts.push(url);
      return undefined;
    }
  });
  return whenReady(page, () => state.searches.length >= 1, 'search when the page opens');
}

test('process log: opening the page searches once with the filters it shows (today), the default sort and page 1', async () => {
  const before = isoDate(new Date());
  const state = { items: [processLogRow(11, 37, 'Successful')] };
  const page = await openProcessLog(state);
  try {
    const doc = page.document;
    await settle(100);
    const from = doc.getElementById('filterDateFrom').value;
    assert.ok([before, isoDate(new Date())].includes(from), `the default date ${from} is today`);
    assert.equal(doc.getElementById('filterDateTo').value, from);
    assert.equal(state.searches.length, 1);
    assert.deepEqual(queryOf(state.searches[0]), { dateFrom: from, dateTo: from, page: '1', pageSize: '10', sortBy: 'entryDate', sortDir: 'desc' });
    await waitFor(() => cellText(gridRows(doc)[0], 0) === '11', 'matching row');
    assert.equal(cellText(gridRows(doc)[0], 3), 'Successful');
    assert.ok(loadingHidden(doc));
    assert.deepEqual(state.posts, []);
  } finally {
    await page.close();
  }
});

test('process log: when nothing matches the default filters the grid says "No results."', async () => {
  const page = await openProcessLog({ items: [] });
  try {
    const doc = page.document;
    await waitFor(() => cellText(gridRows(doc)[0], 0) === 'No results.', 'empty result');
    assert.equal(gridRows(doc).length, 1);
  } finally {
    await page.close();
  }
});

test('process log: a failed search on opening shows the usual error and hides the loading overlay', async () => {
  const state = { respond: () => emptyResponse(500) };
  const page = await openProcessLog(state);
  try {
    const toast = await waitFor(() => page.toasts.find(t => t.type === 'error'), 'error toast');
    assert.equal(toast.message, 'Search failed');
    assert.ok(loadingHidden(page.document));
    assert.equal(state.searches.length, 1);
  } finally {
    await page.close();
  }
});

test('process log: Search still uses the entered filters, and Clear restores the defaults without searching', async () => {
  const state = { items: [processLogRow(11, 37, 'Successful')] };
  const page = await openProcessLog(state);
  try {
    const doc = page.document;
    const defaultDate = doc.getElementById('filterDateFrom').value;
    doc.getElementById('filterProcess').value = 'Purge';
    doc.getElementById('filterStatus').value = '36';
    doc.getElementById('filterDateFrom').value = '2026-01-01';
    doc.getElementById('filterDateTo').value = '2026-01-31';
    doc.getElementById('btnSearch').click();
    await waitFor(() => state.searches.length === 2, 'Search');
    assert.deepEqual(queryOf(state.searches[1]),
      { process: 'Purge', statusId: '36', dateFrom: '2026-01-01', dateTo: '2026-01-31', page: '1', pageSize: '10', sortBy: 'entryDate', sortDir: 'desc' });

    doc.getElementById('btnClear').click();
    await settle(100);
    assert.equal(state.searches.length, 2);
    assert.equal(doc.getElementById('filterProcess').value, '');
    assert.equal(doc.getElementById('filterStatus').value, '');
    assert.equal(doc.getElementById('filterDateFrom').value, defaultDate);
    assert.equal(doc.getElementById('filterDateTo').value, defaultDate);
    assert.equal(cellText(gridRows(doc)[0], 0), searchHint);
  } finally {
    await page.close();
  }
});

test('process log: a slow search started on opening does not overwrite the results of a newer Search', async () => {
  let finishFirst;
  const state = {
    respond: (url, n) => n === 1
      ? new Promise(resolve => { finishFirst = () => resolve(jsonResponse({ items: [processLogRow(1, 37, 'Successful')], totalCount: 1, totalPages: 1 })); })
      : jsonResponse({ items: [processLogRow(2, 36, 'Failed')], totalCount: 1, totalPages: 1 })
  };
  const page = await openProcessLog(state);
  try {
    const doc = page.document;
    doc.getElementById('filterStatus').value = '36';
    doc.getElementById('btnSearch').click();
    await waitFor(() => cellText(gridRows(doc)[0], 0) === '2', 'results of the newer search');
    finishFirst();
    await settle(100);
    assert.deepEqual(gridRows(doc).map(r => cellText(r, 0)), ['2']);
    assert.ok(loadingHidden(doc));
  } finally {
    await page.close();
  }
});

test('process log: Clear while the search started on opening is still running leaves the grid cleared', async () => {
  let finishFirst;
  const state = {
    respond: () => new Promise(resolve => { finishFirst = () => resolve(jsonResponse({ items: [processLogRow(1, 37, 'Successful')], totalCount: 1, totalPages: 1 })); })
  };
  const page = await openProcessLog(state);
  try {
    const doc = page.document;
    doc.getElementById('btnClear').click();
    finishFirst();
    await settle(100);
    assert.equal(cellText(gridRows(doc)[0], 0), searchHint);
    assert.equal(doc.getElementById('pageInfo').textContent, 'Page 0 of 0');
    assert.ok(loadingHidden(doc));
  } finally {
    await page.close();
  }
});

test('process log: the Status column shows the status text of every row, and "Unknown" when a row has none', async () => {
  const withoutText = processLogRow(6, 38);
  delete withoutText.statusText;
  // The labels come from the database (lookup_set): markup in one is shown as text, never as HTML
  const markup = '<img src=x onerror="window.__statusXss=1">Warning & "check"';
  const state = {
    items: [processLogRow(1, 37, 'Successful'), processLogRow(2, 36, 'Failed'), processLogRow(3, 39, 'Successful Nothing Processed'),
      processLogRow(4, 31, 'Started'), processLogRow(5, 990, null), withoutText, processLogRow(7, 38, markup)]
  };
  const page = await openProcessLog(state);
  try {
    const { window, document: doc } = page;
    await waitFor(() => gridRows(doc).length === 7, 'seven rows');
    assert.equal(doc.querySelectorAll('#grid thead th')[3].textContent.trim(), 'Status');
    assert.deepEqual(gridRows(doc).map(r => cellText(r, 3)),
      ['Successful', 'Failed', 'Successful Nothing Processed', 'Started', 'Unknown', 'Unknown', markup]);
    assert.equal(gridRows(doc)[6].querySelectorAll('td')[3].querySelector('.badge').children.length, 0);
    assert.equal(window.__statusXss, undefined);
  } finally {
    await page.close();
  }
});

test('process log: status badges stay in their cells; login.css positions only the bell counter', async () => {
  const page = await openProcessLog({ items: [processLogRow(1, 37, 'Successful'), processLogRow(2, 36, 'Failed')] });
  try {
    const { window, document: doc } = page;
    await waitFor(() => gridRows(doc).length === 2, 'rows');
    // login.css gave every .badge the absolute position of the bell counter, which moved the status out of its cell
    for (const row of gridRows(doc)) {
      const badge = row.querySelectorAll('td')[3].querySelector('.badge');
      assert.ok(badge, 'status badge');
      assert.notEqual(window.getComputedStyle(badge).position, 'absolute');
    }
    const counter = await waitFor(() => doc.getElementById('notificationCount'), 'bell counter');
    assert.equal(window.getComputedStyle(counter).position, 'absolute');
  } finally {
    await page.close();
  }
});

// [TaskStatus id (Helpers/GlobalEnums.cs), label, badge color class]; 990 stands for a status without a color of its own
const statusBadges = [
  [30, 'Not Started', 'status-badge-neutral'], [31, 'Started', 'badge-info'], [32, 'Approved', 'status-badge-teal'],
  [33, 'Rejected', 'badge-error'], [34, 'Cancelled', 'status-badge-dark'], [35, 'Completed', 'badge-success'],
  [36, 'Failed', 'badge-error'], [37, 'Successful', 'badge-success'], [38, 'Warning', 'badge-warning'],
  [39, 'Successful Nothing Processed', 'status-badge-light-blue'], [990, 'Unknown', 'status-badge-neutral']
];

test('process log: every status gets the badge color of its meaning, an unknown one a neutral color, and each color has CSS', async () => {
  const page = await openProcessLog({ items: statusBadges.map(([status, label], i) => processLogRow(i + 1, status, label)) });
  try {
    const { window, document: doc } = page;
    await waitFor(() => gridRows(doc).length === statusBadges.length, 'a row per status');
    const rules = Array.from(doc.styleSheets).flatMap(sheet => Array.from(sheet.cssRules)).filter(rule => rule.selectorText);
    const daisyBadges = readFileSync(new URL('../../node_modules/daisyui/components/badge.css', import.meta.url), 'utf8');
    const designTokens = read('css/app-modern.css');
    assert.ok(doc.querySelector('link[href="/css/app-modern.css"]'), 'processlog.html loads the design tokens');
    gridRows(doc).forEach((row, i) => {
      const [status, label, color] = statusBadges[i];
      const badge = row.querySelectorAll('td')[3].querySelector('.badge');
      assert.equal(badge.textContent, label, `status ${status}`);
      assert.deepEqual([...badge.classList], ['badge', color], `status ${status}`);
      assert.equal(window.getComputedStyle(badge).whiteSpace, 'nowrap', `${label} stays on one line`);
      if (!color.startsWith('status-badge-')) {
        assert.match(daisyBadges, new RegExp(`\\.${color}\\b`), `${color} is a daisyUI badge color`);
        return;
      }
      // A color of processlog.html: only for badges of the grid, with a background and a text color from existing tokens
      const own = rules.filter(rule => rule.selectorText.includes(color));
      assert.deepEqual(own.map(rule => rule.selectorText), [`#grid .badge.${color}`], color);
      assert.ok(own[0].style.backgroundColor && own[0].style.color, color);
      for (const [, token] of own[0].style.cssText.matchAll(/var\((--[\w-]+)\)/g)) assert.match(designTokens, new RegExp(`${token}:`), token);
    });
    // The bell counter of shared.js is a .badge outside the grid: no status color reaches it
    const counter = await waitFor(() => doc.getElementById('notificationCount'), 'bell counter');
    assert.ok(rules.filter(rule => rule.selectorText.includes('status-badge-')).every(rule => !counter.matches(rule.selectorText)));
  } finally {
    await page.close();
  }
});

// ---------------------------------------------------------------------------------------------------------------
// Enter in search filters (bugs 4 to 8): on every filter of every page Enter does what the Search button does, once
// ---------------------------------------------------------------------------------------------------------------

// fields: element id -> [value, query parameter]
const searchPages = [
  {
    name: 'process log', html: 'processlog.html', path: '/processlog', script: 'js/processlog.js', api: '/api/processlog?', searchesOnOpen: true,
    fields: { filterProcess: ['Purge', 'process'], filterStatus: ['36', 'statusId'], filterDateFrom: ['2026-01-01', 'dateFrom'], filterDateTo: ['2026-01-31', 'dateTo'] }
  },
  {
    name: 'tasks', html: 'tasks.html', path: '/tasks', script: 'js/tasks.js', api: '/api/tasks?',
    ready: (doc) => doc.getElementById('filterStatus').options.length > 1,
    fields: { filterTaskId: ['7', 'taskId'], filterContractId: ['5', 'contractId'], filterPriority: ['26', 'priorityId'], filterStatus: ['31', 'statusId'] }
  },
  {
    name: 'notes', html: 'notes.html', path: '/notes', script: 'js/notes.js', api: '/api/notes?',
    fields: { fltContractId: ['5', 'contractId'], fltProductId: ['100', 'productId'] }
  },
  {
    name: 'products', html: 'products.html', path: '/products', script: 'js/products.js', api: '/api/products?', searchesOnOpen: true,
    ready: (doc) => doc.getElementById('fltStore').options.length > 1,
    fields: { fltQuery: ['shirt', 'q'], fltStore: ['2', 'storeId'] }
  },
  {
    name: 'contracts', html: 'contracts.html', path: '/contracts', script: 'js/contracts.js', api: '/api/contracts?', searchesOnOpen: true,
    fields: { txtContractId: ['31', 'contractId'], ddlState: ['Draft', 'state'], txtName: ['Ana', 'name'], dtFrom: ['2026-01-01', 'fromDate'], dtTo: ['2026-01-31', 'toDate'] }
  },
  {
    name: 'event log', html: 'eventlog.html', path: '/eventlog', script: 'js/eventlog.js', api: '/api/event-log?', searchesOnOpen: true, searchButton: 'searchBtn',
    fields: { typeFilter: ['2', 'type'], fromDate: ['2026-01-01T00:00', 'from'], toDate: ['2026-01-31T23:59', 'to'] }
  },
  {
    name: 'users', html: 'users.html', path: '/users', script: 'js/users.js', api: '/api/users?', searchesOnOpen: true,
    ready: (doc) => doc.getElementById('fltTeam').options.length > 1,
    fields: { fltName: ['ana', 'name'], fltEmail: ['ana@example.com', 'email'], fltTeam: ['SALES', 'team'] }
  }
];
const searchPage = (name) => searchPages.find(s => s.name === name);

async function openSearchPage(spec, { fillFilters = true } = {}) {
  const searches = [];
  const page = await loadPage({
    html: spec.html, url: `http://localhost${spec.path}`, scripts: ['js/shared.js', spec.script],
    storage: { isLoggedIn: 'true', roleId: '8' },
    route: (method, url) => {
      if (url.startsWith('/whoami')) return whoamiAdmin();
      if (url.startsWith('/api/tasks/lookups')) return jsonResponse({ priority: [{ id: 26, name: 'Urgent' }], status: [{ id: 31, name: 'Started' }] });
      if (url.startsWith('/api/stores')) return jsonResponse({ items: [{ id: 1, name: 'Store 1' }, { id: 2, name: 'Store 2' }] });
      if (url.startsWith('/api/groups')) return jsonResponse({ items: [{ id: 3, code: 'SALES' }] });
      if (method === 'GET' && url.startsWith(spec.api)) searches.push(url);
      return undefined;
    }
  });
  await whenReady(page, () => (!spec.searchesOnOpen || searches.length >= 1) && (!spec.ready || spec.ready(page.document)), `${spec.name} page`);
  if (fillFilters) {
    try {
      for (const [id, [value]] of Object.entries(spec.fields)) page.document.getElementById(id).value = value;
    } catch (err) {
      await page.close();
      throw err;
    }
  }
  return { page, searches };
}

function pressEnter(window, element, init = {}) {
  const event = new window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true, ...init });
  element.dispatchEvent(event);
  return event;
}

for (const spec of searchPages) {
  for (const field of Object.keys(spec.fields)) {
    test(`${spec.name}: Enter in ${field} runs the same search as the Search button, once, without leaving the page`, async () => {
      const { page, searches } = await openSearchPage(spec);
      try {
        const { window, document: doc } = page;
        const before = searches.length;
        const enter = pressEnter(window, doc.getElementById(field));
        await waitFor(() => searches.length > before, 'search after Enter');
        await settle();
        assert.equal(searches.length, before + 1, 'one search per Enter');
        assert.equal(enter.defaultPrevented, true, 'Enter is handled, so it cannot submit a form or reload the page');
        assert.equal(window.location.href, `http://localhost${spec.path}`);
        const query = queryOf(searches[before]);
        for (const [value, param] of Object.values(spec.fields)) assert.equal(query[param], value, param);
        assert.equal(query.page, '1');

        doc.getElementById(spec.searchButton ?? 'btnSearch').click();
        await waitFor(() => searches.length > before + 1, 'search after clicking Search');
        assert.equal(searches[before + 1], searches[before]);
      } finally {
        await page.close();
      }
    });
  }
}

test('process log: Enter goes back to page 1 like Search and keeps the page size and the sort', async () => {
  const state = { items: [processLogRow(1, 37, 'Successful')], totalCount: 45, totalPages: 3 };
  const page = await openProcessLog(state);
  try {
    const { window, document: doc } = page;
    const day = doc.getElementById('filterDateFrom').value;
    doc.getElementById('pageSize').value = '20';
    doc.getElementById('pageSize').dispatchEvent(new window.Event('change'));
    await waitFor(() => state.searches.length === 2, 'page size');
    doc.querySelector('#grid thead th[data-sort="status"]').click();
    await waitFor(() => state.searches.length === 3, 'sort by status');
    doc.getElementById('nextPage').click();
    await waitFor(() => state.searches.length === 4, 'next page');
    assert.equal(queryOf(state.searches[3]).page, '2');

    pressEnter(window, doc.getElementById('filterProcess'));
    await waitFor(() => state.searches.length === 5, 'Enter');
    assert.deepEqual(queryOf(state.searches[4]), { dateFrom: day, dateTo: day, page: '1', pageSize: '20', sortBy: 'status', sortDir: 'asc' });
  } finally {
    await page.close();
  }
});

test('process log: Enter in a filter never cancels or clears, and Enter on the Clear or Cancel button does not search', async () => {
  const state = { items: [processLogRow(1, 31, 'Started')] };
  const page = await openProcessLog(state);
  try {
    const { window, document: doc } = page;
    await waitFor(() => cellText(gridRows(doc)[0], 0) === '1', 'started process');
    gridRows(doc)[0].click();
    assert.equal(doc.getElementById('btnCancel').disabled, false);
    doc.getElementById('filterProcess').value = 'Purge';

    pressEnter(window, doc.getElementById('filterProcess'));
    await waitFor(() => state.searches.length === 2, 'search after Enter');
    await settle();
    assert.deepEqual(state.posts, []);
    assert.equal(doc.getElementById('filterProcess').value, 'Purge');

    pressEnter(window, doc.getElementById('btnClear'));
    pressEnter(window, doc.getElementById('btnCancel'));
    await settle(100);
    assert.equal(state.searches.length, 2);
    assert.deepEqual(state.posts, []);
    assert.equal(doc.getElementById('filterProcess').value, 'Purge');
  } finally {
    await page.close();
  }
});

for (const [name, field, warning] of [
  ['tasks', 'filterTaskId', 'Please enter at least one search criteria.'],
  ['notes', 'fltContractId', 'Provide more search criteria before proceeding.']
]) {
  test(`${name}: Enter without any criteria shows the same warning as Search and does not search`, async () => {
    const { page, searches } = await openSearchPage(searchPage(name), { fillFilters: false });
    try {
      const { window, document: doc } = page;
      pressEnter(window, doc.getElementById(field));
      doc.getElementById('btnSearch').click();
      await settle(100);
      assert.equal(searches.length, 0);
      assert.deepEqual(page.toasts.filter(t => t.type === 'warning').map(t => t.message), [warning, warning]);
    } finally {
      await page.close();
    }
  });
}

// ---------------------------------------------------------------------------------------------------------------
// Grid filter toolbars: every grid page lays out its filters with the shared toolbar of app-modern.css
// ---------------------------------------------------------------------------------------------------------------

// [page, toolbar, filter controls in their order, action buttons in their order]
const filterToolbars = [
  ['contracts.html', '#contractsFilters', ['txtContractId', 'ddlState', 'txtName', 'dtFrom', 'dtTo'], ['btnSearch', 'btnClear']],
  ['eventlog.html', '#eventlogContent .mod-filters', ['typeFilter', 'fromDate', 'toDate'], ['searchBtn', 'clearBtn']],
  ['notes.html', '#notesFilters', ['fltContractId', 'fltProductId'], ['btnSearch', 'btnClear']],
  ['processlog.html', '#processLogFilters', ['filterProcess', 'filterStatus', 'filterDateFrom', 'filterDateTo'], ['btnSearch', 'btnClear', 'btnCancel']],
  ['products.html', '#productsFilters', ['fltQuery', 'fltStore'], ['btnSearch', 'btnClear']],
  ['tasks.html', '#tasksFilters', ['filterTaskId', 'filterContractId', 'filterPriority', 'filterStatus'], ['btnSearch', 'btnClean']],
  ['users.html', 'main .mod-filters', ['fltName', 'fltEmail', 'fltTeam'], ['btnSearch', 'btnClear']]
];
// Tailwind layout utilities only exist in the generated dist/output.css, which is not in the repository; sr-only hides a label
const tailwindLayout = /^([a-z]+:)?(grid|grid-cols-\d+|col-span-\d+|col-start-\d+|flex|flex-wrap|gap(-[xy])?-\d+|w-(\d+|full|auto)|ml-auto|justify-\w+|items-\w+|self-\w+|sr-only)$/;

for (const [html, toolbar, filters, actions] of filterToolbars) {
  test(`filter toolbar of ${html}: every filter has a visible label, the grid has a column per filter and the actions come last`, () => {
    const { document: doc } = new JSDOM(read(html)).window;
    assert.ok(doc.querySelector('link[rel="stylesheet"][href="/css/app-modern.css"]'), 'the page loads the shared toolbar styles');
    const card = doc.querySelector(toolbar);
    assert.ok(card.classList.contains('mod-filters'));
    const grid = card.querySelector(':scope > .mod-filters-grid');
    assert.ok(grid.classList.contains(`mod-filters-cols-${filters.length}`), 'the column class matches the number of filters');
    assert.match(read('css/app-modern.css'), new RegExp(`\\.mod-filters-cols-${filters.length} \\{ grid-template-columns`), 'app-modern.css lays out that many filters');

    const cells = [...grid.children];
    assert.deepEqual(cells.map(c => c.className), [...filters.map(() => 'mod-filter'), 'mod-filters-actions'], 'only the filters, then the actions');
    filters.forEach((id, i) => {
      const control = cells[i].querySelector('input, select');
      const label = cells[i].querySelector('label');
      assert.equal(control.id, id, 'the filters keep their order');
      assert.deepEqual([...control.labels], [label], `${id} has one label`);
      assert.ok(label.classList.contains('mod-filter-label') && label.textContent.trim(), `${id}: a visible label that names the filter`);
    });
    assert.deepEqual([...cells.at(-1).querySelectorAll('button')].map(b => b.id), actions, 'Search first, then the other actions');
    const ids = [...doc.querySelectorAll('[id]')].map(e => e.id);
    assert.deepEqual(ids.filter((id, i) => ids.indexOf(id) !== i), [], 'no duplicate ids');

    // The layout works without dist/output.css, and no page-specific CSS sizes this toolbar differently from the others
    for (const el of card.querySelectorAll('*')) assert.deepEqual([...el.classList].filter(c => tailwindLayout.test(c)), [], `<${el.tagName.toLowerCase()} id="${el.id}">`);
    const pageCss = [...doc.querySelectorAll('style')].map(s => s.textContent).concat(
      [...doc.querySelectorAll('link[rel="stylesheet"][href^="/css/"]')].map(l => l.getAttribute('href').slice(1))
        .filter(path => path !== 'css/app-modern.css' && existsSync(new URL(path, wwwroot))).map(read)).join('\n');
    for (const id of [card.id, ...filters, ...actions].filter(Boolean)) assert.doesNotMatch(pageCss, new RegExp(`#${id}(?![\\w-])`), `page CSS for #${id}`);
  });
}

// ---------------------------------------------------------------------------------------------------------------
// Contracts grid: Contract ID filter (bug 9), sorting (bug 10) and Refunded Date column (bug 11)
// ---------------------------------------------------------------------------------------------------------------

const contractIdWarning = 'Contract ID must be a positive whole number.';

function contractGridRow(id, overrides = {}) {
  return {
    id, customerFullName: 'Ana Test', amount: 100, amtMatched: 100, contractState: 'Cancelled', contractStateText: 'Cancelled',
    entryDate: '2026-01-01 10:00:00', deliveredDate: '', writtenOffDate: '', rejectedDate: '', cancelledDate: '2026-01-05 09:00:00', refundedDate: '',
    ...overrides
  };
}

async function openContractsGrid(rows, { totalPages = 1, respond } = {}) {
  const searches = [];
  const exports = [];
  const page = await loadPage({
    html: 'contracts.html', url: 'http://localhost/contracts', scripts: ['js/shared.js', 'js/contracts.js'],
    storage: { isLoggedIn: 'true', roleId: '8' },
    route: (method, url) => {
      if (url.startsWith('/whoami')) return whoamiAdmin();
      if (method === 'GET' && url.startsWith('/api/contracts/export')) {
        exports.push(url);
        return { ok: true, status: 200, statusText: '', headers: { get: () => 'text/csv' }, blob: async () => ({}) };
      }
      if (method === 'GET' && url.startsWith('/api/contracts?')) {
        searches.push(url);
        return respond?.(url) ?? jsonResponse({ items: rows, totalCount: rows.length * totalPages, totalPages });
      }
      return undefined;
    }
  });
  await whenReady(page, () => searches.length >= 1 && page.document.querySelectorAll('#grid tbody tr td').length > 1, 'contracts grid');
  return { page, searches, exports };
}

test('contracts: Contract ID is the first filter, combines with the other filters, keeps sorting and paging, and Clear empties it', async () => {
  const { page, searches } = await openContractsGrid([contractGridRow(31)], { totalPages: 2 });
  try {
    const doc = page.document;
    const first = doc.querySelector('#contractsFilters input, #contractsFilters select');
    assert.equal(first.id, 'txtContractId');
    assert.ok(first.classList.contains('input') && first.classList.contains('input-sm') && first.classList.contains('input-bordered'));
    const last = () => queryOf(searches.at(-1));
    const run = async (action, what) => { const count = searches.length; action(); await waitFor(() => searches.length === count + 1, what); };

    await run(() => doc.getElementById('btnSearch').click(), 'search without an ID');
    assert.equal('contractId' in last(), false);

    doc.getElementById('txtContractId').value = ' 31 ';
    doc.getElementById('ddlState').value = 'Cancelled';
    await run(() => doc.getElementById('btnSearch').click(), 'search with an ID');
    assert.equal(last().contractId, '31');
    assert.equal(last().state, 'Cancelled');
    assert.equal(last().page, '1');

    await run(() => doc.querySelectorAll('#grid thead th')[10].click(), 'sort');
    assert.deepEqual([last().contractId, last().sortBy, last().sortDir], ['31', 'refundedDate', 'asc']);
    await run(() => doc.getElementById('nextPage').click(), 'next page');
    assert.deepEqual([last().contractId, last().sortBy, last().page], ['31', 'refundedDate', '2']);

    await run(() => doc.getElementById('btnClear').click(), 'search after Clear');
    assert.equal(doc.getElementById('txtContractId').value, '');
    assert.equal('contractId' in last(), false);
  } finally {
    await page.close();
  }
});

test('contracts: a Contract ID search shows only the contract the server returned, and an older, slower search cannot replace it', async () => {
  // The search without an ID (e.g. the dates entered first) is slow, like a count over every contract of a year, and answers last
  let answerOlderSearch;
  const { page, searches } = await openContractsGrid([contractGridRow(31)], {
    respond: (url) => {
      const query = queryOf(url);
      if (query.contractId === '1001266') return jsonResponse({ items: [contractGridRow(1001266)], totalCount: 1, totalPages: 1 });
      if (query.fromDate === '2026-01-01') return new Promise(resolve => {
        answerOlderSearch = () => resolve(jsonResponse({ items: [contractGridRow(1001267), contractGridRow(1232)], totalCount: 901141, totalPages: 90115 }));
      });
      return undefined;
    }
  });
  try {
    const doc = page.document;
    const shownIds = () => gridRows(doc).map(row => cellText(row, 0));
    doc.getElementById('dtFrom').value = '2026-01-01';
    doc.getElementById('dtTo').value = '2027-01-01';
    doc.getElementById('btnSearch').click();
    await waitFor(() => searches.length === 2, 'search without an ID');

    doc.getElementById('txtContractId').value = '1001266';
    doc.getElementById('ddlState').value = 'Cancelled';
    doc.getElementById('txtName').value = 'Ana';
    doc.getElementById('btnSearch').click();
    await waitFor(() => searches.length === 3, 'search with the ID');
    assert.deepEqual(queryOf(searches[2]), { page: '1', pageSize: '10', contractId: '1001266', state: 'Cancelled', name: 'Ana', fromDate: '2026-01-01', toDate: '2027-01-01' });
    await waitFor(() => shownIds().join() === '1001266', 'the contract with the ID');

    answerOlderSearch();
    await settle(100);
    assert.deepEqual(shownIds(), ['1001266']);
    assert.equal(doc.getElementById('pageCountInfo').textContent, 'Total records: 1');
    assert.equal(doc.getElementById('pageInfo').textContent, 'Page 1 of 1');
    assert.deepEqual([doc.getElementById('prevPage').disabled, doc.getElementById('nextPage').disabled], [true, true]);
    assert.ok(doc.getElementById('loadingOverlay').classList.contains('hidden'));
  } finally {
    await page.close();
  }
});

test('contracts: a search refused for an invalid Contract ID also discards an older search that is still running', async () => {
  let answerOlderSearch;
  const { page, searches, exports } = await openContractsGrid([contractGridRow(31)], {
    respond: (url) => {
      const query = queryOf(url);
      if (query.fromDate === '2026-01-01' && !query.contractId) return new Promise(resolve => {
        answerOlderSearch = () => resolve(jsonResponse({ items: [contractGridRow(1001267), contractGridRow(1232)], totalCount: 901141, totalPages: 90115 }));
      });
      return undefined;
    }
  });
  try {
    const { window, document: doc } = page;
    window.URL.createObjectURL = () => 'blob:contracts';
    window.URL.revokeObjectURL = () => {};
    window.HTMLAnchorElement.prototype.click = function () {};
    const shown = () => ({ ids: gridRows(doc).map(row => cellText(row, 0)), total: doc.getElementById('pageCountInfo').textContent, pager: doc.getElementById('pageInfo').textContent });
    const loading = () => !doc.getElementById('loadingOverlay').classList.contains('hidden');
    const warnings = () => page.toasts.filter(t => t.type === 'warning' && t.message === contractIdWarning).length;
    const before = shown();
    doc.getElementById('dtFrom').value = '2026-01-01';
    doc.getElementById('dtTo').value = '2027-01-01';
    doc.getElementById('btnSearch').click();
    await waitFor(() => searches.length === 2 && loading(), 'search without an ID');

    doc.getElementById('txtContractId').value = 'abc';
    doc.getElementById('btnSearch').click();
    await waitFor(() => warnings() === 1, 'Contract ID warning');
    assert.equal(loading(), false);

    answerOlderSearch();
    await settle(100);
    assert.deepEqual(shown(), before);

    // Sorting and Export with the invalid ID are refused the same way and show nothing new
    doc.querySelectorAll('#grid thead th')[0].click();
    doc.getElementById('exportBtn').click();
    await settle(100);
    assert.equal(warnings(), 3);
    assert.deepEqual([searches.length, exports.length], [2, 0]);
    assert.deepEqual(shown(), before);
    assert.equal(loading(), false);

    // A later valid search works, and Clear searches without the ID again
    doc.getElementById('txtContractId').value = '31';
    doc.getElementById('btnSearch').click();
    await waitFor(() => searches.length === 3 && !loading(), 'search with a valid ID');
    assert.equal(queryOf(searches[2]).contractId, '31');
    assert.deepEqual(shown().ids, ['31']);
    doc.getElementById('btnClear').click();
    await waitFor(() => searches.length === 4, 'search after Clear');
    assert.equal('contractId' in queryOf(searches[3]), false);
  } finally {
    await page.close();
  }
});

// The values of ContractIdFilterTests (C#): the page rejects and accepts the same Contract IDs as the API
const invalidContractIds = ['abc', '12a', '1.5', '1,000', '-3', '+3', '0', '1e3', '0x1F', '2147483648', '99999999999', '1 2', '١٢',
  '1 OR 1=1', '1; DROP TABLE dbo.contract'];
const validContractIds = [['31', '31'], [' 42 ', '42'], ['007', '007'], ['2147483647', '2147483647']];

test('contracts: an invalid Contract ID is reported and nothing is searched, by Search or by Enter', async () => {
  const { page, searches } = await openSearchPage(searchPage('contracts'), { fillFilters: false });
  try {
    const { window, document: doc } = page;
    const before = searches.length;
    for (const value of invalidContractIds) {
      doc.getElementById('txtContractId').value = value;
      doc.getElementById('btnSearch').click();
      pressEnter(window, doc.getElementById('txtContractId'));
    }
    await settle(100);
    assert.equal(searches.length, before);
    const warnings = page.toasts.filter(t => t.type === 'warning');
    assert.equal(warnings.length, invalidContractIds.length * 2);
    assert.ok(warnings.every(t => t.message === contractIdWarning));
  } finally {
    await page.close();
  }
});

test('contracts: a valid Contract ID is searched without surrounding spaces, and a blank one does not restrict the search', async () => {
  const { page, searches } = await openSearchPage(searchPage('contracts'), { fillFilters: false });
  try {
    const doc = page.document;
    for (const [value, sent] of [...validContractIds, ['   ', undefined], ['', undefined]]) {
      const count = searches.length;
      doc.getElementById('txtContractId').value = value;
      doc.getElementById('btnSearch').click();
      await waitFor(() => searches.length === count + 1, `search for "${value}"`);
      assert.equal(queryOf(searches.at(-1)).contractId, sent, `"${value}"`);
    }
    assert.equal(page.toasts.filter(t => t.type === 'warning').length, 0);
  } finally {
    await page.close();
  }
});

test('contracts: Export sends the Contract ID filter, and an invalid one is reported instead of exported', async () => {
  const { page, exports } = await openContractsGrid([contractGridRow(31)]);
  try {
    const { window, document: doc } = page;
    window.URL.createObjectURL = () => 'blob:contracts';
    window.URL.revokeObjectURL = () => {};
    window.HTMLAnchorElement.prototype.click = function () {};
    doc.getElementById('txtContractId').value = '31';
    doc.getElementById('exportBtn').click();
    await waitFor(() => exports.length === 1, 'export');
    assert.equal(queryOf(exports[0]).contractId, '31');

    doc.getElementById('txtContractId').value = '3x';
    doc.getElementById('exportBtn').click();
    await settle(100);
    assert.equal(exports.length, 1);
    assert.ok(page.toasts.some(t => t.type === 'warning' && t.message === contractIdWarning));
  } finally {
    await page.close();
  }
});

test('contracts: the Refunded Date column shows the refunded date, and stays empty without one', async () => {
  const { page } = await openContractsGrid([contractGridRow(31, { refundedDate: '2026-02-03 14:15:16' }), contractGridRow(32)]);
  try {
    const doc = page.document;
    const headers = Array.from(doc.querySelectorAll('#grid thead th')).map(th => th.firstChild.textContent.trim());
    assert.equal(headers.length, 11);
    assert.equal(headers[10], 'Refunded Date');
    const rows = gridRows(doc);
    assert.ok(rows.every(r => r.querySelectorAll('td').length === 11), 'every row has a cell for every column');
    assert.equal(cellText(rows[0], 10), '2026-02-03 14:15:16');
    assert.equal(cellText(rows[0], 9), '2026-01-05 09:00:00');
    assert.equal(cellText(rows[1], 10), '');
  } finally {
    await page.close();
  }
});

test('contracts: every column header sorts on the server from page 1, ascending then descending', async () => {
  const { page, searches } = await openContractsGrid([contractGridRow(31), contractGridRow(32)], { totalPages: 3 });
  try {
    const doc = page.document;
    const header = (index) => doc.querySelectorAll('#grid thead th')[index];
    const keys = ['id', 'allocationStatus', 'customerFullName', 'amount', 'contractState', 'entryDate',
      'deliveredDate', 'writtenOffDate', 'rejectedDate', 'cancelledDate', 'refundedDate'];
    assert.equal(doc.querySelectorAll('#grid thead th').length, keys.length);
    for (const [index, key] of keys.entries()) {
      let count = searches.length;
      doc.getElementById('nextPage').click();
      await waitFor(() => searches.length === count + 1, 'page 2');
      assert.equal(queryOf(searches.at(-1)).page, '2');

      for (const dir of ['asc', 'desc']) {
        count = searches.length;
        header(index).click();
        await waitFor(() => searches.length === count + 1, `${key} ${dir}`);
        const query = queryOf(searches.at(-1));
        assert.deepEqual([query.sortBy, query.sortDir, query.page], [key, dir, '1'], key);
        const indicator = dir === 'asc' ? ' ▲' : ' ▼';
        await waitFor(() => header(index).querySelector('.sort-indicator')?.textContent === indicator, `${key} ${dir} indicator`);
        assert.equal(header(index).style.cursor, 'pointer');
      }
    }
  } finally {
    await page.close();
  }
});

test('contracts: Allocation Status sorts on the server, and rows keep the order the server sorted them in', async () => {
  // The server's answer for Allocation Status descending: fully allocated ("[ ]") first; the grid must not reorder the page
  const rows = [contractGridRow(35, { amount: 50, amtMatched: 50 }), contractGridRow(31, { amount: 80, amtMatched: 20 }), contractGridRow(33, { amount: 10, amtMatched: 0 })];
  const { page, searches } = await openContractsGrid(rows);
  try {
    const doc = page.document;
    const allocation = doc.querySelectorAll('#grid thead th')[1];
    for (const dir of ['asc', 'desc']) {
      const count = searches.length;
      doc.querySelectorAll('#grid thead th')[1].click();
      await waitFor(() => searches.length === count + 1, `allocation status ${dir}`);
      assert.deepEqual([queryOf(searches.at(-1)).sortBy, queryOf(searches.at(-1)).sortDir], ['allocationStatus', dir]);
    }
    await settle();
    assert.equal(allocation.style.cursor, 'pointer');
    // Sorting is done by the database for all pages; the grid shows the rows as received
    assert.deepEqual(gridRows(doc).map(r => cellText(r, 0)), ['35', '31', '33']);
    assert.deepEqual(gridRows(doc).map(r => cellText(r, 1)), ['[ ]', '[ ', '[ ']);
  } finally {
    await page.close();
  }
});

// ---------------------------------------------------------------------------------------------------------------
// Product details: the Inventory three-dot menu (bug 13) and deactivating a product note (bug 14)
// ---------------------------------------------------------------------------------------------------------------

// The element a browser hits at the position of `element`. The /dist/output.css build (daisyUI 5) has
// .dropdown:not(.dropdown-close):focus-within > [tabindex]:first-child { pointer-events: none } (the same for .dropdown-open), so a
// dropdown trigger with a tabindex stops receiving the pointer once it is focused or open and the .dropdown behind it is hit instead
// (measured in Chromium). jsdom does no hit testing and does not match :focus-within, so the rule is applied here.
function underPointer(element) {
  const dropdown = element.parentElement;
  const triggerWithoutPointerEvents = !!dropdown && dropdown.classList.contains('dropdown') && !dropdown.classList.contains('dropdown-close')
    && element.matches('[tabindex]:first-child')
    && (dropdown.classList.contains('dropdown-open') || dropdown.contains(element.ownerDocument.activeElement));
  return triggerWithoutPointerEvents ? dropdown : element;
}

// A mouse click as a browser delivers it: pointerdown and mousedown where the pointer is (mousedown focuses the nearest focusable
// element), pointerup and mouseup where it is at release, then click on the innermost element that contains both
function realClick(window, element) {
  const init = { bubbles: true, cancelable: true, composed: true, view: window, button: 0 };
  const pressed = underPointer(element);
  pressed.dispatchEvent(new window.PointerEvent('pointerdown', { ...init, buttons: 1, pointerType: 'mouse', isPrimary: true }));
  if (pressed.dispatchEvent(new window.MouseEvent('mousedown', { ...init, buttons: 1, detail: 1 }))) {
    const focusable = pressed.closest('button:not([disabled]), a[href], input, select, textarea, [tabindex]');
    if (focusable) focusable.focus(); else window.document.activeElement?.blur();
  }
  const released = underPointer(element);
  released.dispatchEvent(new window.PointerEvent('pointerup', { ...init, pointerType: 'mouse', isPrimary: true }));
  released.dispatchEvent(new window.MouseEvent('mouseup', { ...init, detail: 1 }));
  let target = pressed;
  while (!target.contains(released)) target = target.parentElement;
  target.dispatchEvent(new window.MouseEvent('click', { ...init, detail: 1 }));
}

function productVariant(id, overrides = {}) {
  const n = id - 200;
  return {
    id, size: `S${String(n).padStart(2, '0')}`, color: n % 2 ? 'Blue' : 'Red', amount: 100 + n, isActive: true, photoFileName: '',
    qtyStore1: n, qtyStore2: n, qtyStore1Stamp: 0, qtyStore2Stamp: 0, stamp: 0, ...overrides
  };
}

// Product 7 with twelve inventory rows (two pages; 203 is inactive), a main note (11) and another note (12)
function newProductState(overrides = {}) {
  return {
    variants: Array.from({ length: 12 }, (_, i) => productVariant(201 + i, i === 2 ? { isActive: false } : {})),
    notes: [
      { id: 11, subject: 'Main subject', comment: 'Main comment', text: 'Main comment', isMain: true, isActive: true, inputDt: '2026-01-02 10:00:00', inputUserCode: 'admin', stamp: 4 },
      { id: 12, subject: 'Care', comment: 'Wash cold', text: 'Wash cold', isMain: false, isActive: true, inputDt: '2026-01-01 10:00:00', inputUserCode: 'admin', stamp: 5 }
    ],
    productLoads: [], noteLoads: 0, variantActions: [], noteUpdates: [], otherWrites: [],
    ...overrides
  };
}

function productRoute(state) {
  return (method, url, body) => {
    if (url.startsWith('/whoami')) return whoamiAdmin();
    const path = url.split('?')[0];
    if (method === 'GET' && path === '/api/products/7') {
      state.productLoads.push(url);
      const { sortBy, sortDir } = queryOf(url);
      const variants = state.variants.map(v => ({ ...v }));
      if (sortBy) variants.sort((a, b) => (a[sortBy] < b[sortBy] ? -1 : a[sortBy] > b[sortBy] ? 1 : 0) * (sortDir === 'desc' ? -1 : 1));
      return jsonResponse({ id: 7, name: 'Dress', isActive: true, stamp: 3, inputDt: '2026-01-01 09:00:00', variants });
    }
    if (method === 'GET' && path === '/api/products/7/notes') {
      state.noteLoads++;
      return jsonResponse({ items: state.notes.map(n => ({ ...n })), totalCount: state.notes.length, totalPages: 1 });
    }
    const variantAction = path.match(/^\/api\/product-variants\/(\d+)\/(activate|deactivate|delete)$/);
    if (method === 'POST' && variantAction) {
      const [, id, action] = variantAction;
      state.variantActions.push(`${action} ${id}`);
      if (state.refuseVariantActions) return emptyResponse(403);
      if (action === 'delete') state.variants = state.variants.filter(v => v.id !== Number(id));
      else state.variants.find(v => v.id === Number(id)).isActive = action === 'activate';
      return jsonResponse({ success: true, message: `Product Inventory has been successfully ${action}d.` });
    }
    const noteUpdate = path.match(/^\/api\/notes\/(\d+)$/);
    if (method === 'PUT' && noteUpdate) {
      const id = Number(noteUpdate[1]);
      state.noteUpdates.push({ id, body });
      if (state.refuseNoteUpdate) return state.refuseNoteUpdate();
      const note = state.notes.find(n => n.id === id);
      // Like the server: only a request with the note's current stamp changes it
      if (body.Stamp !== note.stamp) {
        return jsonResponse({ success: false, message: `Your changes to note ${id} cannot be saved because another user has changed it. You need to discard your changes and reapply them.` });
      }
      if ('IsActive' in body) note.isActive = body.IsActive;
      if ('Subject' in body) note.subject = body.Subject;
      if ('Comment' in body) { note.comment = body.Comment; note.text = body.Comment; }
      note.stamp++;
      return jsonResponse({ success: true, id, stamp: note.stamp });
    }
    if (method !== 'GET') state.otherWrites.push(`${method} ${url}`);
    return undefined;
  };
}

async function openProductDetails(state) {
  const page = await loadPage({
    html: 'product-details.html', url: 'http://localhost/products/7', scripts: ['js/shared.js', 'js/product-details.js'],
    storage: { isLoggedIn: 'true', roleId: '8' }, route: productRoute(state)
  });
  return whenReady(page, () => state.noteLoads >= 1 && variantRow(page.document, 201), 'product details');
}

const variantRow = (doc, id) => doc.querySelector(`#variantsTable tbody tr[data-vid="${id}"]`);
const variantRows = (doc) => Array.from(doc.querySelectorAll('#variantsTable tbody tr[data-vid]'));
const inventoryMenuOpen = (doc) => !doc.getElementById('variantsMenuContent').classList.contains('hidden')
  && doc.getElementById('variantsMenu').classList.contains('dropdown-open');
// The menu entries a user can choose: shown and not disabled
const inventoryMenuActions = (doc) => Array.from(doc.querySelectorAll('#variantsMenuContent a'))
  .filter(a => !a.classList.contains('hidden') && !a.classList.contains('pointer-events-none'))
  .map(a => a.textContent.trim().split(/\s+/).pop());
const noteRow = (doc, id) => doc.querySelector(`#notesTable tbody tr[data-nid="${id}"]`);
const noteRowIds = (doc) => Array.from(doc.querySelectorAll('#notesTable tbody tr[data-nid]')).map(r => r.getAttribute('data-nid'));

test('product details: a real click on the Inventory three-dot button opens the menu with the actions of the selected row, and the action targets that row', async () => {
  const state = newProductState();
  const page = await openProductDetails(state);
  try {
    const { document: doc, window } = page;
    const button = doc.getElementById('variantsMenuButton');
    realClick(window, variantRow(doc, 202));
    assert.ok(variantRow(doc, 202).classList.contains('active'));
    assert.equal(inventoryMenuOpen(doc), false);

    realClick(window, button);

    assert.ok(inventoryMenuOpen(doc), 'the menu opens');
    assert.equal(button.getAttribute('aria-expanded'), 'true');
    assert.deepEqual(inventoryMenuActions(doc), ['Deactivate', 'Delete']);

    realClick(window, doc.getElementById('menuDeactivateVariant'));

    assert.equal(inventoryMenuOpen(doc), false, 'choosing an action closes the menu');
    await waitFor(() => state.productLoads.length === 2, 'grid refresh');
    await settle();
    assert.deepEqual(state.variantActions, ['deactivate 202']);
    assert.equal(cellText(variantRow(doc, 202), 6), 'Inactive');
    assert.equal(cellText(variantRow(doc, 201), 6), 'Active');
    assert.ok(page.toasts.some(t => t.type === 'info' && t.message === 'Product Inventory has been successfully deactivated.'));
    assert.deepEqual(errorToasts(page), []);
    assert.deepEqual(page.pageErrors, []);
  } finally {
    await page.close();
  }
});

test('product details: another selected Inventory row retargets the menu, which closes on a click outside, Escape, the button and an action', async () => {
  const state = newProductState();
  const page = await openProductDetails(state);
  try {
    const { document: doc, window } = page;
    const button = doc.getElementById('variantsMenuButton');
    realClick(window, variantRow(doc, 202));
    realClick(window, button);
    assert.deepEqual(inventoryMenuActions(doc), ['Deactivate', 'Delete']);

    // Selecting the inactive row is a click outside the menu: it closes, and opens again with that row's actions
    realClick(window, variantRow(doc, 203));
    assert.equal(inventoryMenuOpen(doc), false);
    realClick(window, button);
    assert.ok(inventoryMenuOpen(doc));
    assert.deepEqual(inventoryMenuActions(doc), ['Activate', 'Delete']);
    doc.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    assert.equal(inventoryMenuOpen(doc), false);
    realClick(window, button);
    realClick(window, button);
    assert.equal(inventoryMenuOpen(doc), false);
    assert.equal(button.getAttribute('aria-expanded'), 'false');
    // Keyboard: Enter or Space on the focused button clicks it
    button.focus();
    button.click();
    assert.ok(inventoryMenuOpen(doc));
    realClick(window, doc.getElementById('menuActivateVariant'));
    assert.equal(inventoryMenuOpen(doc), false);

    await waitFor(() => state.variantActions.length === 1, 'activate request');
    await settle();
    assert.deepEqual(state.variantActions, ['activate 203']);
  } finally {
    await page.close();
  }
});

test('product details: without a selected Inventory row, or once the selected row was deleted, the menu offers no action and none runs', async () => {
  const state = newProductState();
  const page = await openProductDetails(state);
  try {
    const { document: doc, window } = page;
    const button = doc.getElementById('variantsMenuButton');
    realClick(window, button);
    assert.ok(inventoryMenuOpen(doc));
    assert.deepEqual(inventoryMenuActions(doc), []);
    doc.getElementById('menuDeleteVariant').click();
    await settle();
    assert.deepEqual(state.variantActions, []);
    assert.ok(page.toasts.some(t => t.type === 'warning' && t.message === 'Please select an inventory row first.'));

    realClick(window, variantRow(doc, 205));
    realClick(window, button);
    realClick(window, doc.getElementById('menuDeleteVariant'));
    const dialog = doc.getElementById('variantDeleteConfirm');
    await waitFor(() => isOpen(dialog), 'delete confirmation');
    doc.getElementById('variantConfirmOk').click();
    await waitFor(() => state.productLoads.length === 2, 'grid refresh');
    await settle();
    assert.deepEqual(state.variantActions, ['delete 205']);
    assert.equal(variantRow(doc, 205), null);

    // The deleted row is no longer selected: the menu offers nothing for it
    realClick(window, button);
    assert.ok(inventoryMenuOpen(doc));
    assert.deepEqual(inventoryMenuActions(doc), []);
    doc.getElementById('menuDeactivateVariant').click();
    doc.getElementById('menuDeleteVariant').click();
    await settle();
    assert.deepEqual(state.variantActions, ['delete 205']);
  } finally {
    await page.close();
  }
});

test('product details: the Inventory menu keeps working after sorting and paging, and acts on the row selected there', async () => {
  const state = newProductState();
  const page = await openProductDetails(state);
  try {
    const { document: doc, window } = page;
    const button = doc.getElementById('variantsMenuButton');
    for (const dir of ['asc', 'desc']) {
      const loads = state.productLoads.length;
      realClick(window, doc.querySelector('#variantsTable thead th'));
      await waitFor(() => state.productLoads.length === loads + 1, `sort by size ${dir}`);
      assert.deepEqual([queryOf(state.productLoads.at(-1)).sortBy, queryOf(state.productLoads.at(-1)).sortDir], ['size', dir]);
    }
    await waitFor(() => variantRows(doc)[0]?.getAttribute('data-vid') === '212', 'sorted rows');
    realClick(window, variantRow(doc, 212));
    realClick(window, button);
    assert.ok(inventoryMenuOpen(doc));
    realClick(window, doc.getElementById('menuDeactivateVariant'));
    await waitFor(() => state.productLoads.length === 4, 'refresh after the action');
    await settle();

    doc.getElementById('variantsNext').click();
    assert.deepEqual(variantRows(doc).map(r => r.getAttribute('data-vid')), ['202', '201']);
    realClick(window, variantRow(doc, 201));
    realClick(window, button);
    assert.ok(inventoryMenuOpen(doc));
    assert.deepEqual(inventoryMenuActions(doc), ['Deactivate', 'Delete']);
    realClick(window, doc.getElementById('menuDeactivateVariant'));

    await waitFor(() => state.variantActions.length === 2, 'action on page 2');
    assert.deepEqual(state.variantActions, ['deactivate 212', 'deactivate 201']);
  } finally {
    await page.close();
  }
});

test('product details: an Inventory action the server refuses shows no success and leaves the row as it was', async () => {
  const state = newProductState({ refuseVariantActions: true });
  const page = await openProductDetails(state);
  try {
    const { document: doc, window } = page;
    realClick(window, variantRow(doc, 204));
    realClick(window, doc.getElementById('variantsMenuButton'));
    assert.ok(inventoryMenuOpen(doc));
    realClick(window, doc.getElementById('menuDeactivateVariant'));

    await waitFor(() => state.variantActions.length === 1, 'deactivate request');
    await settle();
    assert.deepEqual(state.variantActions, ['deactivate 204']);
    assert.equal(page.toasts.some(t => t.type === 'info'), false);
    assert.equal(cellText(variantRow(doc, 204), 6), 'Active');
    assert.equal(inventoryMenuOpen(doc), false);
  } finally {
    await page.close();
  }
});

test('product details: an Inventory selection lasts only while its row is shown: paging or sorting it away clears it', async () => {
  const state = newProductState();
  const page = await openProductDetails(state);
  try {
    const { document: doc, window } = page;
    const button = doc.getElementById('variantsMenuButton');
    const selected = () => variantRows(doc).filter(r => r.classList.contains('active')).map(r => r.getAttribute('data-vid'));
    const openDisabled = () => doc.getElementById('btnOpenVariant').disabled;
    const pageSize = doc.getElementById('variantsPageSizeSel');
    const setPageSize = (value) => { pageSize.value = value; pageSize.dispatchEvent(new window.Event('change', { bubbles: true })); };

    // Another page: the row selected on page 1 is no longer selected, so nothing can act on it
    realClick(window, variantRow(doc, 202));
    doc.getElementById('variantsNext').click();
    assert.deepEqual(selected(), []);
    assert.equal(openDisabled(), true);
    realClick(window, button);
    assert.deepEqual(inventoryMenuActions(doc), []);
    doc.getElementById('menuDeactivateVariant').click();
    doc.getElementById('menuDeleteVariant').click();
    await settle();
    assert.deepEqual(state.variantActions, []);
    doc.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    doc.getElementById('variantsPrev').click();
    assert.deepEqual(selected(), []);

    // A larger page that still shows the row keeps it selected
    realClick(window, variantRow(doc, 204));
    setPageSize('20');
    assert.deepEqual(selected(), ['204']);
    assert.equal(openDisabled(), false);
    setPageSize('10');

    // Sorting keeps the row selected while it stays on the page and clears it when it moves to another page
    realClick(window, variantRow(doc, 201));
    realClick(window, doc.querySelector('#variantsTable thead th'));
    await waitFor(() => state.productLoads.length === 2, 'sorted ascending');
    await settle();
    assert.deepEqual(selected(), ['201']);
    realClick(window, doc.querySelector('#variantsTable thead th'));
    await waitFor(() => state.productLoads.length === 3, 'sorted descending');
    await settle();
    assert.deepEqual(selected(), []);
    assert.equal(openDisabled(), true);

    // Deactivating keeps the still shown row selected, now offering Activate
    realClick(window, variantRow(doc, 212));
    realClick(window, button);
    realClick(window, doc.getElementById('menuDeactivateVariant'));
    await waitFor(() => state.productLoads.length === 4, 'refresh after deactivating');
    await settle();
    assert.deepEqual(selected(), ['212']);
    realClick(window, button);
    assert.deepEqual(inventoryMenuActions(doc), ['Activate', 'Delete']);
    assert.deepEqual(state.variantActions, ['deactivate 212']);
  } finally {
    await page.close();
  }
});

// Opens note `id` in the note popup, clears Active and clicks Save
async function deactivateNoteInPopup(page, id) {
  const { document: doc, window } = page;
  const dialog = doc.getElementById('noteModal');
  realClick(window, noteRow(doc, id));
  doc.getElementById('btnOpenNote').click();
  await waitFor(() => isOpen(dialog), 'note popup');
  assert.equal(doc.getElementById('noteActive').checked, true);
  doc.getElementById('noteActive').checked = false;
  doc.getElementById('noteSave').click();
  return dialog;
}

test('product details: deactivating a note changes that note in place (PUT with its stamp, no POST), shows success and refreshes the grid without a duplicate', async () => {
  const state = newProductState();
  const page = await openProductDetails(state);
  try {
    const doc = page.document;
    realClick(page.window, noteRow(doc, 12));
    doc.getElementById('btnOpenNote').click();
    await waitFor(() => isOpen(doc.getElementById('noteModal')), 'note popup');
    assert.equal(doc.getElementById('noteSubject').value, 'Care');
    assert.equal(doc.getElementById('noteComment').value, 'Wash cold');
    doc.getElementById('noteCancel').click();

    const dialog = await deactivateNoteInPopup(page, 12);

    await waitFor(() => !isOpen(dialog), 'popup to close');
    await waitFor(() => state.noteLoads === 2, 'notes reload');
    await settle();
    assert.deepEqual(state.noteUpdates, [{ id: 12, body: { IsActive: false, Stamp: 5 } }]);
    assert.deepEqual(state.otherWrites, []);
    assert.deepEqual(noteRowIds(doc), ['11', '12']);
    assert.equal(cellText(noteRow(doc, 12), 3), 'Inactive');
    assert.equal(cellText(noteRow(doc, 11), 3), 'Active');
    assert.ok(page.toasts.some(t => t.type === 'info' && t.message === 'Note has been deactivated.'));
    assert.deepEqual(errorToasts(page), []);
  } finally {
    await page.close();
  }
});

test('product details: the note popup sends only the fields the user changed, so a note without a subject keeps it empty', async () => {
  // Notes saved together with a new product have no subject; the popup shows their comment as the subject
  const state = newProductState();
  state.notes.push({ id: 13, subject: '', comment: 'Saved with the product', text: 'Saved with the product', isMain: false, isActive: true, inputDt: '2026-01-01 08:00:00', inputUserCode: 'admin', stamp: 2 });
  const page = await openProductDetails(state);
  try {
    const doc = page.document;
    const dialog = await deactivateNoteInPopup(page, 13);
    await waitFor(() => !isOpen(dialog), 'popup to close');
    await waitFor(() => state.noteLoads === 2, 'notes reload');

    realClick(page.window, noteRow(doc, 12));
    doc.getElementById('btnOpenNote').click();
    await waitFor(() => isOpen(dialog), 'note popup');
    doc.getElementById('noteComment').value = 'Wash at 30 degrees';
    doc.getElementById('noteSave').click();
    await waitFor(() => state.noteUpdates.length === 2, 'second update');
    await settle();

    assert.deepEqual(state.noteUpdates, [
      { id: 13, body: { IsActive: false, Stamp: 2 } },
      { id: 12, body: { IsActive: true, Stamp: 5, Comment: 'Wash at 30 degrees' } }
    ]);
    assert.equal(state.notes.find(n => n.id === 13).subject, '');
    assert.deepEqual(state.otherWrites, []);
    assert.ok(page.toasts.some(t => t.type === 'info' && t.message === 'Note has been successfully updated.'));
  } finally {
    await page.close();
  }
});

test('product details: the main note is not deactivated: a warning, no request, the popup stays open and the note stays active', async () => {
  const state = newProductState();
  const page = await openProductDetails(state);
  try {
    const doc = page.document;

    const dialog = await deactivateNoteInPopup(page, 11);

    const warning = await waitFor(() => page.toasts.find(t => t.type === 'warning'), 'warning toast');
    assert.equal(warning.message, 'Main notes cannot be deactivated.');
    await settle();
    assert.ok(isOpen(dialog));
    assert.deepEqual(state.noteUpdates, []);
    assert.deepEqual(state.otherWrites, []);
    assert.equal(page.toasts.some(t => t.type === 'info'), false);
    assert.deepEqual(noteRowIds(doc), ['11', '12']);
    assert.equal(cellText(noteRow(doc, 11), 3), 'Active');
  } finally {
    await page.close();
  }
});

test('product details: a note change the server refuses shows why, no success, keeps the popup open and reloads the notes', async () => {
  const refusals = [
    { type: 'error', respond: () => jsonResponse({ success: false, message: 'Your changes to note 12 cannot be saved because another user has changed it. You need to discard your changes and reapply them.' }) },
    { type: 'warning', respond: () => jsonResponse({ success: false, message: 'Main notes cannot be deactivated.' }, 400) }
  ];
  for (const refusal of refusals) {
    const state = newProductState({ refuseNoteUpdate: refusal.respond });
    const page = await openProductDetails(state);
    try {
      const doc = page.document;

      const dialog = await deactivateNoteInPopup(page, 12);

      const toast = await waitFor(() => page.toasts.find(t => t.type === refusal.type), `${refusal.type} toast`);
      assert.equal(toast.message, (await refusal.respond().json()).message);
      await waitFor(() => state.noteLoads === 2, 'notes reload');
      await settle();
      assert.ok(isOpen(dialog));
      assert.equal(state.noteUpdates.length, 1);
      assert.deepEqual(state.otherWrites, []);
      assert.equal(page.toasts.some(t => t.type === 'info'), false);
      assert.deepEqual(noteRowIds(doc), ['11', '12']);
      assert.equal(cellText(noteRow(doc, 12), 3), 'Active');
    } finally {
      await page.close();
    }
  }
});

test('product details: after a stamp conflict the open popup keeps the stamp it was opened with, so only a reopened popup can save', async () => {
  const state = newProductState();
  const page = await openProductDetails(state);
  try {
    const doc = page.document;
    const dialog = doc.getElementById('noteModal');
    const note12 = () => state.notes.find(n => n.id === 12);
    const openNote12 = async () => {
      realClick(page.window, noteRow(doc, 12));
      doc.getElementById('btnOpenNote').click();
      await waitFor(() => isOpen(dialog), 'note popup');
    };
    await openNote12();
    // Another user changes the note while this popup is open
    Object.assign(note12(), { comment: 'Changed by another user', text: 'Changed by another user', stamp: 6 });
    doc.getElementById('noteActive').checked = false;

    doc.getElementById('noteSave').click();
    await waitFor(() => state.noteUpdates.length === 1 && state.noteLoads === 2, 'refused save and notes reload');
    await settle();
    assert.ok(isOpen(dialog));
    assert.equal(cellText(noteRow(doc, 12), 0), 'Changed by another user');

    // Save again without reopening: still the stamp the popup was opened with, so it is refused again
    doc.getElementById('noteSave').click();
    await waitFor(() => state.noteUpdates.length === 2, 'second save');
    await settle();
    assert.deepEqual(state.noteUpdates.map(u => u.body.Stamp), [5, 5]);
    assert.ok(isOpen(dialog));
    assert.deepEqual([note12().isActive, note12().comment, note12().stamp], [true, 'Changed by another user', 6]);
    assert.equal(page.toasts.some(t => t.type === 'info'), false);
    assert.equal(page.toasts.filter(t => t.message.includes('another user has changed it')).length, 2);

    // Reopened, the popup shows the newer note and saves with its stamp
    dialog.close();
    await openNote12();
    assert.equal(doc.getElementById('noteComment').value, 'Changed by another user');
    doc.getElementById('noteActive').checked = false;
    doc.getElementById('noteSave').click();
    await waitFor(() => !isOpen(dialog), 'popup to close');
    await settle();
    assert.deepEqual(state.noteUpdates.at(-1).body, { IsActive: false, Stamp: 6 });
    assert.deepEqual([note12().isActive, note12().comment], [false, 'Changed by another user']);
    assert.ok(page.toasts.some(t => t.type === 'info' && t.message === 'Note has been deactivated.'));
    assert.deepEqual(state.otherWrites, []);
  } finally {
    await page.close();
  }
});

test('notes: Deactivate keeps a main product note active with a warning, and sends the stamp when it deactivates another note', async () => {
  const notes = [
    { id: 11, contractId: null, productId: 7, subject: 'Main', comment: 'c', isActive: true, isMain: true, status: 'Main', inputDt: '', inputUserId: 124, inputUserCode: 'admin', stamp: 4 },
    { id: 12, contractId: null, productId: 7, subject: 'Other', comment: 'c', isActive: true, isMain: false, status: 'Active', inputDt: '', inputUserId: 124, inputUserCode: 'admin', stamp: 5 }
  ];
  const puts = [];
  let searches = 0;
  const page = await loadPage({
    html: 'notes.html', url: 'http://localhost/notes', scripts: ['js/shared.js', 'js/notes.js'],
    storage: { isLoggedIn: 'true', roleId: '8' },
    route: (method, url, body) => {
      if (url.startsWith('/whoami')) return whoamiAdmin();
      const one = url.match(/^\/api\/notes\/(\d+)$/);
      if (method === 'GET' && one) return jsonResponse(notes.find(n => n.id === Number(one[1])));
      if (method === 'GET' && url.startsWith('/api/notes?')) { searches++; return jsonResponse({ items: notes, totalCount: notes.length, totalPages: 1 }); }
      if (method === 'PUT' && one) { puts.push({ id: Number(one[1]), body }); return jsonResponse({ success: true, id: Number(one[1]) }); }
      return undefined;
    }
  });
  try {
    const doc = page.document;
    const row = (id) => Array.from(doc.querySelectorAll('#notesTable tbody tr')).find(tr => cellText(tr, 0) === String(id));
    doc.getElementById('fltProductId').value = '7';
    doc.getElementById('btnSearch').click();
    await whenReady(page, () => row(11) && row(12), 'notes');

    row(11).click();
    doc.getElementById('notesMenuDeactivate').click();
    const warning = await waitFor(() => page.toasts.find(t => t.type === 'warning'), 'warning toast');
    assert.equal(warning.message, 'Main notes cannot be deactivated.');
    await waitFor(() => searches === 2, 'grid reload after the action');
    await settle();
    assert.deepEqual(puts, []);

    row(12).click();
    doc.getElementById('notesMenuDeactivate').click();
    await waitFor(() => page.toasts.some(t => t.type === 'info' && t.message === 'Note has been deactivated.'), 'success toast');
    assert.deepEqual(puts, [{ id: 12, body: { IsActive: false, Stamp: 5 } }]);
  } finally {
    await page.close();
  }
});
