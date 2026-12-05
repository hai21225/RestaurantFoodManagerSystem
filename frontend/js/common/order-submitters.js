(function () {
    const esc = (value) => String(value ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
    function identity(source) {
        const label = source?.submittedByType === "Customer" ? "Khách hàng" : source?.submittedByType === "Staff" ? "Nhân viên" : null;
        const name = typeof source?.submittedByName === "string" ? source.submittedByName.trim() : "";
        // Không đoán từ waiterName, người mở đơn hoặc vai trò hiện tại của tài khoản.
        return label && name ? { label, name, text: `${label}: ${name}` }
            : { label: "Người gửi", name: "Chưa xác định", text: "Người gửi: Chưa xác định" };
    }
    function receiptHtml(submissions, formatTime) {
        const rows = Array.isArray(submissions) ? submissions : [];
        return `<section class="receipt-submissions"><h2>Lượt gửi món</h2>${rows.length ? `<ul>${rows.map((source) => {
            const sender = identity(source);
            const ids = Array.isArray(source.orderItemIds) ? source.orderItemIds : [];
            const kind = source.submissionKind === "OrderSubmission" ? "Lượt gửi món" : source.submissionKind === "QuantityIncrease" ? "Tăng số lượng" : "Loại lượt chưa xác định";
            return `<li><p>Phiếu #${esc(source.kitchenOrderId)} · Dòng món ${ids.length ? ids.map((id) => `#${esc(id)}`).join(", ") : "chưa xác định"} · ${esc(sender.text)}</p>
                <p>${esc(kind)} · Gửi lúc ${esc(formatTime(source.sentAt))} (giờ Việt Nam)</p></li>`;
        }).join("")}</ul>` : "<p>Người gửi: Chưa xác định</p>"}</section>`;
    }
    window.restaurantOrderSubmitters = Object.freeze({ identity, receiptHtml });
})();
