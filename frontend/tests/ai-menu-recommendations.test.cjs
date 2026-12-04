const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const disclaimer = 'Gợi ý mang tính tham khảo, chưa giữ món. Khả năng phục vụ và giá được xác nhận khi đặt món.';
const result = {
    resultFormat: 'recommendations',
    aiMode: 'qwen',
    answer: `Bạn có thể tham khảo các món sau.\n\n${disclaimer}`,
    recommendations: [
        { foodId: 1, sizeId: 2, foodName: 'Gà rán', sizeName: 'S', unitPrice: 68000, categoryName: 'Món gà', reason: 'Phù hợp sở thích món giòn.' }
    ]
};

function fixture(file = 'common/ai-menu-drawer.js') {
    const elements = new Map();
    const get = key => {
        if (!elements.has(key)) elements.set(key, {
            value: '',
            innerHTML: '',
            textContent: '',
            hidden: false,
            disabled: false,
            events: {},
            open: false,
            classList: { toggle() {} },
            setAttribute() {},
            focus() {},
            addEventListener(name, fn) { this.events[name] = fn; },
            querySelector: selector => selector.startsWith('[data-turn-') ? null : get(selector.replace(/^#/, '')),
            before() {},
            showModal() { this.open = true; },
            close() { this.open = false; }
        });
        return elements.get(key);
    };
    let callbacks, final = null,
        streamHandler, streamBody;
    let resolveStream, rejectStream;
    const streamBodies = [];
    const apiCalls = [];
    const picked = [];
    const details = () => ({ messages: final ? [{ id: 'a1', messageRole: 'assistant', status: 'Completed', content: final.answer, responsePayloadJson: JSON.stringify(final) }] : [] });
    const document = {
        body: { appendChild() {} },
        getElementById: get,
        querySelector: get,
        querySelectorAll: () => [],
        addEventListener() {},
        createElement: () => get('aiMenuDrawer')
    };
    // ensureDrawerDom must create its dialog on first open.
    let exists = false;
    document.getElementById = id => id === 'aiMenuDrawer' && !exists ? null : get(id);
    document.body.appendChild = () => { exists = true; };
    const window = {
        crypto: { randomUUID: () => 'request' },
        addEventListener() {},
        restaurantAuth: { getToken: () => 'identity', hasRole: () => true },
        restaurantAiFloatingChat: {
            mount(dialog, _trigger, opened) {
                const open = () => { if (!dialog.open) { dialog.showModal(); return opened(); } };
                return { open, layout() {} };
            }
        },
        restaurantOrderCart: { canAdd: () => true, chooseSuggestedDish: async(...args) => { picked.push(args); return true; } },
        restaurantAiConversations: {
            mount(_el, _type, hooks) {
                callbacks = hooks;
                return {
                    id: 'chat',
                    ensure: async() => 'chat',
                    refresh: async() => callbacks.onLoad(details()),
                    reload: async() => callbacks.onLoad(details())
                };
            }
        },
        restaurantApi: {
            get: async(url) => { apiCalls.push(url); return {}; },
            streamPost: async(_url, body, handler) => {
                streamHandler = handler;
                streamBody = body;
                streamBodies.push(body);
                await new Promise((resolve, reject) => { resolveStream = resolve;
                    rejectStream = reject; });
            }
        }
    };
    vm.runInNewContext(fs.readFileSync(path.join(__dirname, '../js', file), 'utf8'), { window, document });
    return {
        window,
        get,
        picked,
        streamBodies,
        apiCalls,
        load(payload) { final = payload;
            callbacks.onLoad(details()); },
        start: async() => {
            if (file.startsWith('common')) await window.restaurantAiMenu.open();
            else { window.restaurantAdminAi.activate();
                await new Promise(setImmediate); }
        },
        async submit(prompt = 'Gợi ý') {
            get(file.startsWith('common') ? 'aiMenuPromptInput' : 'aiAdminPromptInput').value = prompt;
            const promise = get(file.startsWith('common') ? 'aiMenuConsultForm' : 'aiAdminForm').events.submit({ preventDefault() {} });
            await new Promise(setImmediate);
            return promise;
        },
        event: (name, data) => streamHandler(name, data),
        finish(payload) { final = payload;
            streamHandler('done', payload);
            resolveStream(); },
        fail() { rejectStream(new Error('Kết nối bị gián đoạn.')); },
        body: () => streamBody
    };
}

test('Menu waits with animation placeholder, ignores raw deltas, then renders validated cards together', async() => {
    const f = fixture();
    await f.start();
    await f.submit();
    const box = f.get('aiMenuComboContainer');
    assert.match(box.innerHTML, /Đang tìm món phù hợp/);
    assert.match(box.innerHTML, /aria-busy="true"/);
    f.event('delta', { text: 'Gà chưa kiểm kho, không được hiển thị' });
    assert.doesNotMatch(box.innerHTML, /Gà chưa kiểm kho/);
    f.finish(result);
    await new Promise(setImmediate);
    assert.match(box.innerHTML, /Gà rán/);
    assert.match(box.innerHTML, /sở thích món giòn/);
    assert.doesNotMatch(box.innerHTML, /aria-busy|×|Tạm tính/i);
    assert.doesNotMatch(box.innerHTML.replace(/<[^>]*>/g, ""), /combo/i);
    assert.equal(box.innerHTML.split(disclaimer).length - 1, 1);
    assert.equal(f.get('aiMenuChatHistory').innerHTML.split(disclaimer).length - 1, 0);
    assert.equal(f.get('aiMenuSubmitBtn').disabled, false);
    assert.equal(f.body().history, undefined);
});

test('Choosing recommendation opens existing picker and never automatically adds a portion', async() => {
    const f = fixture();
    await f.start();
    f.load(result);
    await f.get('aiMenuComboContainer').events.click({ target: { closest: () => ({ dataset: { aiChooseSize: '2' } }) } });
    await new Promise(setImmediate);
    assert.deepEqual(f.picked, [
        [1, 2]
    ]);
    assert.equal(f.get('aiMenuDrawer').open, false);
});

test('Reopening drawer during a request keeps waiting instead of showing stale results', async() => {
    const f = fixture();
    await f.start();
    f.load(result);
    await f.submit();
    f.get('aiMenuDrawer').close();
    await f.window.restaurantAiMenu.open();
    assert.match(f.get('aiMenuComboContainer').innerHTML, /Đang tìm món phù hợp/);
    assert.doesNotMatch(f.get('aiMenuComboContainer').innerHTML, /Gà rán/);
    f.finish(result);
    await new Promise(setImmediate);
    assert.match(f.get('aiMenuComboContainer').innerHTML, /Gà rán/);
});

for (const mode of['local', 'error']) test(`Waiting stops for ${mode} response without generating replacement cards`, async() => {
    const f = fixture();
    await f.start();
    await f.submit();
    f.finish({ resultFormat: 'recommendations', aiMode: mode, answer: `Chưa có gợi ý.\n\n${disclaimer}`, recommendations: [] });
    await new Promise(setImmediate);
    assert.doesNotMatch(f.get('aiMenuComboContainer').innerHTML, /aria-busy|Đang tìm món|Gà rán/);
    assert.equal(f.get('aiMenuSubmitBtn').disabled, false);
});

test('Legacy combo snapshot remains readable with historical label and current dish picker', async() => {
    const f = fixture();
    await f.start();
    f.load({ answer: 'Combo trước đây', suggestedItems: [{ foodId: 1, sizeId: 2, foodName: 'Gà rán', sizeName: 'S', quantity: 2, lineTotal: 136000, unitPrice: 68000 }], estimatedPayable: 136000 });
    assert.match(f.get('aiMenuComboContainer').innerHTML, /Combo lịch sử/);
    assert.match(f.get('aiMenuComboContainer').innerHTML, /× 2/);
    assert.match(f.get('aiMenuComboContainer').innerHTML, /data-ai-choose-size/);
    assert.doesNotMatch(f.get('aiMenuComboContainer').innerHTML, /data-ai-add-all|data-ai-add-size/);
});

test('Admin displays each streaming delta before done, including evidence cards', async() => {
    const f = fixture('pages/reports-ai.js');
    await f.start();
    await f.submit();
    assert.equal(f.get('aiEvidenceEmpty').hidden, false);
    const metrics = [{ label: 'Tồn kho', value: '23' }];
    const tables = [{ title: 'Tồn kho theo mặt hàng', columns: ['Mặt hàng', 'Số lượng'], rows: [
            ['Tôm', '12 kg']
        ] }];
    f.event('meta', { periodLabel: 'Hôm nay', metrics, tables });
    f.event('delta', { text: 'Kho hiện tại ' });
    assert.match(f.get('aiAdminChatList').innerHTML, /Kho hiện tại/);
    f.event('delta', { text: 'có 23 nguyên liệu.' });
    assert.match(f.get('aiAdminChatList').innerHTML, /Kho hiện tại có 23 nguyên liệu/);
    assert.match(f.get('aiAdminMetrics').innerHTML, /23/);
    assert.match(f.get('aiAdminTables').innerHTML, /Tôm.*12 kg/);
    assert.equal(f.get('aiEvidenceEmpty').hidden, true);
    f.finish({ answer: 'Kho hiện tại có 23 nguyên liệu.', aiMode: 'qwen', metrics, tables });
    await new Promise(setImmediate);
    assert.equal(f.get('aiAdminSendBtn').disabled, false);
    assert.equal(f.get('aiAdminMetrics').hidden, false);
    assert.equal(f.get('aiAdminTables').hidden, false);
});

test('Admin chat sends follow-up in the same conversation and opens Qwen settings separately', async() => {
    const f = fixture('pages/reports-ai.js');
    await f.start();
    assert.deepEqual(f.apiCalls, []);
    await f.submit('Hôm nay món nào bán chạy?');
    f.finish({ answer: 'Tôm rang me.', aiMode: 'qwen' });
    await new Promise(setImmediate);

    f.get('aiConfigViewBtn').events.click();
    await new Promise(setImmediate);
    assert.equal(f.get('aiChatView').hidden, true);
    assert.equal(f.get('aiConfigView').hidden, false);
    assert.deepEqual(f.apiCalls, ['/ai/config']);
    f.get('aiChatViewBtn').events.click();
    assert.equal(f.get('aiChatView').hidden, false);
    assert.equal(f.get('aiConfigView').hidden, true);

    const prompt = 'Món đó bán được bao nhiêu phần?';
    f.get('aiFollowUpBar').events.click({ target: { closest: () => ({ dataset: { aiFollowup: prompt } }) } });
    assert.equal(f.get('aiAdminPromptInput').value, prompt);
    assert.equal(f.streamBodies.length, 1);
    await f.submit(prompt);
    assert.equal(f.streamBodies[1].conversationId, f.streamBodies[0].conversationId);
    assert.equal(f.streamBodies[1].prompt, prompt);
    assert.equal(f.streamBodies[1].history, undefined);
    f.finish({ answer: 'Món đó bán được 12 phần.', aiMode: 'qwen' });
    await new Promise(setImmediate);
});

for (const [file, input, status] of[
        ['common/ai-menu-drawer.js', 'aiMenuPromptInput', 'aiDrawerToast'], ['pages/reports-ai.js', 'aiAdminPromptInput', 'aiAdminSendStatus']
    ]) test(`${file} keeps the draft and shows a nearby error after a failed request`, async() => {
    const f = fixture(file);
    await f.start();
    if (input === 'aiMenuPromptInput') {
        const party = f.get('aiPartySizeInput');
        party.value = '5';
        party.events.change({ target: party });
    }
    await f.submit();
    f.fail();
    await new Promise(setImmediate);
    assert.equal(f.get(input).value, 'Gợi ý');
    assert.match(f.get(status).textContent, /Kết nối bị gián đoạn/);
    assert.equal(f.get(status).hidden, false);
    if (input === 'aiMenuPromptInput') assert.equal(Number(f.get('aiPartySizeInput').value), 5);
});