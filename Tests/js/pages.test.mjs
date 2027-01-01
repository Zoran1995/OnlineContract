// Run with: node --test "Tests/js/*.test.mjs"
// Loads real wwwroot pages and their scripts into jsdom with a fake fetch, and checks that OK/Save in popups
// closes the popup and refreshes the grid, that server errors keep the popup open, and that user content is
// rendered as text.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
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

        doc.getElementById('btnSearch').click();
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

async function openContractsGrid(rows, { totalPages = 1 } = {}) {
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
        return jsonResponse({ items: rows, totalCount: rows.length * totalPages, totalPages });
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
