const { test } = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const path = require('node:path');

function makeStorage(initial = {}) {
    const data = new Map(Object.entries(initial));
    return {
        getItem: (k) => data.get(k) ?? null,
        setItem: (k, v) => data.set(k, String(v)),
        removeItem: (k) => data.delete(k)
    };
}

test('api.js: /ai/menu/consult cho phép gọi ẩn danh tại public-menu, còn /ai/admin/analyze yêu cầu JWT', async () => {
    const redirects = [];
    const requests = [];
    const localStorage = makeStorage();
    const sessionStorage = makeStorage();
    const events = new EventTarget();

    const window = {
        localStorage,
        sessionStorage,
        location: Object.assign(new URL('http://localhost:5500/pages/public-menu.html'), { replace: (v) => redirects.push(String(v)) }),
        addEventListener: events.addEventListener.bind(events),
        dispatchEvent: events.dispatchEvent.bind(events),
        atob,
        setTimeout: (fn) => fn()
    };
    const document = {
        currentScript: { src: 'http://localhost:5500/js/common/auth.js' },
        body: { appendChild() {} },
        createElement: () => ({ click() {}, remove() {} })
    };

    const context = vm.createContext({
        window,
        document,
        URL,
        Headers,
        Response,
        TextDecoder,
        CustomEvent,
        fetch: async (url, options) => {
            requests.push({ url, options });
            if (url.endsWith('/stream')) {
                const sse = 'event: meta\ndata: {"resolvedPartySize":2}\n\nevent: delta\ndata: {"text":"Combo thanh đạm"}\n\nevent: done\ndata: {"answer":"Combo thanh đạm","suggestedItems":[]}\n\n';
                return new Response(sse, {
                    status: 200,
                    headers: { 'content-type': 'text/event-stream' }
                });
            }
            return new Response(JSON.stringify({ answer: 'Combo gợi ý', suggestedItems: [] }), {
                status: 200,
                headers: { 'content-type': 'application/json' }
            });
        }
    });

    for (const file of ['auth.js', 'api.js']) {
        vm.runInContext(fs.readFileSync(path.join(__dirname, '../js/common', file), 'utf8'), context, { filename: file });
    }
    await window.restaurantAuth.ready;

    const eventsSeen = [];
    await window.restaurantApi.streamPost('/ai/menu/consult/stream', { prompt: '2 người không cay' }, (evt, data) => {
        eventsSeen.push([evt, data]);
    });
    assert.equal(eventsSeen.length, 3);
    assert.equal(eventsSeen[0][0], 'meta');
    assert.equal(eventsSeen[1][1].text, 'Combo thanh đạm');
    assert.equal(eventsSeen[2][0], 'done');
    assert.equal(requests[0].options.headers.has('Authorization'), false);
    assert.equal(redirects.length, 0);

    await assert.rejects(
        window.restaurantApi.streamPost('/ai/admin/analyze/stream', { prompt: 'Doanh thu' }, () => {}),
        (err) => err.status === 401
    );
});
