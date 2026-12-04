const { test } = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const path = require('node:path');

const profile = { userId: 7, userName: 'integration', fullName: 'Kiểm thử', roles: ['Admin'] };
const json = (body, status = 200, headers = {}) => new Response(JSON.stringify(body), {
    status, headers: { 'content-type': 'application/json', ...headers }
});
function storage(initial = {}) {
    const items = new Map(Object.entries(initial));
    return { getItem: (k) => items.get(k) ?? null, setItem: (k, v) => items.set(k, String(v)), removeItem: (k) => items.delete(k) };
}

async function browser({ url = 'http://localhost:5500/pages/tables.html', token = 'test.token.signature', user = profile, cachedUser = user, bootstrap, waitForBootstrap = true } = {}) {
    const redirects = [], requests = [], downloads = [], revoked = [];
    const initial = token ? { 'restaurant.token': token, 'restaurant.currentUser': JSON.stringify(cachedUser) } : {};
    const localStorage = storage(initial), sessionStorage = storage();
    const events = new EventTarget();
    let handler = bootstrap || (async () => json(user));
    class BrowserUrl extends URL {
        static createObjectURL() { return 'blob:test-download'; }
        static revokeObjectURL(url) { revoked.push(url); }
    }
    const window = {
        localStorage, sessionStorage, location: Object.assign(new URL(url), { replace: (value) => redirects.push(value) }),
        addEventListener: events.addEventListener.bind(events), dispatchEvent: events.dispatchEvent.bind(events),
        atob, setTimeout: (fn) => fn()
    };
    const document = {
        currentScript: { src: 'http://localhost:5500/js/common/auth.js' }, body: { appendChild() {} },
        createElement: () => ({ click() { downloads.push({ name: this.download, url: this.href }); }, remove() {} })
    };
    const context = vm.createContext({ window, document, URL: BrowserUrl, URLSearchParams, Headers, Response, CustomEvent,
        fetch: async (url, options) => { requests.push({ url, ...options }); return handler(url, options); }
    });
    for (const file of ['auth.js', 'api.js']) {
        vm.runInContext(fs.readFileSync(path.join(__dirname, '../js/common', file), 'utf8'), context, { filename: file });
    }
    if (waitForBootstrap) { await window.restaurantAuth.ready; requests.length = 0; }
    return { window, localStorage, sessionStorage, redirects, requests, downloads, revoked,
        api: window.restaurantApi, auth: window.restaurantAuth, respond: (fn) => { handler = fn; } };
}

test('POST gửi JWT, JSON và Idempotency-Key do caller cung cấp', async () => {
    const b = await browser();
    b.respond(async () => json({ orderId: 11 }, 201));
    assert.equal((await b.api.post('/orders', { tableId: 2 }, { headers: { 'Idempotency-Key': 'same-operation' } })).orderId, 11);
    assert.equal(b.requests[0].headers.get('Authorization'), 'Bearer test.token.signature');
    assert.equal(b.requests[0].headers.get('Idempotency-Key'), 'same-operation');
    assert.equal(b.requests[0].headers.get('Content-Type'), 'application/json');
    assert.equal(b.requests[0].body, '{"tableId":2}');
});

test('PATCH không body và DELETE nhận 204 mà không parse JSON', async () => {
    const b = await browser();
    b.respond(async () => new Response(null, { status: 204 }));
    assert.equal(await b.api.patch('/orders/1/promotion/2'), null);
    assert.equal(b.requests[0].body, undefined);
    assert.equal(await b.api.delete('/foods/1'), null);
    assert.equal(b.requests[1].method, 'DELETE');
});

test('401 xoá phiên, dữ liệu đơn cũ và quay về login kèm trang cần mở', async () => {
    const b = await browser();
    b.localStorage.setItem('restaurant.selectedTable', '2');
    b.localStorage.setItem('restaurant.lastOrder', 'old-order');
    b.sessionStorage.setItem('restaurant.posPending', 'previous-session-request');
    b.sessionStorage.setItem('restaurant.kitchenPending', 'previous-kitchen-request');
    b.sessionStorage.setItem('restaurant.paymentPending', 'previous-payment-request');
    b.sessionStorage.setItem('restaurant.paymentMomo', 'previous-momo-intent');
    b.sessionStorage.setItem('restaurant.warehousePending', 'previous-warehouse-request');
    b.sessionStorage.setItem('restaurant.catalogPending', 'previous-catalog-request');
    b.sessionStorage.setItem('restaurant.staffPending', 'previous-staff-request');
    b.respond(async () => new Response('invalid-json', { status: 401, headers: { 'content-type': 'application/json' } }));
    await assert.rejects(b.api.get('/restaurant-tables'), (e) => e.status === 401);
    assert.equal(b.auth.getToken(), null);
    assert.equal(b.sessionStorage.getItem('restaurant.currentUser'), null);
    assert.equal(b.localStorage.getItem('restaurant.selectedTable'), null);
    assert.equal(b.localStorage.getItem('restaurant.lastOrder'), null);
    assert.equal(b.sessionStorage.getItem('restaurant.posPending'), null);
    assert.equal(b.sessionStorage.getItem('restaurant.kitchenPending'), null);
    assert.equal(b.sessionStorage.getItem('restaurant.paymentPending'), null);
    assert.equal(b.sessionStorage.getItem('restaurant.paymentMomo'), null);
    assert.equal(b.sessionStorage.getItem('restaurant.warehousePending'), null);
    assert.equal(b.sessionStorage.getItem('restaurant.catalogPending'), null);
    assert.equal(b.sessionStorage.getItem('restaurant.staffPending'), null);
    assert.equal(new URL(b.redirects[0]).searchParams.get('returnUrl'), b.window.location.href);
});

test('403 báo thiếu quyền và giữ phiên để người dùng tiếp tục việc được phép', async () => {
    const b = await browser();
    b.respond(async () => new Response(null, { status: 403 }));
    await assert.rejects(b.api.get('/users'), (e) => e.status === 403 && /quyền/.test(e.message));
    assert.equal(b.auth.getToken(), 'test.token.signature');
    assert.equal(b.redirects.length, 0);
});

test('sai mật khẩu trả 401 tại login: hiện message, không vòng lặp chuyển trang', async () => {
    const b = await browser({ url: 'http://localhost:5500/pages/login.html', token: null });
    b.respond(async () => json({ message: 'Sai tài khoản hoặc mật khẩu' }, 401));
    await assert.rejects(b.api.post('/auth/login', { password: 'wrong' }), /Sai tài khoản/);
    assert.equal(b.requests[0].headers.has('Authorization'), false);
    assert.equal(b.redirects.length, 0);
});

test('setup/status dùng được trước đăng nhập', async () => {
    const b = await browser({ url: 'http://localhost:5500/pages/setup.html', token: null });
    b.respond(async () => json({ requiresSetup: true }));
    assert.equal((await b.api.get('/setup/status')).requiresSetup, true);
    assert.equal(b.requests[0].headers.has('Authorization'), false);
});

test('lưu userId tương thích trang cũ, role thật, đăng xuất xoá mọi phiên', async () => {
    const b = await browser();
    b.auth.setSession({ ...profile, token: 'new-token', roles: ['Chef'] });
    assert.equal(JSON.parse(b.sessionStorage.getItem('restaurant.currentUser')).userId, 7);
    assert.equal(JSON.parse(b.localStorage.getItem('restaurant.currentUser')).token, undefined);
    b.localStorage.setItem('restaurant.currentRole', 'admin');
    assert.equal(b.auth.hasRole('Admin'), false);
    assert.equal(b.auth.hasRole('Chef'), true);
    b.auth.logout();
    assert.equal(b.auth.getToken(), null);
    assert.equal(b.localStorage.getItem('restaurant.currentRole'), null);
    assert.equal(b.redirects.length, 1);
});

test('login không có token không được coi là thành công', async () => {
    const b = await browser({ url: 'http://localhost:5500/pages/login.html', token: null });
    assert.throws(() => b.auth.setSession(profile), /token/);
    assert.equal(b.auth.getToken(), null);
});

test('download dùng Bearer và Blob, tên Unicode và thu hồi object URL', async () => {
    const b = await browser();
    b.respond(async () => new Response('\ufeffNgày,Doanh thu\n29/10,0', {
        headers: { 'content-type': 'text/csv', 'content-disposition': "attachment; filename*=UTF-8''doanh-thu-%C4%91.csv" }
    }));
    assert.equal(await b.api.download('/reports/revenue/export.csv'), 'doanh-thu-đ.csv');
    assert.equal(b.requests[0].headers.has('Authorization'), true);
    assert.equal(b.downloads[0].name, 'doanh-thu-đ.csv');
    assert.equal(b.revoked[0], 'blob:test-download');
});

test('download 403 không tạo file lỗi giả CSV', async () => {
    const b = await browser();
    b.respond(async () => json({ message: 'Không được xuất báo cáo' }, 403));
    await assert.rejects(b.api.download('/reports/revenue/export.csv'), /Không được xuất/);
    assert.equal(b.downloads.length, 0);
    assert.ok(b.auth.getToken());
});

test('409 giữ message nghiệp vụ từ backend', async () => {
    const b = await browser();
    b.respond(async () => json({ message: 'Bàn đã có đơn đang mở' }, 409));
    await assert.rejects(b.api.post('/orders', {}), (e) => e.status === 409 && e.message === 'Bàn đã có đơn đang mở');
});

test('validation problem+json được hiển thị, 500 không lộ stack trace', async () => {
    const b = await browser();
    b.respond(async () => new Response('{"errors":{"Name":["Tên bắt buộc"]}}', { status: 400, headers: { 'content-type': 'application/problem+json' } }));
    await assert.rejects(b.api.post('/foods', {}), /Tên bắt buộc/);
    b.respond(async () => json({ message: 'SqlException at internal.cs line 1' }, 500));
    await assert.rejects(b.api.get('/menu'), (e) => e.status === 500 && !e.message.includes('SqlException'));
});

test('lỗi mạng giữ phiên; abort không bị đổi thành lỗi CORS', async () => {
    const b = await browser();
    b.respond(async () => { throw new TypeError('network failed'); });
    await assert.rejects(b.api.get('/menu'), (e) => e.status === 0);
    assert.ok(b.auth.getToken());
    b.respond(async () => { throw new DOMException('cancelled', 'AbortError'); });
    await assert.rejects(b.api.get('/menu'), (e) => e.name === 'AbortError');
    assert.equal(b.redirects.length, 0);
});

test('401 của request cũ không xoá phiên mới vừa đăng nhập', async () => {
    const b = await browser();
    let finish;
    b.respond(() => new Promise((resolve) => { finish = resolve; }));
    const pending = b.api.get('/restaurant-tables');
    b.auth.setSession({ ...profile, token: 'new-session' });
    finish(new Response(null, { status: 401 }));
    await assert.rejects(pending, (e) => e.status === 401);
    assert.equal(b.auth.getToken(), 'new-session');
    assert.equal(b.redirects.length, 0);
});

test('URL quay lại chỉ thuộc ứng dụng và không quay vào login/setup', async () => {
    for (const target of ['https://outside.example/x.html', 'javascript:alert(1)', '/pages/login.html', '/pages/setup.html']) {
        const b = await browser({ url: 'http://localhost:5500/pages/login.html?returnUrl=' + encodeURIComponent(target), token: null });
        b.auth.setSession({ ...profile, token: 'login-token' });
        assert.equal(b.auth.getReturnUrl(), 'http://localhost:5500/index.html');
    }
    const b = await browser({ url: 'http://localhost:5500/pages/login.html?returnUrl=%2Fpages%2Fpurchases.html', token: null });
    b.auth.setSession({ ...profile, token: 'login-token' });
    assert.equal(b.auth.getReturnUrl(), 'http://localhost:5500/pages/purchases.html');
});

test('hết hạn token hoặc mở trang khi chưa đăng nhập đều về login', async () => {
    const expired = 'header.' + Buffer.from(JSON.stringify({ exp: 1 })).toString('base64url') + '.sig';
    for (const token of [null, expired]) {
        const b = await browser({ token });
        assert.equal(b.auth.getToken(), null);
        assert.equal(b.redirects.length, 1);
        await assert.rejects(b.api.post('/orders', {}), (e) => e.status === 401);
        assert.equal(b.requests.length, 0);
    }
});

test('đăng xuất ở tab khác dọn sessionStorage của tab hiện tại', async () => {
    const b = await browser();
    b.localStorage.removeItem('restaurant.token');
    const event = new Event('storage');
    event.key = 'restaurant.token';
    b.window.dispatchEvent(event);
    assert.equal(b.sessionStorage.getItem('restaurant.currentUser'), null);
    assert.equal(b.redirects.length, 1);
});

test('không gửi token tới URL ngoài API', async () => {
    const b = await browser();
    await assert.rejects(b.api.get('//outside.example'), /Đường dẫn/);
    await assert.rejects(b.api.get('https://outside.example'), /Đường dẫn/);
    assert.equal(b.requests.length, 0);
});

const workspaces = {
    Waiter: ['pages/tables.html', 'pages/order.html', 'pages/order-tools.html', 'pages/account.html'],
    Chef: ['pages/kitchen.html', 'pages/account.html'],
    Cashier: ['pages/payment.html', 'pages/order-tools.html', 'pages/account.html'],
    WarehouseManager: ['pages/foods.html', 'pages/inventory.html', 'pages/purchases.html', 'pages/recipes.html',
        'pages/administration.html?tab=categories', 'pages/administration.html?tab=toppings',
        'pages/administration.html?tab=sizes', 'pages/administration.html?tab=links', 'pages/account.html'],
    Admin: ['index.html', 'pages/tables.html', 'pages/order.html', 'pages/order-tools.html', 'pages/kitchen.html',
        'pages/payment.html', 'pages/foods.html', 'pages/inventory.html', 'pages/purchases.html', 'pages/recipes.html',
        'pages/employees.html', 'pages/roles.html', 'pages/reports.html', 'pages/account.html',
        'pages/administration.html?tab=categories', 'pages/administration.html?tab=toppings',
        'pages/administration.html?tab=sizes', 'pages/administration.html?tab=links', 'pages/administration.html?tab=areas',
        'pages/administration.html?tab=tables', 'pages/administration.html?tab=promotions', 'pages/administration.html?tab=settings']
};
for (const [role, allowed] of Object.entries(workspaces)) {
    test(`${role}: chỉ cho mở các màn/tab thuộc vai trò`, async () => {
        const b = await browser({ url: 'http://localhost:5500/pages/account.html', user: { ...profile, roles: [role] } });
        for (const target of new Set(Object.values(workspaces).flat())) {
            assert.equal(b.auth.canAccessPage('http://localhost:5500/' + target), allowed.includes(target), target);
        }
    });
}

test('sau đăng nhập chọn màn mặc định theo role, không dùng returnUrl ngoài quyền', async () => {
    for (const [role, page] of [['Waiter','tables'], ['Chef','kitchen'], ['Cashier','payment'], ['WarehouseManager','inventory']]) {
        const b = await browser({ url: 'http://localhost:5500/pages/login.html?returnUrl=/pages/employees.html', token: null });
        b.auth.setSession({ ...profile, roles: [role], token: 'real-login-response' });
        assert.equal(b.auth.getReturnUrl(), `http://localhost:5500/pages/${page}.html`);
    }
});

test('returnUrl hợp quyền giữ tham số đơn và tab; chặn trang không biết và tab quản trị giả', async () => {
    const b = await browser({ url: 'http://localhost:5500/pages/login.html?returnUrl=' + encodeURIComponent('/pages/payment.html?orderId=42'), token: null });
    b.auth.setSession({ ...profile, roles: ['Cashier'], token: 'real-login-response' });
    assert.equal(b.auth.getReturnUrl(), 'http://localhost:5500/pages/payment.html?orderId=42');
    for (const value of ['https://outside.example/pages/payment.html', '/unknown.html', '/pages/administration.html?tab=unknown']) {
        assert.equal(b.auth.canAccessPage(value), false);
    }
});

test('nhiều role dùng hợp quyền; role lạ hoặc chưa có role chỉ mở hồ sơ', async () => {
    for (const roles of [['Chef', 'Cashier'], [], ['Manager']]) {
        const b = await browser({ url: 'http://localhost:5500/pages/account.html', user: { ...profile, roles } });
        assert.equal(b.auth.canAccessPage('/pages/kitchen.html'), roles.includes('Chef'));
        assert.equal(b.auth.canAccessPage('/pages/payment.html'), roles.includes('Cashier'));
        assert.equal(b.auth.canAccessPage('/pages/account.html'), true);
        assert.equal(b.auth.canAccessPage('/pages/employees.html'), false);
    }
});

test('mở URL trái quyền: đợi /users/me và không gọi API của màn bị chặn', async () => {
    let completeProfile;
    const b = await browser({ user: { ...profile, roles: ['Chef'] }, cachedUser: profile, waitForBootstrap: false,
        bootstrap: () => new Promise((resolve) => { completeProfile = resolve; }) });
    const pending = b.api.get('/restaurant-tables');
    assert.equal(b.requests.length, 1);
    assert.ok(b.requests[0].url.endsWith('/users/me'));
    completeProfile(json({ ...profile, roles: ['Chef'] }));
    await assert.rejects(pending, (e) => e.status === 403);
    assert.deepEqual(b.redirects, ['http://localhost:5500/pages/kitchen.html']);
    assert.equal(b.requests.length, 1);
    assert.equal(b.auth.isPageAllowed(), false);
});

test('lỗi xác minh hồ sơ không dùng quyền Admin trong cache để mở màn hoặc gọi API', async () => {
    const b = await browser({ bootstrap: async () => json({ message: 'Unavailable' }, 503) });
    assert.equal(b.auth.isPageAllowed(), false);
    await assert.rejects(b.api.get('/restaurant-tables'), (e) => e.status === 403);
    assert.equal(b.requests.length, 0);
    assert.ok(b.auth.getToken());
});

test('Back/Forward không giữ màn cũ sau khi chuyển sang tài khoản khác vai trò', async () => {
    const b = await browser();
    b.auth.setSession({ ...profile, roles: ['Chef'], token: 'another-session' });
    b.window.dispatchEvent(new Event('pageshow'));
    assert.deepEqual(b.redirects, ['http://localhost:5500/pages/kitchen.html']);
    assert.equal(b.auth.isPageAllowed(), false);
});

test('V2: public pages (register, public-menu) và anonymous endpoints không cần token', async () => {
    for (const page of ['register.html', 'public-menu.html']) {
        const b = await browser({ url: `http://localhost:5500/pages/${page}`, token: null });
        assert.equal(b.auth.isPublicPage(), true);
        assert.equal(b.redirects.length, 0);
        b.respond(async () => json([]));
        await b.api.get('/menu');
        await b.api.get('/foods/1');
        await b.api.get('/categories/2');
        await b.api.get('/public/tables');
        await b.api.post('/auth/customer/register', { userName: 'c1' });
        await b.api.post('/reservations/deposit/momo/notify', { orderId: 'M1' });
        assert.equal(b.requests.length, 6);
        assert.ok(b.requests.every((r) => !r.headers.has('Authorization')));
    }
});

test('V2: role Customer truy cập đúng trang và về reservations.html làm trang chủ', async () => {
    const b = await browser({ url: 'http://localhost:5500/pages/reservations.html', user: { ...profile, roles: ['Customer'] } });
    assert.equal(b.auth.getHomeUrl(), 'http://localhost:5500/pages/reservations.html');
    assert.equal(b.auth.canAccessPage('/pages/reservations.html'), true);
    assert.equal(b.auth.canAccessPage('/pages/qr-order.html'), true);
    assert.equal(b.auth.canAccessPage('/pages/public-menu.html'), true);
    assert.equal(b.auth.canAccessPage('/pages/account.html'), true);
    assert.equal(b.auth.canAccessPage('/pages/tables.html'), false);
    assert.equal(b.auth.canAccessPage('/pages/order.html'), false);
    assert.equal(b.auth.canAccessPage('/index.html'), false);
});

test('V2: index.html chưa đăng nhập gọi redirectToLogin ngay trong bootstrap', async () => {
    const b = await browser({ url: 'http://localhost:5500/index.html', token: null, waitForBootstrap: false });
    await b.auth.ready;
    assert.equal(b.redirects.length, 1);
    assert.ok(b.redirects[0].includes('/pages/public-menu.html'));
});
