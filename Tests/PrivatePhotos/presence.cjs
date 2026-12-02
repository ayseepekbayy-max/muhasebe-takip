const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');

const source = fs.readFileSync('Pages/Panel.cshtml', 'utf8');
const windowEvents = {};
const documentEvents = {};
const requests = [];
const timers = new Map();
const lastSeen = { dataset: { presenceUrl: '/Panel?handler=Presence' } };
let timerId = 0;
let refreshes = 0;
const context = vm.createContext({
    lastSeen,
    window: { addEventListener(name, handler) { windowEvents[name] = handler; } },
    document: { hidden: false, addEventListener(name, handler) { documentEvents[name] = handler; } },
    crypto: { randomUUID: () => 'test-tab' },
    stopped: false,
    serverOffset: 0,
    clock: new Intl.DateTimeFormat('tr-TR', { timeStyle: 'short' }),
    actionBody: () => new Map([['__RequestVerificationToken', 'test-token']]),
    fetch: async (url, options) => requests.push({ url, ...options }),
    refresh: () => refreshes++,
    setTimeout(handler, delay) {
        assert.equal(delay, 3000);
        timers.set(++timerId, handler);
        return timerId;
    },
    clearTimeout(id) { timers.delete(id); }
});

const run = code => vm.runInContext(code, context);
const section = (start, end) => source.slice(source.indexOf(start), source.indexOf(end));
run(section('const presenceUrl', 'let typingQueue').replaceAll('body.append(', 'body.set('));
run('setPresenceVisible(!document.hidden)');
assert.equal(requests[0].body.get('visible'), 'true');
const [id, tick] = timers.entries().next().value;
timers.delete(id);
tick();
assert.equal(requests[1].body.get('visible'), 'true');
context.document.hidden = true;
documentEvents.visibilitychange();
windowEvents.pagehide();
assert.equal(requests.length, 3);
assert.equal(requests[2].body.get('visible'), 'false');
assert.equal(requests[2].keepalive, true);
assert.equal(timers.size, 0);
context.document.hidden = false;
documentEvents.visibilitychange();
assert.equal(refreshes, 1);
windowEvents.pagehide();
windowEvents.pageshow({ persisted: true });
assert.equal(refreshes, 2);
assert.deepEqual(requests.map(request => request.body.get('visible')), ['true', 'true', 'false', 'true', 'false', 'true']);
for (const [index, request] of requests.entries()) {
    assert.equal(request.credentials, 'same-origin');
    assert.equal(request.body.get('__RequestVerificationToken'), 'test-token');
    assert.equal(request.body.get('sequence'), String(index + 1));
    assert.equal(request.body.get('tabId'), 'test-tab');
}

run(section('function updateLastSeen', 'updateLastSeen(lastSeen.dataset'));
run('updateLastSeen(true)');
assert.equal(lastSeen.textContent, 'Çevrimiçi');
run('updateLastSeen(false, "2026-12-02T12:00:00Z")');
assert.match(lastSeen.textContent, /Son görülme/);
run('updateLastSeen(undefined, undefined)');
assert.equal(lastSeen.hidden, true);
assert.equal(lastSeen.textContent, '');
console.log('PASS: presence lifecycle, keepalive form, heartbeat, ordering and status clearing with a simulated DOM.');
