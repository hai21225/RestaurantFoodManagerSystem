(function () {
    const tablesData = window.tablesData || {
        areas: [],
        statuses: [],
        tables: []
    };

    const state = {
        page: 1,
        total: 0,
        loading: false,
        version: 0,
        summary: { empty: 0, serving: 0, reserved: 0, inactive: 0 },
        area: "all",
        status: "active",
        selectedTableId: tablesData.tables[0]?.id || null
    };

    const tablesSummary = document.querySelector("#tablesSummary");
    const areaFilters = document.querySelector("#areaFilters");
    const statusFilters = document.querySelector("#statusFilters");
    const restaurantMap = document.querySelector("#restaurantMap");
    const visibleTableCount = document.querySelector("#visibleTableCount");
    const selectedTable = document.querySelector("#selectedTable");
    const tableDetail = document.querySelector(".table-detail");
    const selectedTableStatus = document.querySelector("#selectedTableStatus");
    const closeTableDetailButton = document.querySelector("#closeTableDetailButton");
    const refreshTablesButton = document.querySelector("#refreshTablesButton");
    const addTableButton = document.querySelector("#addTableButton");
    const tableDialog = document.querySelector("#tableDialog");
    const tableForm = document.querySelector("#tableForm");
    const tableSubmit = document.querySelector("#tableSubmit");
    const tableFormMessage = document.querySelector("#tableFormMessage");
    const tableLifecycleDialog = document.querySelector("#tableLifecycleDialog");
    const tableLifecycleTitle = document.querySelector("#tableLifecycleTitle");
    const tableLifecycleName = document.querySelector("#tableLifecycleName");
    const tableLifecycleNotice = document.querySelector("#tableLifecycleNotice");
    const tableLifecycleMessage = document.querySelector("#tableLifecycleMessage");
    const tableLifecycleConfirm = document.querySelector("#tableLifecycleConfirm");
    const auth = window.restaurantAuth;
    const canManageTables = () => auth.isPageAllowed() && auth.hasRole("Admin");
    const canPlaceOrder = () => auth.isPageAllowed() && auth.hasRole("Admin", "Waiter");

    const escapeHtml = (value) => String(value ?? "").replace(/[&<>"']/g, (char) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[char]));
    const depositLabels = {
        None: "Không cần cọc",
        Pending: "Chờ đặt cọc",
        Paid: "Đã đặt cọc",
        AppliedToOrder: "Đã trừ vào hóa đơn",
        Refunded: "Đã hoàn cọc",
        Forfeited: "Mất cọc"
    };

    function formatReservationTime(value) {
        if (!value) return "—";
        const parsed = new Date(value);
        if (Number.isNaN(parsed.getTime())) return String(value);
        return parsed.toLocaleString("vi-VN", {
            day: "2-digit", month: "2-digit",
            hour: "2-digit", minute: "2-digit",
            hourCycle: "h23"
        });
    }

    function isReservationOverdue(reservation) {
        if (!reservation) return false;
        if (reservation.isOverdue === true) return true;
        if (!reservation.reservedTo) return false;
        const toMs = Date.parse(reservation.reservedTo);
        return Number.isFinite(toMs) && Date.now() > toMs;
    }

    function normalizeStatus(status, isActive) {
        if (!isActive) return { value: "deleted", label: "Đã xóa" };
        const value = String(status || "").toLowerCase();
        if (value === "occupied") return { value: "serving", label: "Có khách" };
        if (value === "reserved") return { value: "reserved", label: "Đang có khách giữ" };
        if (value === "maintenance") return { value: "inactive", label: "Bảo trì" };
        return { value: "empty", label: "Trống" };
    }

    function populateAreaOptions() {
        const select = tableForm.elements.areaId;
        if (!select) {
            return;
        }

        const areas = tablesData.areas.filter((area) =>
            area.value !== "all" && area.isActive !== false && /^\d+$/.test(area.value));
        select.innerHTML = areas.length
            ? areas.map((area) => `<option value="${area.value}">${area.label}</option>`).join("")
            : '<option value="">Chưa có khu vực</option>';
    }

    async function loadTables() {
        const version = ++state.version;
        state.loading = true;
        refreshTablesButton.disabled = true;
        refreshTablesButton.textContent = "Đang tải...";
        renderPager();
        try {
            const effectiveStatus = !canManageTables() && ["all", "deleted"].includes(state.status) ? "active" : state.status;
            const query = new URLSearchParams({
                page: String(state.page),
                pageSize: "10",
                area: state.area,
                status: effectiveStatus
            });
            const [pagedResult, areaResult] = await Promise.all([
                window.restaurantApi.get(`/restaurant-tables/paged?${query}`),
                window.restaurantApi.get("/table-areas?includeInactive=true").catch(() => [])
            ]);
            if (version !== state.version) return;

            const result = Array.isArray(pagedResult?.items) ? pagedResult.items : [];
            const total = Number.isInteger(pagedResult?.total) ? pagedResult.total : result.length;
            const last = Math.max(1, Math.ceil(total / 10));
            if (!result.length && state.page > last) {
                state.page = last;
                state.loading = false;
                return loadTables();
            }

            state.total = total;
            state.summary = pagedResult?.summary || null;

            const areas = [{ value: "all", label: "Tất cả", isActive: true }];
            for (const area of areaResult) {
                areas.push({
                    value: String(area.areaId),
                    label: area.areaName,
                    isActive: area.isActive
                });
            }
            for (const table of result) {
                if (!table.areaId) {
                    if (!areas.some((area) => area.value === "unassigned")) {
                        areas.push({ value: "unassigned", label: "Chưa phân khu", isActive: false });
                    }
                    continue;
                }

                const value = String(table.areaId);
                if (!areas.some((area) => area.value === value)) {
                    areas.push({
                        value,
                        label: table.areaName || `Khu vực ${value}`,
                        isActive: true
                    });
                }
            }
            tablesData.areas = areas;

            tablesData.tables = result.map((table) => {
                const status = normalizeStatus(table.status, table.isActive);
                return {
                    id: table.tableId,
                    name: `Bàn ${table.tableNumber}`,
                    tableNumber: table.tableNumber,
                    qrToken: table.qrToken,
                    area: table.areaId ? String(table.areaId) : "unassigned",
                    areaLabel: table.areaName || "Chưa phân khu",
                    seats: table.capacity,
                    isActive: table.isActive,
                    status: status.value,
                    statusLabel: status.label,
                    activeReservation: table.activeReservation || null
                };
            });

            if (!tablesData.areas.some((area) => area.value === state.area)) {
                state.area = "all";
            }

            const selectionStillExists = tablesData.tables.some((table) => table.id === state.selectedTableId);
            if (!selectionStillExists) {
                state.selectedTableId = tablesData.tables.find((table) => table.isActive)?.id
                    || tablesData.tables[0]?.id
                    || null;
            }

            populateAreaOptions();
            render();
        } catch (error) {
            if (version !== state.version) return;
            tablesData.tables = [];
            state.total = 0;
            render();
            restaurantMap.innerHTML = `<div class="empty-state"><strong>Không tải được dữ liệu bàn</strong><span>${error.message}</span></div>`;
        } finally {
            if (version === state.version) {
                state.loading = false;
                refreshTablesButton.disabled = false;
                refreshTablesButton.textContent = "Làm mới";
                renderPager();
            }
        }
    }

    function getFilteredTables() {
        return tablesData.tables.filter((table) => canManageTables() || table.isActive);
    }

    function renderPager() {
        const pageEl = document.querySelector("#tablesPage");
        const prevEl = document.querySelector("#tablesPrev");
        const nextEl = document.querySelector("#tablesNext");
        if (!pageEl || !prevEl || !nextEl) return;
        const last = Math.max(1, Math.ceil(state.total / 10));
        pageEl.textContent = `Trang ${state.page} / ${last} · ${state.total} bàn · 10 mục/trang`;
        prevEl.disabled = state.loading || state.page <= 1;
        nextEl.disabled = state.loading || state.page * 10 >= state.total;
    }

    function renderSummary() {
        const s = state.summary;
        const summary = [
            { label: "Trống", value: s ? s.empty : tablesData.tables.filter((table) => table.status === "empty").length },
            { label: "Có khách", value: s ? s.serving : tablesData.tables.filter((table) => table.status === "serving").length },
            { label: "Đang giữ", value: s ? s.reserved : tablesData.tables.filter((table) => table.status === "reserved").length },
            { label: "Bảo trì", value: s ? s.inactive : tablesData.tables.filter((table) => table.status === "inactive").length }
        ];

        tablesSummary.innerHTML = summary.map((item) => `
            <article class="table-summary-card">
                <span>${item.label}</span>
                <strong>${item.value}</strong>
            </article>
        `).join("");
    }

    function renderFilterOptions(container, items, activeValue) {
        const escape = (value) => String(value).replace(/[&<>"']/g, (char) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[char]));
        container.innerHTML = items.map((item) => `
            <option value="${escape(item.value)}">${escape(item.label)}</option>
        `).join("");
        container.value = activeValue;
    }

    function renderFilters() {
        renderFilterOptions(areaFilters, tablesData.areas, state.area);

        const statuses = canManageTables() ? tablesData.statuses
            : tablesData.statuses.filter((item) => !["all", "deleted"].includes(item.value));
        renderFilterOptions(statusFilters, statuses, state.status);
    }

    function renderTableCards() {
        const filteredTables = getFilteredTables();
        if (!filteredTables.some((table) => table.id === state.selectedTableId)) state.selectedTableId = filteredTables[0]?.id || null;

        visibleTableCount.textContent = `${state.total} bàn`;

        if (!filteredTables.length) {
            restaurantMap.innerHTML = `
                <div class="empty-state">
                    <strong>Không có bàn phù hợp</strong>
                    <span>Thử chọn khu vực hoặc trạng thái khác.</span>
                </div>
            `;
            return;
        }

        restaurantMap.innerHTML = filteredTables.map((table) => {
            const res = table.status === "reserved" ? table.activeReservation : null;
            const overdue = isReservationOverdue(res);
            const resNote = res
                ? `<span class="table-card-res-note">${escapeHtml(res.customerName || "Khách đặt")} · ${escapeHtml(formatReservationTime(res.reservedFrom))}</span>${overdue ? '<span class="table-card-overdue">Quá giờ hẹn</span>' : ""}`
                : "";
            return `
            <button
                class="restaurant-table-card status-${table.status}${table.id === state.selectedTableId ? " is-selected" : ""}"
                type="button"
                data-table-id="${table.id}"
            >
                <div class="table-card-header">
                    <strong>${escapeHtml(table.name)}</strong>
                    <span class="status status-${table.status}">${escapeHtml(table.statusLabel)}</span>
                </div>
                <span class="table-card-symbol" aria-hidden="true"><svg viewBox="0 0 64 48" fill="none" stroke="currentColor" stroke-width="2"><rect x="14" y="10" width="36" height="28" rx="7"/><path d="M22 4v6m20-6v6M22 38v6m20-6v6M7 17h7M7 31h7m36-14h7m-7 14h7"/></svg></span><span class="table-area">${escapeHtml(table.areaLabel)}</span>
                <span class="table-seats">${table.seats} chỗ</span>
                ${resNote}
            </button>
        `;
        }).join("");

        restaurantMap.querySelectorAll("[data-table-id]").forEach((button) => {
            button.addEventListener("click", () => {
                state.selectedTableId = Number(button.dataset.tableId);
                renderTableCards();
                renderSelectedTable();
                openTableDetail();
            });
        });
    }

    function renderSelectedTable() {
        const table = tablesData.tables.find((item) => item.id === state.selectedTableId);

        if (!table) {
            selectedTableStatus.textContent = "Chưa chọn";
            selectedTable.innerHTML = "<p>Chọn một bàn để xem chi tiết và thao tác tiếp theo.</p>";
            return;
        }

        selectedTableStatus.textContent = table.statusLabel;
        const isActive = table.isActive;
        const isMaintenance = table.status === "inactive";
        const isReserved = table.status === "reserved";
        const res = isReserved ? table.activeReservation : null;
        const overdue = isReservationOverdue(res);
        const canOrder = canPlaceOrder() && isActive && !isMaintenance && !isReserved;
        const canChangeState = canManageTables() && isActive && table.status !== "serving" && !isReserved;
        const orderAction = canOrder
            ? `<button class="primary-action" type="button" data-action="order-table">
                    ${table.status === "empty" ? "Đặt món cho bàn này" : "Xem / thêm món"}
               </button>`
            : "";
        const reservationActions = canPlaceOrder() && isActive && isReserved && res
            ? `<button class="primary-action" type="button" data-action="seat-reservation" data-reservation-id="${res.reservationId}">
                    Xác nhận khách tới
               </button>
               <button class="secondary-action" type="button" data-action="noshow-reservation" data-reservation-id="${res.reservationId}"
                    ${overdue ? "" : 'disabled title="Chưa quá giờ hẹn, không thể trả bàn sớm"'}>
                    Quá giờ — Trả bàn thủ công
               </button>`
            : "";
        const maintenanceAction = !canManageTables() ? "" : isActive && table.status === "empty"
            ? `<button class="secondary-action" type="button" data-action="maintenance-table">Bảo trì</button>`
            : isActive && isMaintenance
                ? `<button class="secondary-action" type="button" data-action="end-maintenance">Kết thúc bảo trì</button>`
                : "";
        const lifecycleAction = !canManageTables() ? "" : !isActive
            ? `<button class="primary-action" type="button" data-action="restore-table">Khôi phục bàn</button>`
            : `<button class="danger-action" type="button" data-action="delete-table"
                    ${canChangeState ? "" : `disabled title="${isReserved ? "Bàn đang có lịch đặt giữ chỗ" : "Bàn đang có đơn chưa thanh toán"}"`}>
                    Xóa bàn
               </button>`;
        const actionHint = !isActive
            ? '<p class="table-action-hint">Bàn đang ngừng sử dụng. Khôi phục để phục vụ lại.</p>'
            : table.status === "serving"
                ? '<p class="table-action-hint">Bàn chỉ trở về trống sau khi thanh toán hoặc hủy đơn.</p>'
                : isReserved
                    ? `<p class="table-action-hint">${overdue
                        ? "Đã quá giờ hẹn. Có thể xác nhận khách tới hoặc bấm trả bàn thủ công."
                        : "Bàn đang được giữ cho khách đặt trước (khóa mở đơn vãng lai). Chưa quá giờ hẹn, không thể trả bàn sớm."}</p>`
                    : isMaintenance
                        ? '<p class="table-action-hint">Bàn đang bảo trì và không nhận đơn mới.</p>'
                        : "";

        const depositText = res ? (depositLabels[res.depositStatus] || res.depositStatus || "—") : "";
        const depositAmountText = res && res.depositAmount > 0 ? ` (${Number(res.depositAmount).toLocaleString("vi-VN")}đ)` : "";
        const reservationSection = res
            ? `<div class="reservation-detail-box">
                    <div class="reservation-detail-row">
                        <strong>Lịch đặt #${res.reservationId}</strong>
                        <span>${res.partySize} khách</span>
                    </div>
                    <div class="reservation-detail-row">
                        <span>Khách hàng</span>
                        <strong>${escapeHtml(res.customerName || "—")}</strong>
                    </div>
                    <div class="reservation-detail-row">
                        <span>Số điện thoại</span>
                        <strong>${escapeHtml(res.customerPhone || "—")}</strong>
                    </div>
                    <div class="reservation-detail-row">
                        <span>Giờ hẹn</span>
                        <strong>${escapeHtml(formatReservationTime(res.reservedFrom))} → ${escapeHtml(formatReservationTime(res.reservedTo))}</strong>
                    </div>
                    <div class="reservation-detail-row">
                        <span>Tiền cọc</span>
                        <strong>${escapeHtml(depositText)}${escapeHtml(depositAmountText)}</strong>
                    </div>
                    ${overdue ? '<div class="reservation-overdue-alert">Đã quá giờ hẹn — Có thể trả bàn thủ công nếu khách không tới.</div>' : ""}
               </div>`
            : "";

        selectedTable.innerHTML = `
            <div class="table-detail-body">
                <div class="detail-title">
                    <strong>${escapeHtml(table.name)}</strong>
                    <span>${escapeHtml(table.areaLabel)}</span>
                </div>

                <div class="detail-grid">
                    <div class="detail-item">
                        <span>Số ghế</span>
                        <strong>${table.seats}</strong>
                    </div>
                    <div class="detail-item">
                        <span>Trạng thái</span>
                        <strong>${escapeHtml(table.statusLabel)}</strong>
                    </div>
                </div>

                ${reservationSection}

                <div class="detail-actions">
                    ${orderAction}
                    ${canPlaceOrder() && isActive && !isMaintenance && table.qrToken ? '<button class="secondary-action" type="button" data-action="view-table-qr">Xem QR bàn</button>' : ""}
                    ${reservationActions}
                    ${maintenanceAction}
                    ${lifecycleAction}
                </div>
                ${actionHint}
            </div>
        `;
    }

    function saveSelectedTableForOrder() {
        const table = tablesData.tables.find((item) => item.id === state.selectedTableId);

        if (!canPlaceOrder() || !table?.isActive || table.status === "inactive" || table.status === "reserved") {
            return;
        }

        window.localStorage.setItem("restaurant.selectedTable", JSON.stringify({
            id: table.id,
            name: table.name,
            areaLabel: table.areaLabel,
            status: table.status,
            statusLabel: table.statusLabel
        }));

        window.location.href = `order.html?tableId=${encodeURIComponent(table.id)}&ui=20261201-ten3`;
    }

    function openTableDetail() {
        tableDetail.classList.add("is-open");
    }

    function closeTableDetail() {
        tableDetail.classList.remove("is-open");
    }

    let lifecycleMode = "delete";

    function openTableLifecycleDialog(mode) {
        if (!canManageTables()) return;
        const table = tablesData.tables.find((item) => item.id === state.selectedTableId);
        if (!table) {
            return;
        }

        const config = {
            delete: {
                title: "Xóa bàn khỏi danh sách sử dụng",
                notice: "Bàn sẽ biến mất khỏi danh sách đang dùng. Chọn bộ lọc Đã xóa để xem hoặc khôi phục; lịch sử đơn hàng vẫn được giữ lại.",
                confirm: "Xóa bàn",
                className: "danger-action"
            },
            restore: {
                title: "Khôi phục bàn",
                notice: "Bàn sẽ trở lại trạng thái trống và có thể được nhân viên chọn để đặt món.",
                confirm: "Khôi phục bàn",
                className: "primary-action"
            },
            maintenance: {
                title: "Đưa bàn vào bảo trì",
                notice: "Bàn sẽ tạm ngừng nhận đơn nhưng vẫn hiển thị trên sơ đồ với trạng thái Bảo trì.",
                confirm: "Bảo trì",
                className: "secondary-action"
            },
            "end-maintenance": {
                title: "Kết thúc bảo trì",
                notice: "Bàn sẽ trở lại trạng thái trống và có thể nhận đơn mới.",
                confirm: "Kết thúc bảo trì",
                className: "primary-action"
            }
        }[mode];

        if (!config) {
            return;
        }

        lifecycleMode = mode;
        tableLifecycleTitle.textContent = config.title;
        tableLifecycleName.textContent = table.name;
        tableLifecycleNotice.textContent = config.notice;
        tableLifecycleMessage.textContent = "";
        tableLifecycleMessage.className = "form-message";
        tableLifecycleConfirm.textContent = config.confirm;
        tableLifecycleConfirm.className = config.className;
        tableLifecycleDialog.showModal();
    }

    function render() {
        renderSummary();
        renderFilters();
        renderPager();
        renderTableCards();
        renderSelectedTable();
    }

    refreshTablesButton.addEventListener("click", loadTables);
    areaFilters.addEventListener("change", () => { state.area = areaFilters.value; state.page = 1; return loadTables(); });
    statusFilters.addEventListener("change", () => { state.status = statusFilters.value; state.page = 1; return loadTables(); });
    document.querySelector("#tablesPrev")?.addEventListener("click", () => { if (!state.loading && state.page > 1) { state.page--; return loadTables(); } });
    document.querySelector("#tablesNext")?.addEventListener("click", () => { if (!state.loading && state.page * 10 < state.total) { state.page++; return loadTables(); } });

    addTableButton.addEventListener("click", () => {
        if (!canManageTables()) return;
        tableForm.reset();
        tableForm.elements.capacity.value = "4";
        populateAreaOptions();
        tableFormMessage.textContent = "";
        tableFormMessage.className = "form-message";
        tableDialog.showModal();
        tableForm.elements.tableNumber.focus();
    });

    document.querySelectorAll("[data-close-table-dialog]").forEach((button) => {
        button.addEventListener("click", () => {
            tableDialog.close();
            addTableButton.focus();
        });
    });

    document.querySelectorAll("[data-close-table-lifecycle]").forEach((button) => {
        button.addEventListener("click", () => {
            tableLifecycleDialog.close();
        });
    });

    tableForm.addEventListener("submit", async (event) => {
        event.preventDefault();
        if (!canManageTables()) return;
        tableFormMessage.textContent = "";

        if (!tableForm.checkValidity()) {
            tableForm.reportValidity();
            return;
        }

        const data = new FormData(tableForm);
        tableSubmit.disabled = true;
        tableSubmit.textContent = "Đang tạo...";

        const areaValue = data.get("areaId");

        try {
            await window.restaurantApi.post("/restaurant-tables", {
                tableNumber: data.get("tableNumber").trim(),
                capacity: Number(data.get("capacity")),
                areaId: areaValue ? Number(areaValue) : null
            });
            tableDialog.close();
            await loadTables();
        } catch (error) {
            tableFormMessage.textContent = error.message;
            tableFormMessage.className = "form-message is-error";
        } finally {
            tableSubmit.disabled = false;
            tableSubmit.textContent = "Tạo bàn";
        }
    });

    closeTableDetailButton.addEventListener("click", closeTableDetail);

    selectedTable.addEventListener("click", async (event) => {
        if (event.target.closest('[data-action="order-table"]')) {
            saveSelectedTableForOrder();
            return;
        }

        const btn = event.target.closest("[data-action]");
        const action = btn?.dataset.action;
        if (action === "view-table-qr") {
            if (!canPlaceOrder() || state.loading) return;
            const table = tablesData.tables.find((item) => item.id === state.selectedTableId);
            if (!table) return;
            try { window.restaurantTableQr.open({ tableId: table.id, tableNumber: table.tableNumber, qrToken: table.qrToken, areaName: table.areaLabel, isActive: table.isActive, status: table.status === "inactive" ? "Maintenance" : table.status }); }
            catch (error) { window.alert(error.message); }
            return;
        }
        if (action === "seat-reservation" || action === "noshow-reservation") {
            if (!canPlaceOrder() || btn.disabled) return;
            const reservationId = Number(btn.dataset.reservationId);
            if (!reservationId) return;
            const notice = document.getElementById("tableListNotice");
            const originalText = btn.textContent;
            btn.disabled = true;
            btn.textContent = "Đang xử lý...";
            try {
                if (action === "seat-reservation") {
                    await window.restaurantApi.post(`/reservations/${reservationId}/seat`);
                    if (notice) {
                        notice.textContent = `Đã xác nhận khách tới cho lịch #${reservationId}. Bàn đã chuyển sang phục vụ.`;
                        notice.className = "ui-message";
                    }
                } else {
                    await window.restaurantApi.post(`/reservations/${reservationId}/no-show`);
                    if (notice) {
                        notice.textContent = `Đã đánh dấu quá giờ và trả bàn thủ công cho lịch #${reservationId}.`;
                        notice.className = "ui-message";
                    }
                }
                await loadTables();
            } catch (error) {
                if (notice) {
                    notice.textContent = error.message || "Không thể cập nhật trạng thái đặt bàn.";
                    notice.className = "ui-message is-error";
                }
                btn.disabled = false;
                btn.textContent = originalText;
            }
            return;
        }

        if (action === "delete-table") {
            openTableLifecycleDialog("delete");
        } else if (action === "restore-table") {
            openTableLifecycleDialog("restore");
        } else if (action === "maintenance-table") {
            openTableLifecycleDialog("maintenance");
        } else if (action === "end-maintenance") {
            openTableLifecycleDialog("end-maintenance");
        }
    });

    tableLifecycleConfirm.addEventListener("click", async () => {
        if (!canManageTables()) return;
        const table = tablesData.tables.find((item) => item.id === state.selectedTableId);
        if (!table) {
            return;
        }

        const progressLabels = {
            delete: "Đang xóa...",
            restore: "Đang khôi phục...",
            maintenance: "Đang cập nhật...",
            "end-maintenance": "Đang cập nhật..."
        };
        const doneLabels = {
            delete: "Xóa bàn",
            restore: "Khôi phục bàn",
            maintenance: "Bảo trì",
            "end-maintenance": "Kết thúc bảo trì"
        };

        tableLifecycleConfirm.disabled = true;
        tableLifecycleConfirm.textContent = progressLabels[lifecycleMode] || "Đang xử lý...";

        try {
            if (lifecycleMode === "delete") {
                await window.restaurantApi.delete(`/restaurant-tables/${table.id}`);
            } else if (lifecycleMode === "maintenance") {
                await window.restaurantApi.patch(`/restaurant-tables/${table.id}/maintenance?enabled=true`);
            } else {
                await window.restaurantApi.patch(`/restaurant-tables/${table.id}/maintenance?enabled=false`);
            }
            tableLifecycleDialog.close();
            if (lifecycleMode === "delete" || lifecycleMode === "restore") state.status = "active";
            if (lifecycleMode === "delete") { state.selectedTableId = null; closeTableDetail(); }
            await loadTables();
            document.getElementById("tableListNotice").textContent = lifecycleMode === "delete" ? "Đã xóa bàn khỏi danh sách đang dùng. Xem lại tại bộ lọc Đã xóa." : "Đã cập nhật bàn và tải lại dữ liệu.";
        } catch (error) {
            tableLifecycleMessage.textContent = error.message;
            tableLifecycleMessage.className = "form-message is-error";
        } finally {
            tableLifecycleConfirm.disabled = false;
            tableLifecycleConfirm.textContent = doneLabels[lifecycleMode] || "Xử lý";
        }
    });

    const manageTablesButton = document.getElementById("manageTablesButton");
    const updateTableManagement = () => {
        const allowed = canManageTables();
        manageTablesButton.hidden = !allowed;
        addTableButton.hidden = !allowed;
        if (!allowed) {
            tableDialog.close();
            tableLifecycleDialog.close();
            if (["all", "deleted"].includes(state.status)) state.status = "active";
        }
        render();
    };
    manageTablesButton.addEventListener("click", () => { if (canManageTables()) window.location.href = "administration.html?tab=tables"; });
    window.addEventListener("restaurant:auth-changed", updateTableManagement);
    window.addEventListener("restaurant:page-access-changed", updateTableManagement);
    auth.ready.then(updateTableManagement);
    updateTableManagement();
    render();
    loadTables();
    let realtimeTimer = null;
    const scheduleTableRefresh = () => {
        if (realtimeTimer) return;
        realtimeTimer = window.setTimeout(() => {
            realtimeTimer = null;
            if (!tableDialog.open && !tableLifecycleDialog.open) loadTables();
        }, 150);
    };
    [
        "TableStatusChanged",
        "OrderCreated",
        "OrderPaid",
        "OrderTableChanged",
        "ReservationCreated",
        "ReservationConfirmed",
        "ReservationSeated",
        "ReservationCancelled",
        "ReservationNoShow"
    ].forEach((eventName) => window.restaurantRealtime?.on(eventName, scheduleTableRefresh));
    window.addEventListener("restaurant:realtime-connected", () => {
        if (!tableDialog.open && !tableLifecycleDialog.open) loadTables();
    });
})();
