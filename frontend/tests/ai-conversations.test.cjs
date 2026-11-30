const { test } = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const path = require('node:path');

function fixture() {
    const controls = new Map();
    const handlers = new Map();
    const storage = new Map();
    const requests = [];
    const loaded = [];
    let token = null;
    let busy = false;
    let rows = [];
    let detailsHook = null;
    const element = () => ({ value: '', innerHTML: '', hidden: false, events: {}, addEventListener(name, callback) { this.events[name] = callback; } });
    const container = element();
    container.querySelector = (selector) => {
        if (!controls.has(selector)) controls.set(selector, element());
        return controls.get(selector);
    };
    const window = {
        sessionStorage: { getItem: key => storage.get(key) || null, setItem: (key, value) => storage.set(key, value), removeItem: key => storage.delete(key) },
        addEventListener: (name, callback) => handlers.set(name, callback),
        restaurantAuth: { ready: Promise.resolve(), getToken: () => token, getUser: () => token ? { userId: 7 } : null },
        restaurantApi: {
            async post(url, body) {
                requests.push({ url, body });
                if (url === '/ai/guest-session') return { ready: true };
                const row = { id: 'conversation-new', title: 'Hội thoại mới' }; rows = [row, ...rows]; return row;
            },
            async get(url) {
                requests.push({ url });
                if (url.includes('/messages')) return detailsHook ? detailsHook(url) : { id: url.split('/')[3], messages: [], hasMore: false };
                return { items: rows, hasMore: false };
            }
        }
    };
    vm.runInNewContext(fs.readFileSync(path.join(__dirname, '../js/common/ai-conversations.js'), 'utf8'), { window });
    const client = window.restaurantAiConversations.mount(container, 'MenuConsult', {
        onLoad: details => loaded.push(details), onError: error => { throw error; }, isBusy: () => busy
    });
    return { client, controls, requests, loaded,
        setRows(value) { rows = value; }, setDetails(value) { detailsHook = value; },
        setBusy(value) { busy = value; },
        changeIdentity(value) { token = value; handlers.get('restaurant:auth-changed')(); }
    };
}

test('Khách được cấp phiên và tạo hội thoại; không gửi history/role/sender', async () => {
    const f = fixture();
    assert.equal(await f.client.ensure(), 'conversation-new');
    assert.equal(f.requests.filter(x => x.url === '/ai/guest-session').length, 1);
    assert.deepEqual(JSON.parse(JSON.stringify(f.requests.find(x => x.url === '/ai/conversations').body)), { type: 'MenuConsult' });
    assert.equal(await f.client.ensure(), 'conversation-new');
    assert.equal(f.requests.filter(x => x.url === '/ai/conversations').length, 1);
});

test('Mở lại hội thoại lấy lịch sử từ server và chọn đúng hội thoại', async () => {
    const f = fixture();
    f.setRows([{ id: 'old-chat', title: 'Câu hỏi cũ' }]);
    f.setDetails(async () => ({ messages: [{ messageRole: 'assistant', content: 'Từ DB' }], hasMore: false }));
    await f.client.refresh();
    assert.equal(f.client.id, 'old-chat');
    assert.equal(f.loaded.at(-1).messages[0].content, 'Từ DB');
});

test('Đổi danh tính xóa dữ liệu đang render và không giữ hội thoại cũ', async () => {
    const f = fixture(); await f.client.ensure();
    f.changeIdentity('signed-in-test-token');
    assert.equal(f.client.id, null); assert.equal(f.loaded.at(-1), null);
    f.setRows([]); await f.client.ensure();
    assert.equal(f.requests.filter(x => x.url === '/ai/guest-session').length, 1);
});

test('Hội thoại đã hết hiệu lực không để lại lựa chọn rỗng hoặc ID cũ', async () => {
    const f = fixture(); await f.client.ensure();
    f.setRows([{ id: 'available-chat', title: 'Hội thoại còn tồn tại' }]);
    f.setDetails(async url => {
        if (url.includes('conversation-new/')) throw Object.assign(new Error('Không tồn tại'), { status: 404 });
        return { messages: [{ content: 'Lịch sử hợp lệ' }], hasMore: false };
    });
    await f.client.refresh();
    const select = f.controls.get('select');
    assert.equal(f.client.id, null);
    assert.match(select.innerHTML, /Chọn hội thoại/);
    assert.doesNotMatch(select.innerHTML, /conversation-new/);
    select.value = 'available-chat';
    await select.events.change();
    assert.equal(f.client.id, 'available-chat');
    assert.equal(f.loaded.at(-1).messages[0].content, 'Lịch sử hợp lệ');
});

test('Không tạo hội thoại mới khi đang xử lý câu hỏi', async () => {
    const f = fixture(); await f.client.ensure(); f.setBusy(true);
    await f.client.create();
    assert.equal(f.requests.filter(x => x.url === '/ai/conversations').length, 1);
});

test('Kết quả tải lịch sử đến muộn sau đổi tài khoản bị bỏ qua', async () => {
    const f = fixture(); await f.client.ensure();
    let resolve;
    f.setDetails(() => new Promise(done => { resolve = done; }));
    const pending = f.client.reload();
    f.changeIdentity('other-test-token'); f.setRows([]);
    resolve({ messages: [{ content: 'Dữ liệu cũ' }], hasMore: false });
    await pending;
    assert.equal(f.client.id, null);
    assert.equal(f.loaded.at(-1), null);
});

function apiFixture(response) {
    const requests = [];
    const window = {
        localStorage: { getItem: () => null },
        restaurantAuth: { getToken: () => 'signed-in-test-token', isPublicPage: () => true, clearSession() {}, redirectToLogin() {} }
    };
    const context = vm.createContext({ window, Headers, URLSearchParams, TextDecoder,
        fetch: async (url, options) => { requests.push({ url, options }); return response(); }
    });
    vm.runInContext(fs.readFileSync(path.join(__dirname, '../js/common/api.js'), 'utf8'), context);
    return { api: window.restaurantApi, requests };
}

test('Route AI công khai vẫn gửi JWT khi đã đăng nhập và gửi cookie phiên', async () => {
    const f = apiFixture(() => new Response('{}', { headers: { 'content-type': 'application/json' } }));
    await f.api.post('/ai/menu/consult', { conversationId: 'test' });
    assert.equal(f.requests[0].options.headers.get('Authorization'), 'Bearer signed-in-test-token');
    assert.equal(f.requests[0].options.credentials, 'include');
});

test('SSE error không bị coi là lượt chat đã hoàn tất', async () => {
    const f = apiFixture(() => new Response('event: error\ndata: {"message":"Lượt thất bại"}\n\n', { headers: { 'content-type': 'text/event-stream' } }));
    await assert.rejects(f.api.streamPost('/ai/menu/consult/stream', {}, () => {}), /Lượt thất bại/);
});
