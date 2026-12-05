const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

// DOM tối thiểu để chạy nguyên script trang và kiểm tra đường ghi thực tế.
class Element {
    constructor() {
        this.handlers = new Map(); this.hidden = false; this.innerHTML = ''; this.textContent = ''; this.open = false;
        this.classList = { add() {}, remove() {} };
        this.elements = { areaId: {}, capacity: {}, tableNumber: { focus() {} } };
    }
    addEventListener(name, handler) { this.handlers.set(name, handler); }
    emit(name, event = {}) { return this.handlers.get(name)?.({ preventDefault() {}, ...event }); }
    querySelectorAll() { return []; }
    checkValidity() { return true; }
    reportValidity() {}
    reset() {}
    focus() {}
    showModal() { this.open = true; }
    close() { this.open = false; }
}

async function page(initialRoles, initiallyAllowed = true) {
    let roles = initialRoles;
    let allowed = initiallyAllowed;
    const nodes = new Map();
    const node = selector => {
        if (!nodes.has(selector)) nodes.set(selector, new Element());
        return nodes.get(selector);
    };
    const events = new Map();
    const writes = [];
    const rows = [
        { tableId: 3, tableNumber: 'THỬ 03', qrToken: 'fixture-token-table-3', areaId: 1, areaName: 'Sảnh thử', capacity: 4, isActive: true, status: 'Available' },
        { tableId: 4, tableNumber: 'THỬ 04', areaId: 1, areaName: 'Sảnh thử', capacity: 4, isActive: true, status: 'Occupied' },
        { tableId: 5, tableNumber: 'THỬ 05', areaId: 1, areaName: 'Sảnh thử', capacity: 4, isActive: false, status: 'Available' }
    ];
    const auth = { isPageAllowed: () => allowed, hasRole: (...expected) => roles.some(role => expected.includes(role)), ready: Promise.resolve() };
    const api = {
        get: async route => {
            if (route.startsWith('/restaurant-tables/paged?')) {
                const q = new URL(route, 'http://fixture').searchParams;
                const area = q.get('area') || 'all';
                const status = q.get('status') || 'active';
                const page = Math.max(1, Number(q.get('page')) || 1);
                const pageSize = Math.max(1, Number(q.get('pageSize')) || 10);
                const filtered = rows.filter(t => {
                    const matchArea = area === 'all' || String(t.areaId ?? 'unassigned') === area;
                    const matchStatus = status === 'all' ? true
                        : status === 'active' ? t.isActive
                        : status === 'deleted' ? !t.isActive
                        : status === 'empty' ? t.isActive && t.status === 'Available'
                        : status === 'serving' ? t.isActive && t.status === 'Occupied'
                        : status === 'reserved' ? t.isActive && t.status === 'Reserved'
                        : status === 'inactive' ? t.isActive && t.status === 'Maintenance'
                        : true;
                    return matchArea && matchStatus;
                });
                const activeRows = rows.filter(t => t.isActive);
                const summary = {
                    empty: activeRows.filter(t => t.status === 'Available').length,
                    serving: activeRows.filter(t => t.status === 'Occupied').length,
                    reserved: activeRows.filter(t => t.status === 'Reserved').length,
                    inactive: activeRows.filter(t => t.status === 'Maintenance').length
                };
                const start = (page - 1) * pageSize;
                return { items: filtered.slice(start, start + pageSize), total: filtered.length, page, pageSize, summary };
            }
            if (route === '/restaurant-tables') return rows;
            return [{ areaId: 1, areaName: 'Sảnh thử', isActive: true }];
        }
    };
    for (const method of ['post', 'patch', 'delete']) api[method] = async (...args) => { writes.push({ method, args }); };
    const window = {
        restaurantAuth: auth, restaurantApi: api,
        tablesData: { areas: [], tables: [], statuses: ['active','all','empty','serving','inactive','deleted'].map(value => ({ value, label: value })) },
        addEventListener(name, handler) { events.set(name, handler); },
        localStorage: { setItem() {} }, location: { href: 'tables.html' }
    };
    const document = { querySelector: node, getElementById: id => node('#' + id), querySelectorAll: () => [] };
    const context = vm.createContext({ window, document, URL, URLSearchParams, FormData: class { get(key) { return { tableNumber:'NEW', capacity:'4', areaId:'1' }[key]; } } });
    vm.runInContext(fs.readFileSync(path.join(__dirname, '../js/pages/tables.js'), 'utf8'), context);
    await new Promise(resolve => setImmediate(resolve));
    return { node, writes, window, changeRoles(nextRoles, pageAllowed = true) {
        roles = nextRoles; allowed = pageAllowed; events.get('restaurant:auth-changed')?.();
    }, action(name) {
        return node('#selectedTable').emit('click', { target: { closest(selector) {
            if (selector === '[data-action="order-table"]') return name === 'order-table' ? {} : null;
            return { dataset: { action: name } };
        } } });
    } };
}

test('Phục vụ không thấy quản lý bàn, bàn đã xóa hoặc số liệu 0đ/chưa có đơn giả', async () => {
    const p = await page(['Waiter']);
    assert.equal(p.node('#addTableButton').hidden, true);
    assert.equal(p.node('#manageTablesButton').hidden, true);
    assert.doesNotMatch(p.node('#selectedTable').innerHTML, /delete-table|maintenance-table|restore-table|0đ|Khách hiện tại/);
    assert.match(p.node('#selectedTable').innerHTML, /order-table/);
    assert.doesNotMatch(p.node('#restaurantMap').innerHTML, /THỬ 05|0 khách|Chưa có đơn|Mở đơn để xem món/);
    assert.doesNotMatch(p.node('#statusFilters').innerHTML, /value="(?:all|deleted)"/);
    p.node('#statusFilters').value = 'empty';
    await p.node('#statusFilters').emit('change');
    assert.match(p.node('#restaurantMap').innerHTML, /THỬ 03/);
    assert.doesNotMatch(p.node('#restaurantMap').innerHTML, /THỬ 04/);
    p.node('#areaFilters').value = '99';
    await p.node('#areaFilters').emit('change');
    assert.equal(p.node('#visibleTableCount').textContent, '0 bàn');
});

test('Phục vụ không mở form quản lý và không gửi POST/PATCH/DELETE kể cả sự kiện bị gọi trực tiếp', async () => {
    const p = await page(['Waiter']);
    await p.node('#addTableButton').emit('click');
    await p.node('#tableForm').emit('submit');
    for (const action of ['delete-table','restore-table','maintenance-table','end-maintenance']) {
        await p.action(action); await p.node('#tableLifecycleConfirm').emit('click');
    }
    assert.equal(p.node('#tableDialog').open, false);
    assert.equal(p.node('#tableLifecycleDialog').open, false);
    assert.equal(p.writes.length, 0);
});

test('Xem QR trên màn bàn giữ đúng token từ API, không gửi lệnh tạo lại mã', async () => {
    const p = await page(['Waiter']), opened = [];
    p.window.restaurantTableQr = { open: table => opened.push(table) };
    assert.match(p.node('#selectedTable').innerHTML, /view-table-qr/);
    await p.action('view-table-qr');
    assert.equal(opened.length, 1);
    assert.equal(opened[0].tableId, 3);
    assert.equal(opened[0].qrToken, 'fixture-token-table-3');
    assert.equal(opened[0].tableNumber, 'THỬ 03');
    assert.equal(p.writes.length, 0);
    p.changeRoles(['Chef'], false);
    await p.action('view-table-qr');
    assert.equal(opened.length, 1);
});

test('Admin vẫn thêm bàn và bảo trì theo API hiện có', async () => {
    const p = await page(['Admin']);
    assert.equal(p.node('#addTableButton').hidden, false);
    assert.equal(p.node('#manageTablesButton').hidden, false);
    assert.match(p.node('#selectedTable').innerHTML, /maintenance-table|delete-table/);
    await p.node('#addTableButton').emit('click');
    assert.equal(p.node('#tableDialog').open, true);
    await p.node('#tableForm').emit('submit');
    await p.action('maintenance-table');
    assert.equal(p.node('#tableLifecycleDialog').open, true);
    await p.node('#tableLifecycleConfirm').emit('click');
    assert.deepEqual(p.writes.map(write => [write.method, write.args[0]]), [
        ['post','/restaurant-tables'], ['patch','/restaurant-tables/3/maintenance?enabled=true']
    ]);
});

test('Quyền đổi khi form đang mở: đóng form và chặn lệnh đang chuẩn bị xác nhận', async () => {
    const p = await page(['Admin']);
    await p.node('#addTableButton').emit('click'); await p.action('delete-table');
    p.changeRoles(['Waiter']);
    assert.equal(p.node('#tableDialog').open, false);
    assert.equal(p.node('#tableLifecycleDialog').open, false);
    await p.node('#tableForm').emit('submit'); await p.node('#tableLifecycleConfirm').emit('click');
    assert.equal(p.writes.length, 0);
});

test('Admin chưa xác minh màn cũng bị chặn; nhiều vai trò giữ quyền hợp lệ của Admin', async () => {
    const p = await page(['Admin'], false);
    await p.node('#tableForm').emit('submit'); await p.node('#tableLifecycleConfirm').emit('click');
    assert.equal(p.writes.length, 0);
    assert.equal(p.node('#addTableButton').hidden, true);
    p.changeRoles(['Cashier','Waiter','Admin']);
    assert.equal(p.node('#addTableButton').hidden, false);
    await p.node('#tableForm').emit('submit'); assert.equal(p.writes.length, 1);
});

test('Chọn bàn tải từng trang 10 bàn và giữ thống kê toàn cục khi lọc/chuyển trang', async () => {
    const rows = Array.from({ length: 15 }, (_, i) => ({
        tableId: i + 1, tableNumber: `B-${String(i + 1).padStart(2, '0')}`, areaId: 1, areaName: 'Sảnh 1',
        capacity: 4, isActive: true, status: i < 12 ? 'Available' : 'Occupied'
    }));
    const calls = [];
    const nodes = new Map();
    const node = selector => { if (!nodes.has(selector)) nodes.set(selector, new Element()); return nodes.get(selector); };
    const auth = { isPageAllowed: () => true, hasRole: (...expected) => expected.includes('Waiter'), ready: Promise.resolve() };
    const api = {
        get: async route => {
            calls.push(route);
            if (route.startsWith('/restaurant-tables/paged?')) {
                const q = new URL(route, 'http://fixture').searchParams;
                const page = Number(q.get('page')) || 1;
                const start = (page - 1) * 10;
                return { items: rows.slice(start, start + 10), total: rows.length, page, pageSize: 10, summary: { empty: 12, serving: 3, reserved: 0, inactive: 0 } };
            }
            return [{ areaId: 1, areaName: 'Sảnh 1', isActive: true }];
        }
    };
    const window = {
        restaurantAuth: auth, restaurantApi: api,
        tablesData: { areas: [], tables: [], statuses: ['active', 'empty', 'serving'].map(value => ({ value, label: value })) },
        addEventListener() {}, localStorage: { setItem() {} }, location: { href: 'tables.html' }
    };
    const document = { querySelector: node, getElementById: id => node('#' + id), querySelectorAll: () => [] };
    vm.runInContext(fs.readFileSync(path.join(__dirname, '../js/pages/tables.js'), 'utf8'), vm.createContext({ window, document, URL, URLSearchParams, FormData: class {} }));
    await new Promise(resolve => setImmediate(resolve));
    assert.ok(calls.some(c => c.startsWith('/restaurant-tables/paged?page=1&pageSize=10')));
    assert.equal(node('#tablesPage').textContent, 'Trang 1 / 2 · 15 bàn · 10 mục/trang');
    assert.match(node('#tablesSummary').innerHTML, /<strong>12<\/strong>/);
    await node('#tablesNext').emit('click');
    assert.ok(calls.some(c => c.startsWith('/restaurant-tables/paged?page=2&pageSize=10')));
    assert.equal(node('#tablesPage').textContent, 'Trang 2 / 2 · 15 bàn · 10 mục/trang');
    assert.match(node('#restaurantMap').innerHTML, /B-15/);
    assert.doesNotMatch(node('#restaurantMap').innerHTML, /B-01/);
});
