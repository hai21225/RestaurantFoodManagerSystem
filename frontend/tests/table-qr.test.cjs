const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const settle = () => new Promise(resolve => setImmediate(resolve));
const table = { tableId: 5, tableNumber: 'VIP-05', areaName: 'Sảnh chính', qrToken: 'fixture-token-5', isActive: true, status: 'Available' };

function setup({ base, role = 'Admin', allowed = true, storageFails = false } = {}) {
    const values = new Map(base ? [['restaurant.customerBaseUrl', base]] : []);
    const copies = [], downloads = [], images = [], events = new Map(), nodes = new Map();
    let roles = [role], pageAllowed = allowed, prints = 0;
    class Element {
        constructor() {
            this.handlers = new Map(); this.disabled = false; this.hidden = false; this.value = ''; this.innerHTML = ''; this.textContent = ''; this.open = false;
            const classes = new Set();
            this.classList = { add: key => classes.add(key), remove: key => classes.delete(key), contains: key => classes.has(key), toggle: (key, value) => value ? classes.add(key) : classes.delete(key) };
        }
        setAttribute() {}
        addEventListener(event, callback) { this.handlers.set(event, callback); }
        emit(event) { return this.handlers.get(event)?.({ preventDefault() {} }); }
        querySelector(selector) { if (!nodes.has(selector)) nodes.set(selector, new Element()); return nodes.get(selector); }
        replaceChildren() { this.innerHTML = ''; }
        showModal() { this.open = true; }
        close() { this.open = false; this.emit('close'); }
        appendChild() {}
        click() { if (this.download) downloads.push({ filename: this.download, href: this.href }); }
        remove() {}
        focus() { this.focused = true; }
    }
    const body = new Element(), focus = new Element();
    const document = { currentScript: { src: 'http://localhost:5500/restaurant/js/common/table-qr.js' }, body, activeElement: focus,
        createElement(tag) {
            const element = new Element();
            if (tag === 'dialog') document.dialog = element;
            if (tag === 'canvas') {
                element.getContext = () => ({ drawImage() {} });
                element.toBlob = callback => callback(new Blob(['test-png'], { type: 'image/png' }));
            }
            return element;
        }
    };
    const auth = { isPageAllowed: () => pageAllowed, hasRole: (...expected) => roles.some(role => expected.includes(role)) };
    const window = { restaurantAuth: auth, localStorage: {
        getItem(key) { if (storageFails) throw new Error('Storage denied'); return values.get(key) || null; },
        setItem(key, value) { if (storageFails) throw new Error('Storage denied'); values.set(key, value); }
    }, addEventListener: (event, callback) => events.set(event, callback), setTimeout: callback => callback(), print: () => { prints++; } };
    class FakeImage {
        set src(value) { images.push(decodeURIComponent(value.split(',').slice(1).join(','))); queueMicrotask(() => this.onload()); }
    }
    class BrowserUrl extends URL {
        static createObjectURL() { return 'blob:qr-card'; }
        static revokeObjectURL() {}
    }
    const context = vm.createContext({ window, document, URL: BrowserUrl, Image: FakeImage, navigator: { clipboard: { writeText: async value => copies.push(value) } } });
    for (const file of ['vendor/qrcode-generator.js', 'common/table-qr.js']) vm.runInContext(fs.readFileSync(path.join(__dirname, '../js', file), 'utf8'), context, { filename: file });
    return { qr: window.restaurantTableQr, node: id => nodes.get('#' + id), document, values, copies, downloads, images, focus,
        get prints() { return prints; },
        revoke() { pageAllowed = false; roles = []; events.get('restaurant:auth-changed')?.(); },
        afterPrint() { events.get('afterprint')?.(); }
    };
}

test('QR gắn đúng token bàn và giữ thư mục triển khai, không suy bằng tên hoặc tableId', () => {
    const { qr } = setup();
    const link = new URL(qr.buildLink({ ...table, qrToken: 'a+b &/?#đ' }, 'https://quan.example/restaurant'));
    assert.equal(link.pathname, '/restaurant/pages/qr-order.html');
    assert.equal(link.searchParams.get('qrToken'), 'a+b &/?#đ');
    assert.equal(link.searchParams.has('tableId'), false);
    assert.notEqual(qr.buildLink(table), qr.buildLink({ ...table, qrToken: 'token-ban-khac' }));
    assert.equal(qr.buildLink(table), qr.buildLink({ ...table, tableId: 999 }));
});

test('Không tạo QR cho bàn thiếu token, đã xóa hoặc bảo trì', () => {
    const { qr } = setup();
    for (const patch of [{ qrToken: null }, { qrToken: '  ' }, { isActive: false }, { status: 'Maintenance' }]) assert.throws(() => qr.buildLink({ ...table, ...patch }));
});

test('Địa chỉ khách chỉ nhận HTTP/HTTPS, không chấp nhận credentials, trang HTML hoặc query', () => {
    const { qr } = setup();
    assert.equal(qr.normalizeBase(' https://quan.example/restaurant/// '), 'https://quan.example/restaurant/');
    for (const base of ['localhost:5500', 'javascript:alert(1)', 'file:///D:/website/', 'https://user:secret@quan.example', 'https://quan.example/?x=1', 'https://quan.example/#x', 'https://quan.example/pages/tables.html']) assert.throws(() => qr.normalizeBase(base));
    for (const base of ['http://localhost/', 'http://x.localhost/', 'http://127.0.0.2/', 'http://0.0.0.0/', 'http://[::1]/']) assert.equal(qr.localOnly(base), true);
    assert.equal(qr.localOnly('http://192.168.1.20:5500/'), false);
    assert.equal(qr.localOnly('https://quan.example/'), false);
});

test('Mở QR chỉ đọc token hiện có; link localhost hiển thị nhưng chặn phát hành', () => {
    const p = setup(); p.qr.open(table);
    assert.equal(p.document.dialog.open, true);
    assert.equal(p.node('tableQrTitle').textContent, 'Bàn VIP-05');
    assert.match(p.node('tableQrImage').innerHTML, /<svg/);
    assert.equal(new URL(p.node('tableQrLink').textContent).searchParams.get('qrToken'), table.qrToken);
    for (const id of ['tableQrDownload', 'tableQrCopy', 'tableQrPrint']) assert.equal(p.node(id).disabled, true);
    assert.equal(p.values.size, 0);
    assert.match(p.node('tableQrNotice').textContent, /IP máy chủ/);
});

test('Cập nhật địa chỉ LAN dùng chung cho QR, sao chép, PNG và in, không đổi token', async () => {
    const p = setup(); p.qr.open(table);
    p.node('tableQrBase').value = 'http://192.168.1.20:5500/';
    await p.node('tableQrSettings').emit('submit');
    const link = p.node('tableQrLink').textContent;
    assert.equal(p.values.get('restaurant.customerBaseUrl'), 'http://192.168.1.20:5500/');
    assert.equal(link, 'http://192.168.1.20:5500/pages/qr-order.html?qrToken=fixture-token-5');
    await p.node('tableQrCopy').emit('click'); assert.deepEqual(p.copies, [link]);
    await p.node('tableQrDownload').emit('click');
    assert.deepEqual(p.downloads, [{ filename: 'QR-ban-VIP-05.png', href: 'blob:qr-card' }]);
    assert.match(p.images[0], /DongHai · Quét mã để gọi món/);
    assert.match(p.images[0], /Bàn VIP-05/); assert.match(p.images[0], /width="520" height="520"/);
    p.node('tableQrPrint').emit('click');
    assert.equal(p.prints, 1); assert.equal(p.document.body.classList.contains('table-qr-printing'), true);
    p.afterPrint(); assert.equal(p.document.body.classList.contains('table-qr-printing'), false);
});

test('Sửa địa chỉ phải cập nhật QR; lỗi địa chỉ không để xuất mã bàn cũ', () => {
    const p = setup({ base: 'https://quan.example/' }); p.qr.open(table);
    p.node('tableQrBase').value = 'javascript:alert(1)'; p.node('tableQrBase').emit('input');
    assert.equal(p.node('tableQrDownload').disabled, true);
    p.node('tableQrSettings').emit('submit');
    assert.equal(p.node('tableQrImage').innerHTML, ''); assert.equal(p.node('tableQrLink').textContent, '');
    assert.equal(p.node('tableQrPrint').disabled, true);
});

test('Đổi bàn thay QR theo token mới, đóng hộp trả focus và đổi quyền sẽ đóng QR', () => {
    const p = setup({ base: 'https://quan.example/', role: 'Waiter' }); p.qr.open(table);
    const firstSvg = p.node('tableQrImage').innerHTML;
    p.qr.open({ ...table, tableNumber: '06', qrToken: 'fixture-token-6' });
    assert.notEqual(p.node('tableQrImage').innerHTML, firstSvg);
    assert.match(p.node('tableQrLink').textContent, /qrToken=fixture-token-6$/);
    p.node('tableQrClose').emit('click'); assert.equal(p.focus.focused, true);
    p.qr.open(table); p.revoke(); assert.equal(p.document.dialog.open, false);
    assert.throws(() => p.qr.open(table), /không có quyền/);
    assert.throws(() => setup({ role: 'Customer' }).qr.open(table), /không có quyền/);
});

test('Bản in có tên bàn đã escape và vùng trắng bốn module, không chèn HTML từ tên bàn', () => {
    const { qr } = setup();
    const svg = qr.qrSvg(qr.buildLink(table, 'https://quan.example/'));
    const card = qr.cardSvg({ ...table, tableNumber: '<script>x</script>', areaName: '<img src=x>' }, svg);
    assert.match(svg, /shape-rendering="crispEdges"/);
    assert.match(svg, /M4,4h1v1h-1z/);
    assert.match(card, /&lt;script&gt;x&lt;\/script&gt;/);
    assert.doesNotMatch(card, /<script|<img/);
});

test('Storage bị chặn vẫn cập nhật và tải được QR trong phiên hiện tại', () => {
    const p = setup({ storageFails: true }); p.qr.open(table);
    p.node('tableQrBase').value = 'https://quan.example/'; p.node('tableQrSettings').emit('submit');
    assert.equal(p.node('tableQrDownload').disabled, false);
    assert.match(p.node('tableQrNotice').textContent, /không lưu được/);
});
