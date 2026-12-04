(function() {
        const $ = (selector) => document.querySelector(selector);
        const esc = (value) => String(value ? ? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
        const money = (value) => typeof value === "number" && Number.isFinite(value) ? `${value.toLocaleString("vi-VN")}đ` : "—";
        const api = window.restaurantApi;
        const auth = window.restaurantAuth;
        const guestHeaderActions = $("#publicHeaderActions").innerHTML;

        const state = {
            menuPage: 1,
            menuTotal: 0,
            menuLoading: false,
            menuVersion: 0,
            menuError: false,
            promoPage: 1,
            promoTotal: 0,
            promoLoading: false,
            promoVersion: 0,
            tablePage: 1,
            tableTotal: 0,
            tableAvailableTotal: 0,
            tableLoading: false,
            tableVersion: 0,
            tableError: false,
            categories: [],
            foods: [],
            promotions: [],
            areas: [],
            tables: [],
            selectedCategory: "all",
            selectedArea: "all",
            search: ""
        };

        function normalizeSearch(value) {
            return String(value ? ? "").toLocaleLowerCase("vi-VN").normalize("NFD")
                .replace(/[\u0300-\u036f]/g, "").replace(/đ/g, "d")
                .replace(/[^a-z0-9]+/g, " ").trim();
        }


        function safeImageUrl(rawUrl) {
            if (!rawUrl) return "";
            try {
                const url = new URL(rawUrl, window.location.href);
                return ["http:", "https:"].includes(url.protocol) ? url.href : "";
            } catch (_) {
                return "";
            }
        }

        function renderHeaderActions() {
            const user = auth ? .getUser();
            if (!user || user.roles ? .every((role) => role === "Customer")) {
                $("#publicHeaderActions").innerHTML = guestHeaderActions;
                return;
            }
            const homeUrl = auth.getHomeUrl();
            const canReserve = auth.canAccessPage(new URL("reservations.html", window.location.href).href);
            $("#publicHeaderActions").innerHTML = `
            <a class="secondary-action" href="${esc(homeUrl)}">Vào hệ thống (${esc(user.fullName || user.userName)})</a>
            ${canReserve ? '<a class="primary-action" href="reservations.html">Đặt bàn</a>' : ""}`;
        }

        function renderPromotions() {
            const section = $("#promoSection");
            if (!state.promoTotal && !state.promotions.length) {
                section.hidden = true;
                return;
            }
            section.hidden = false;
            const last = Math.max(1, Math.ceil(state.promoTotal / 10));
            if ($("#promoPage")) $("#promoPage").textContent = `Trang ${state.promoPage} / ${last} · ${state.promoTotal} khuyến mãi`;
            if ($("#promoPrev")) $("#promoPrev").disabled = state.promoLoading || state.promoPage <= 1;
            if ($("#promoNext")) $("#promoNext").disabled = state.promoLoading || state.promoPage * 10 >= state.promoTotal;
            $("#promoBanner").innerHTML = state.promotions.map((p) => {
                const discountText = p.discountType === "Percent" ?
                    `Giảm ${p.discountValue}%` :
                    `Giảm ${money(p.discountValue)}`;
                const minText = p.minimumOrderAmount > 0 ? ` · Đơn tối thiểu ${money(p.minimumOrderAmount)}` : "";
                return `<article class="v2-promo-card">
                <strong>${esc(p.name)} — ${esc(discountText)}</strong>
                <p>${esc(p.description || "Áp dụng tại nhà hàng")}</p>
                <div class="v2-promo-meta">${esc(discountText)}${esc(minText)}</div>
            </article>`;
            }).join("");
        }

        function renderCategories() {
            const select = $("#menuCategory");
            const shown = state.categories.filter((cat) => cat.count > 0 || cat.id === state.selectedCategory);
            select.innerHTML = '<option value="all">Tất cả danh mục</option>' + shown.map((cat) =>
                `<option value="${esc(cat.id)}">${esc(cat.name)}</option>`
            ).join("");
            select.value = state.selectedCategory;
        }

        function renderMenu() {
            const visible = state.foods;
            $("#menuCount").textContent = `${state.menuTotal} món`;
            if (!visible.length) {
                $("#menuGrid").innerHTML = '<div class="empty-state"><strong>Không tìm thấy món phù hợp</strong><span>Thử từ khóa khác hoặc chọn Tất cả danh mục.</span></div>';
                return;
            }
            $("#menuGrid").innerHTML = visible.map((food) => {
                        const initials = (food.foodName || "M").trim().split(/\s+/).slice(0, 2).map((w) => w[0]).join("").toLocaleUpperCase("vi-VN");
                        const imgUrl = safeImageUrl(food.foodImageUrl);
                        const sizesHtml = (food.sizes || []).map((s) => `<span class="v2-chip">${esc(s.sizeName)}: <strong>${money(s.sizePrice)}</strong></span>`).join("");
                        const toppingsHtml = (food.toppings || []).length ?
                            `<div class="v2-chip-list">${food.toppings.map((t) => {
                    const stockText = t.stockQuantity === 0 ? " · Hết hàng" : t.stockQuantity != null ? ` · Còn ${t.stockQuantity}` : "";
                    return `<span class="v2-chip">+ ${esc(t.toppingName)} (${money(t.toppingPrice)})${esc(stockText)}</span>`;
                }).join("")}</div>`
                : "";
            return `<article class="v2-food-card">
                <div class="v2-food-head">
                    <div class="v2-food-thumb" aria-hidden="true">
                        <span>${esc(initials)}</span>
                        ${imgUrl ? `<img src="${esc(imgUrl)}" alt="" loading="lazy" data-public-food-img>` : ""}
                    </div>
                    <div>
                        <h3 class="v2-food-title">${esc(food.foodName)}</h3>
                        ${food.foodDescription ? `<p class="v2-food-desc">${esc(food.foodDescription)}</p>` : ""}
                    </div>
                </div>
                <div class="v2-chip-list">${sizesHtml}</div>
                ${toppingsHtml}
            </article>`;
        }).join("");

        $("#menuGrid").querySelectorAll("[data-public-food-img]").forEach((img) => {
            img.addEventListener("error", () => { img.hidden = true; });
        });
    }

    function renderAreas() {
        const select = $("#areaFilter");
        const options = ['<option value="all">Tất cả khu vực</option>']
            .concat(state.areas.map((a) => `<option value="${esc(a.tableAreaId ?? a.areaId)}">${esc(a.name || a.areaName)}</option>`));
        select.innerHTML = options.join("");
        select.value = state.selectedArea;
    }

    function renderTables() {
        const statusMap = {
            Available: { label: "Còn trống", cls: "is-available" },
            Occupied: { label: "Đang phục vụ", cls: "is-occupied" },
            Reserved: { label: "Đã đặt", cls: "is-pending" },
            Maintenance: { label: "Bảo trì", cls: "is-maintenance" }
        };
        const rows = state.tables;
        const last = Math.max(1, Math.ceil(state.tableTotal / 10));
        $("#publicTablePager").hidden = state.tableError || last <= 1;
        $("#publicTablePage").textContent = `Trang ${state.tablePage} / ${last}`;
        $("#publicTablePrev").disabled = state.tableLoading || state.tablePage <= 1;
        $("#publicTableNext").disabled = state.tableLoading || state.tablePage >= last;
        if (state.tableLoading || state.tableError) {
            $("#tableSummaryCount").textContent = state.tableLoading ? "Đang tải…" : "Chưa tải được";
            $("#publicTableList").textContent = state.tableLoading ? "Đang tải danh sách bàn…" : "Chưa tải được danh sách bàn. Vui lòng thử lại.";
            return;
        }
        $("#tableSummaryCount").textContent = `${state.tableAvailableTotal}/${state.tableTotal} bàn trống`;

        if (!rows.length) {
            $("#publicTableList").innerHTML = '<p class="v2-notice">Không có bàn trong khu vực đã chọn.</p>';
            return;
        }
        $("#publicTableList").innerHTML = rows.map((t) => {
            const st = statusMap[t.status] || { label: t.status || "—", cls: "" };
            return `<div class="v2-table-item">
                <div>
                    <strong>Bàn ${esc(t.tableNumber)}</strong>
                    <div class="v2-promo-meta">${esc(t.areaName || "Khu chung")} · ${t.capacity} khách</div>
                </div>
                <span class="v2-badge ${st.cls}">${esc(st.label)}</span>
            </div>`;
        }).join("");
    }

    function renderMenuPager() {
        const last = Math.max(1, Math.ceil(state.menuTotal / 10));
        $("#menuPager").hidden = state.menuError || last <= 1;
        $("#menuPage").textContent = `Trang ${state.menuPage} / ${last}`;
        $("#menuPrev").disabled = state.menuLoading || state.menuPage <= 1;
        $("#menuNext").disabled = state.menuLoading || state.menuPage >= last;
    }
    async function loadMenu(focusResults = false) {
        const version = ++state.menuVersion; state.menuLoading = true; renderMenuPager();
        try {
            const q = new URLSearchParams({page:String(state.menuPage),pageSize:"10",search:state.search});
            if (state.selectedCategory !== "all") q.set("categoryId",state.selectedCategory);
            const data = await api.get(`/menu/paged?${q}`);
            if (version !== state.menuVersion) return;
            if (state.selectedCategory !== "all" && !data.categories.some((cat) => String(cat.categoryId) === state.selectedCategory)) {
                state.selectedCategory = "all";
                state.menuPage = 1;
                return loadMenu(focusResults);
            }
            const last = Math.max(1, Math.ceil(data.total / 10));
            if (state.menuPage > last) { state.menuPage = last; return loadMenu(focusResults); }
            state.categories = data.categories.map(c=>({id:String(c.categoryId),name:c.categoryName,count:c.count}));
            state.menuTotal = data.total;
            state.menuError = false;
            state.foods = data.items.flatMap(c=>c.foods.map(f=>({...f,categoryId:String(c.categoryId)})));
            renderCategories(); renderMenu();
            if (focusResults) {
                $("#menuGrid").scrollIntoView({ block: "start" });
                $("#menuGrid").focus({ preventScroll: true });
            }
        } catch (error) {
            if (version !== state.menuVersion) return;
            state.menuError = true;
            $("#menuCount").textContent = "Chưa tải được thực đơn";
            $("#menuGrid").innerHTML = `<div class="empty-state"><strong>Chưa tải được thực đơn</strong><span>${esc(error.message)}</span></div>`;
        } finally { if (version === state.menuVersion) { state.menuLoading = false; renderMenuPager(); } }
    }
    async function loadPromotions() {
        const version = ++state.promoVersion;
        state.promoLoading = true;
        renderPromotions();
        try {
            const data = await api.get(`/public/promotions/paged?page=${state.promoPage}&pageSize=10`);
            if (version !== state.promoVersion) return;
            const total = Number.isInteger(data?.total) ? data.total : (Array.isArray(data?.items) ? data.items.length : 0);
            const last = Math.max(1, Math.ceil(total / 10));
            if (Array.isArray(data?.items) && !data.items.length && state.promoPage > last) {
                state.promoPage = last;
                state.promoLoading = false;
                return loadPromotions();
            }
            state.promotions = Array.isArray(data?.items) ? data.items : [];
            state.promoTotal = total;
            renderPromotions();
        } finally {
            if (version === state.promoVersion) {
                state.promoLoading = false;
                renderPromotions();
            }
        }
    }
    async function loadTables() {
        const version = ++state.tableVersion;
        state.tableLoading = true;
        renderTables();
        try {
            const q = new URLSearchParams({ page: String(state.tablePage), pageSize: "10" });
            if (state.selectedArea !== "all") q.set("areaId", state.selectedArea);
            const data = await api.get(`/public/tables/paged?${q}`);
            if (version !== state.tableVersion) return;
            const total = Number.isInteger(data?.total) ? data.total : 0;
            const last = Math.max(1, Math.ceil(total / 10));
            if (Array.isArray(data?.items) && !data.items.length && state.tablePage > last) {
                state.tablePage = last;
                state.tableLoading = false;
                return loadTables();
            }
            state.tables = Array.isArray(data?.items) ? data.items : [];
            state.tableTotal = total;
            state.tableAvailableTotal = Number.isInteger(data?.availableTotal) ? data.availableTotal : 0;
            state.tableError = false;
        } catch {
            if (version !== state.tableVersion) return;
            state.tableError = true;
        } finally {
            if (version === state.tableVersion) {
                state.tableLoading = false;
                renderTables();
            }
        }
    }
    async function loadAll() {
        $("#tableSummaryCount").textContent = "—";
        await Promise.allSettled([
            loadMenu(),
            loadPromotions(),
            api.get("/public/table-areas").then(rows => { state.areas = rows; renderAreas(); }),
            loadTables()
        ]);
    }
    let menuSearchTimer;
    for (const [id,delta] of [["#menuPrev",-1],["#menuNext",1]]) $(id).addEventListener("click",()=>{if (!state.menuLoading) {state.menuPage += delta; loadMenu(true);}});
    for (const [id,delta] of [["#promoPrev",-1],["#promoNext",1]]) $(id)?.addEventListener("click",()=>{if (!state.promoLoading) {state.promoPage += delta; loadPromotions();}});
    for (const [id,delta] of [["#publicTablePrev",-1],["#publicTableNext",1]]) $(id)?.addEventListener("click",()=>{if (!state.tableLoading) {state.tablePage += delta; loadTables();}});

    $("#menuCategory").addEventListener("change", (event) => {
        clearTimeout(menuSearchTimer);
        state.selectedCategory = event.target.value;
        state.menuPage = 1; loadMenu();
    });

    $("#menuSearch").addEventListener("input", (event) => {
        state.search = normalizeSearch(event.target.value);
        clearTimeout(menuSearchTimer); menuSearchTimer = setTimeout(()=>{ state.menuPage = 1; loadMenu(); },300);
    });

    $("#areaFilter").addEventListener("change", (event) => {
        state.selectedArea = event.target.value;
        state.tablePage = 1;
        loadTables();
    });

    renderHeaderActions();
    window.addEventListener("restaurant:auth-changed", renderHeaderActions);
    loadAll();
})();