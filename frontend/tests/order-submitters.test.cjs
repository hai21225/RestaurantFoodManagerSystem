const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const context = { window: {} };
vm.runInNewContext(fs.readFileSync(path.join(__dirname, '../js/common/order-submitters.js'), 'utf8'), context);
const { identity, receiptHtml } = context.window.restaurantOrderSubmitters;

test('Nhãn người gửi dựa vào nhóm đã lưu, không dựa người mở đơn hoặc vai trò hiện tại', () => {
    assert.equal(identity({ submittedByType: 'Customer', submittedByName: ' Đông ', roles: ['Waiter'] }).text, 'Khách hàng: Đông');
    assert.equal(identity({ submittedByType: 'Staff', submittedByName: 'An', customerUserId: 5 }).text, 'Nhân viên: An');
    for (const source of [null, {}, { waiterName: 'Tên cũ', createdBy: 9 }, { submittedByName: 'Tên có nhưng không biết nhóm' }, { submittedByType: 'Customer', submittedByName: ' ' }, { submittedByType: '__proto__', submittedByName: 'An' }]) {
        assert.equal(identity(source).text, 'Người gửi: Chưa xác định');
    }
});

test('Phiếu đơn ghi từng đợt với mã phiếu, mã dòng, loại lượt và giờ gửi', () => {
    const html = receiptHtml([
        { kitchenOrderId: 23, submittedByType: 'Customer', submittedByName: 'Đông', submissionKind: 'OrderSubmission', sentAt: 'first', orderItemIds: [29, 30] },
        { kitchenOrderId: 24, submittedByType: 'Staff', submittedByName: 'An', submissionKind: 'QuantityIncrease', sentAt: 'second', orderItemIds: [31] },
        { kitchenOrderId: 25, submittedByName: 'Không suy nhóm', orderItemIds: [32] }
    ], value => ({ first: '12:00', second: '12:05' }[value] || '—'));
    assert.match(html, /Phiếu #23 · Dòng món #29, #30 · Khách hàng: Đông/);
    assert.match(html, /Phiếu #24 · Dòng món #31 · Nhân viên: An/);
    assert.match(html, /Tăng số lượng · Gửi lúc 12:05/);
    assert.match(html, /Phiếu #25 · Dòng món #32 · Người gửi: Chưa xác định/);
    assert.doesNotMatch(html, /Không suy nhóm/);
    assert.match(receiptHtml(null, () => ''), /Người gửi: Chưa xác định/);
});

test('Tên người gửi và mã đối chiếu chỉ là text đã escape trên phiếu đơn', () => {
    const payload = '<img src=x onerror="alert(1)">';
    const html = receiptHtml([{ kitchenOrderId: payload, submittedByType: 'Staff', submittedByName: payload, orderItemIds: [payload] }], () => payload);
    assert.doesNotMatch(html, /<img|<script/);
    assert.match(html, /&lt;img src=x onerror=&quot;alert\(1\)&quot;&gt;/);
});
