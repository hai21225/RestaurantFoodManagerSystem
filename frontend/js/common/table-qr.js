(function () {
    // QR được tạo tại trình duyệt; token bàn không gửi sang dịch vụ tạo ảnh bên ngoài.
    // Bộ mã hóa: qrcode-generator 2.0.4, MIT, xem js/vendor/qrcode-generator.LICENSE.
    // Upstream cố định: kazuhikoarase/qrcode-generator@83b7e8fe3fddd3b0368dbafd6ce56995bd25e3c8/js/dist/qrcode.js.
    const appUrl = new URL("../../", document.currentScript.src);
    const baseKey = "restaurant.customerBaseUrl";
    const esc = (value) => String(value ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
    let dialog, selectedTable, currentLink = "", currentSvg = "", returnFocus;

    function normalizeBase(value) {
        let url;
        try { url = new URL(String(value).trim()); }
        catch (_) { throw new Error("Nhập địa chỉ web đầy đủ, bắt đầu bằng http:// hoặc https://."); }
        if (!["http:", "https:"].includes(url.protocol) || url.username || url.password || url.search || url.hash) {
            throw new Error("Địa chỉ web phải dùng HTTP/HTTPS, không có tài khoản, tham số hoặc dấu #.");
        }
        if (/\.html?\/?$/i.test(url.pathname)) throw new Error("Nhập địa chỉ gốc của web, không nhập đường dẫn đến trang .html.");
        url.pathname = url.pathname.replace(/\/+$/, "") + "/";
        return url.href;
    }

    function localOnly(value) {
        const host = new URL(value).hostname.toLowerCase();
        return host === "localhost" || host.endsWith(".localhost") || /^127\./.test(host)
            || host === "0.0.0.0" || host === "[::1]" || host === "[::]";
    }

    function getBase() {
        try { return window.localStorage.getItem(baseKey) || appUrl.href; }
        catch (_) { return appUrl.href; }
    }

    function buildLink(table, base = getBase()) {
        if (!table?.qrToken || !String(table.qrToken).trim()) throw new Error("Bàn chưa có mã QR. Admin cần tạo mã cho bàn trước.");
        if (table.isActive === false || String(table.status).toLowerCase() === "maintenance") {
            throw new Error("Bàn đang ngừng phục vụ. Hãy mở lại bàn trước khi tạo QR cho khách.");
        }
        const url = new URL("pages/qr-order.html", normalizeBase(base));
        // Token là nguồn nhận diện bàn; không suy ra bằng tên bàn hay số thứ tự trong danh sách.
        url.searchParams.set("qrToken", String(table.qrToken).trim());
        return url.href;
    }

    function qrSvg(link, size = 320) {
        if (typeof qrcode !== "function") throw new Error("Không tải được bộ tạo QR. Hãy tải lại trang.");
        const qr = qrcode(0, "M");
        qr.addData(link, "Byte");
        qr.make();
        const count = qr.getModuleCount(), side = count + 8;
        const cells = [];
        for (let row = 0; row < count; row++) for (let col = 0; col < count; col++) {
            if (qr.isDark(row, col)) cells.push(`M${col + 4},${row + 4}h1v1h-1z`);
        }
        return `<svg xmlns="http://www.w3.org/2000/svg" width="${size}" height="${size}" viewBox="0 0 ${side} ${side}" role="img" aria-label="Mã QR gọi món tại bàn" shape-rendering="crispEdges"><rect width="${side}" height="${side}" fill="#fff"/><path d="${cells.join("")}" fill="#000"/></svg>`;
    }

    function cardSvg(table, svg) {
        const name = `Bàn ${table.tableNumber}`;
        const area = Array.from(String(table.areaName || "")).slice(0, 56).join("");
        return `<svg xmlns="http://www.w3.org/2000/svg" width="640" height="800" viewBox="0 0 640 800"><rect width="640" height="800" fill="white"/><g fill="#111" font-family="Arial, sans-serif" text-anchor="middle"><text x="320" y="72" font-size="20" font-weight="bold">DongHai · Quét mã để gọi món</text><text x="320" y="130" font-size="36" font-weight="bold">${esc(name)}</text><text x="320" y="166" font-size="16">${esc(area)}</text></g><g transform="translate(60 202)">${svg.replace('width="320" height="320"', 'width="520" height="520"')}</g><text x="320" y="762" fill="#111" font-family="Arial, sans-serif" text-anchor="middle" font-size="18">Mở camera điện thoại và quét mã</text></svg>`;
    }

    const el = (id) => dialog.querySelector(`#${id}`);
    function notice(text, error = false) {
        el("tableQrNotice").textContent = text;
        el("tableQrNotice").classList.toggle("is-error", error);
        el("tableQrNotice").hidden = !text;
    }
    function setShareEnabled(enabled) {
        for (const id of ["tableQrDownload", "tableQrPrint", "tableQrCopy"]) el(id).disabled = !enabled;
    }

    function refreshPreview(save = false) {
        setShareEnabled(false);
        currentLink = ""; currentSvg = "";
        el("tableQrImage").replaceChildren();
        el("tableQrLink").textContent = "";
        try {
            const base = normalizeBase(el("tableQrBase").value);
            currentLink = buildLink(selectedTable, base);
            currentSvg = qrSvg(currentLink);
            el("tableQrBase").value = base;
            el("tableQrImage").innerHTML = currentSvg;
            el("tableQrLink").textContent = currentLink;
            let stored = true;
            if (save) {
                try { window.localStorage.setItem(baseKey, base); }
                catch (_) { stored = false; }
            }
            const local = localOnly(currentLink);
            setShareEnabled(!local);
            notice(local ? "Địa chỉ này chỉ mở được trên máy hiện tại. Nhập tên miền hoặc IP máy chủ mà điện thoại khách truy cập được để tải/in QR."
                : !stored ? "QR đã cập nhật. Trình duyệt không lưu được địa chỉ; lần mở sau cần nhập lại."
                : "Web và API đều cần truy cập được từ điện thoại. Quét thử trước khi in; khách đăng nhập xong sẽ trở lại đúng bàn.");
        } catch (error) { notice(error.message, true); }
    }

    function ensureDialog() {
        if (dialog) return;
        dialog = document.createElement("dialog");
        dialog.id = "tableQrDialog";
        dialog.className = "table-qr-dialog";
        dialog.setAttribute("aria-labelledby", "tableQrTitle");
        dialog.innerHTML = `<div class="table-qr-heading"><div><p class="table-qr-brand">DongHai · Quét mã để gọi món</p><h2 id="tableQrTitle"></h2><p id="tableQrArea"></p></div><button type="button" id="tableQrClose" class="dialog-close-button" aria-label="Đóng mã QR">×</button></div>
            <div id="tableQrImage" class="table-qr-image"></div><p class="table-qr-scan-hint">Mở camera điện thoại và quét mã để gọi món tại bàn này.</p>
            <div class="table-qr-controls"><form id="tableQrSettings"><label for="tableQrBase">Địa chỉ web khách truy cập</label><div class="table-qr-address"><input id="tableQrBase" type="url" required maxlength="1200" placeholder="https://ten-mien-quan hoặc http://IP-máy-chủ:5500"><button class="secondary-action" type="submit">Cập nhật QR</button></div><small>Nhập địa chỉ gốc của web, kèm thư mục triển khai nếu có. Địa chỉ được lưu trên trình duyệt này.</small></form>
            <p id="tableQrNotice" class="table-qr-notice" role="status" hidden></p><code id="tableQrLink" class="table-qr-link"></code>
            <div class="table-qr-actions"><button id="tableQrCopy" class="secondary-action" type="button">Sao chép link</button><button id="tableQrPrint" class="secondary-action" type="button">In QR</button><button id="tableQrDownload" class="primary-action" type="button">Tải ảnh PNG</button></div></div>`;
        document.body.appendChild(dialog);
        el("tableQrClose").addEventListener("click", () => dialog.close());
        dialog.addEventListener("close", () => { document.body.classList.remove("table-qr-printing"); returnFocus?.focus(); });
        el("tableQrSettings").addEventListener("submit", (event) => { event.preventDefault(); refreshPreview(true); });
        el("tableQrBase").addEventListener("input", () => { setShareEnabled(false); notice("Nhấn Cập nhật QR để áp dụng địa chỉ mới."); });
        el("tableQrCopy").addEventListener("click", async () => {
            if (el("tableQrCopy").disabled || !currentLink) return;
            try { await navigator.clipboard.writeText(currentLink); notice("Đã sao chép link gọi món của bàn."); }
            catch (_) { notice("Không sao chép tự động được. Bạn có thể chọn và sao chép đường link bên trên."); }
        });
        el("tableQrDownload").addEventListener("click", downloadPng);
        el("tableQrPrint").addEventListener("click", () => {
            if (el("tableQrPrint").disabled || !currentSvg) return;
            document.body.classList.add("table-qr-printing");
            window.addEventListener("afterprint", () => document.body.classList.remove("table-qr-printing"), { once: true });
            try { window.print(); }
            catch (_) { document.body.classList.remove("table-qr-printing"); notice("Không mở được cửa sổ in. Hãy tải ảnh PNG để in.", true); }
        });
    }

    async function downloadPng() {
        if (el("tableQrDownload").disabled || !currentSvg) return;
        const table = selectedTable, svg = cardSvg(table, currentSvg), link = currentLink;
        const button = el("tableQrDownload");
        button.disabled = true;
        try {
            const image = new Image();
            await new Promise((resolve, reject) => {
                image.onload = resolve; image.onerror = () => reject(new Error("Không tạo được ảnh QR. Hãy dùng nút In QR."));
                image.src = `data:image/svg+xml;charset=utf-8,${encodeURIComponent(svg)}`;
            });
            const canvas = document.createElement("canvas");
            canvas.width = 1280; canvas.height = 1600;
            const context = canvas.getContext("2d");
            if (!context) throw new Error("Trình duyệt không hỗ trợ tải ảnh. Hãy dùng nút In QR.");
            context.drawImage(image, 0, 0, canvas.width, canvas.height);
            const blob = await new Promise((resolve) => canvas.toBlob(resolve, "image/png"));
            if (!blob) throw new Error("Không tạo được ảnh QR. Hãy dùng nút In QR.");
            const url = URL.createObjectURL(blob), anchor = document.createElement("a");
            anchor.href = url;
            anchor.download = `QR-ban-${String(table.tableNumber).replace(/[^\p{L}\p{N}_-]/gu, "-") || table.tableId}.png`;
            document.body.appendChild(anchor); anchor.click(); anchor.remove();
            window.setTimeout(() => URL.revokeObjectURL(url), 1000);
        } catch (error) { notice(error.message, true); }
        finally { if (currentLink === link) button.disabled = localOnly(link) || el("tableQrCopy").disabled; }
    }

    function open(table) {
        const auth = window.restaurantAuth;
        if (!auth?.isPageAllowed() || !auth.hasRole("Admin", "Waiter")) throw new Error("Bạn không có quyền xem mã QR bàn.");
        // Kiểm tra trước khi mở để không giữ QR của bàn trước trong hộp thoại.
        buildLink(table, appUrl.protocol === "file:" ? "http://localhost/" : appUrl.href);
        ensureDialog();
        selectedTable = { ...table };
        returnFocus = document.activeElement;
        el("tableQrTitle").textContent = `Bàn ${table.tableNumber}`;
        el("tableQrArea").textContent = table.areaName || "";
        el("tableQrBase").value = getBase();
        refreshPreview();
        if (!dialog.open) dialog.showModal();
    }

    window.addEventListener("restaurant:auth-changed", () => {
        const auth = window.restaurantAuth;
        if (dialog?.open && (!auth?.isPageAllowed() || !auth.hasRole("Admin", "Waiter"))) dialog.close();
    });

    window.restaurantTableQr = Object.freeze({ open, buildLink, normalizeBase, localOnly, qrSvg, cardSvg });
})();
