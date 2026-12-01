const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

test('QR history pages independently from the active table order and never writes', async () => {
    const html = fs.readFileSync(path.join(__dirname, '../pages/qr-order.html'), 'utf8');
    const nodes = new Map([...html.matchAll(/id="([^"]+)"/g)].map(([, id]) => [id, {
        value: '', textContent: '', innerHTML: '', hidden: false, disabled: false, handlers: {},
        addEventListener(name, handler) { this.handlers[name] = handler; }, querySelectorAll() { return []; },
        classList: { add() {}, remove() {}, toggle() {} }
    }]));
    const node = id => { assert.ok(nodes.has(id), `HTML contains ${id}`); return nodes.get(id); };
    const calls = [];
    const api = { async get(route) {
        calls.push(route);
        if (route.startsWith('/public/tables/resolve-qr')) return {tableId:1, tableNumber:'A'};
        if (route === '/public/tables') return [{tableId:1, tableNumber:'A', status:'Available'}];
        if (route.startsWith('/menu/paged?')) return {items:[],categories:[],total:0};
        const q = new URL(route, 'http://fixture').searchParams;
        if (q.get('status') === 'open') return {items:[{orderId:7, tableId:1, status:'Pending'}], total:1};
        assert.ok(route.startsWith('/orders/my?page='));
        return {items:[{orderId:50 + Number(q.get('page')),tableId:1,status:'Paid',totalAmount:100}],total:21};
    }, async post() { assert.fail('History navigation must not write'); } };
    const window = {
        location:{search:'?tableId=1&qrToken=fixture', href:'http://localhost/pages/qr-order.html'},
        restaurantApi:api, restaurantAuth:{hasRole:role=>role==='Customer',ready:Promise.resolve({})},
        addEventListener() {}, restaurantRealtime:{joinOrder() {}}
    };
    vm.runInNewContext(fs.readFileSync(path.join(__dirname, '../js/pages/qr-order.js'), 'utf8'), {
        window, document:{querySelector:selector=>node(selector.slice(1))}, URL, URLSearchParams
    });
    await new Promise(resolve=>setImmediate(resolve));
    assert.equal(node('myOrdersPage').textContent, 'Trang 1 / 3');
    assert.equal(node('qrSendOrderBtn').textContent, 'Gọi thêm vào đơn #7');
    node('myOrdersNext').handlers.click();
    await new Promise(resolve=>setImmediate(resolve));
    assert.equal(node('myOrdersPage').textContent, 'Trang 2 / 3');
    assert.match(node('myOrdersList').innerHTML, /Đơn #52/);
    assert.equal(node('qrSendOrderBtn').textContent, 'Gọi thêm vào đơn #7');
    assert.equal(calls.filter(route=>route.startsWith('/orders/my?page=')).length, 2);
});
