const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

async function openQrPage({ rejectQr = false, resolvedTableId = 1 } = {}) {
    const html = fs.readFileSync(path.join(__dirname, '../pages/qr-order.html'), 'utf8');
    const nodes = new Map([...html.matchAll(/id="([^"]+)"/g)].map(([, id]) => [id, {
        value: '',
        textContent: '',
        innerHTML: '',
        hidden: id === 'qrWorkspace',
        disabled: false,
        handlers: {},
        addEventListener(name, handler) { this.handlers[name] = handler; },
        querySelectorAll() { return []; },
        classList: { add() {}, remove() {}, toggle() {} }
    }]));
    const node = id => { assert.ok(nodes.has(id), `HTML contains ${id}`); return nodes.get(id); };
    const calls = [];
    const api = {
        async get(route) {
            calls.push(route);
            if (route.startsWith('/public/tables/resolve-qr')) {
                if (rejectQr) throw new Error('Mã QR bàn không hợp lệ');
                return { tableId: resolvedTableId, tableNumber: 'A' };
            }
            if (route.startsWith('/menu/paged?')) return { items: [], categories: [], total: 0 };
            const q = new URL(route, 'http://fixture').searchParams;
            if (q.get('status') === 'open') return { items: [{ orderId: 7, tableId: 1, status: 'Pending' }], total: 1 };
            assert.ok(route.startsWith('/orders/my?page='));
            return { items: [{ orderId: 50 + Number(q.get('page')), tableId: 1, status: 'Paid', totalAmount: 100 }], total: 21 };
        },
        async post() { assert.fail('History navigation must not write'); }
    };
    const window = {
        location: { search: '?tableId=1&qrToken=fixture', href: 'http://localhost/pages/qr-order.html' },
        restaurantApi: api,
        restaurantAuth: { hasRole: role => role === 'Customer', ready: Promise.resolve({}) },
        addEventListener() {},
        restaurantRealtime: { joinOrder() {} }
    };
    vm.runInNewContext(fs.readFileSync(path.join(__dirname, '../js/pages/qr-order.js'), 'utf8'), {
        window,
        document: { querySelector: selector => node(selector.slice(1)) },
        URL,
        URLSearchParams
    });
    await new Promise(resolve => setImmediate(resolve));
    return { node, calls };
}

test('QR history pages independently from the active table order and never writes', async() => {
    const { node, calls } = await openQrPage();
    assert.equal(node('qrWorkspace').hidden, false);
    assert.match(node('qrTableTitle').textContent, /Bàn A/);
    assert.equal(calls.includes('/public/tables'), false);
    assert.equal(node('myOrdersPage').textContent, 'Trang 1 / 3');
    assert.equal(node('qrSendOrderBtn').textContent, 'Gọi thêm vào đơn #7');
    node('myOrdersNext').handlers.click();
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(node('myOrdersPage').textContent, 'Trang 2 / 3');
    assert.match(node('myOrdersList').innerHTML, /Đơn #52/);
    assert.equal(node('qrSendOrderBtn').textContent, 'Gọi thêm vào đơn #7');
    assert.equal(calls.filter(route => route.startsWith('/orders/my?page=')).length, 2);
});

test('Opening QR ordering without a token returns to the menu without loading the removed form', () => {
    for (const search of['', '?tableId=39', '?qrToken=%20%20']) {
        const redirects = [];
        vm.runInNewContext(fs.readFileSync(path.join(__dirname, '../js/pages/qr-order.js'), 'utf8'), {
            window: { location: { search, href: 'https://restaurant.test/app/pages/qr-order.html' + search, replace: url => redirects.push(url) } },
            document: { querySelector() { assert.fail('The standalone QR form must not load'); } },
            URL,
            URLSearchParams
        });
        assert.deepEqual(redirects, ['https://restaurant.test/app/pages/public-menu.html']);
    }
});

test('Invalid or mismatched QR keeps ordering hidden and does not load another table menu or orders', async() => {
    for (const options of[{ rejectQr: true }, { resolvedTableId: 2 }]) {
        const { node, calls } = await openQrPage(options);
        assert.equal(node('qrWorkspace').hidden, true);
        assert.equal(node('qrNotice').hidden, false);
        assert.equal(calls.length, 1);
        assert.match(calls[0], /^\/public\/tables\/resolve-qr\?/);
    }
});