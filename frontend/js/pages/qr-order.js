(function() {
        const params = new URLSearchParams(window.location.search);
        const qrToken = (params.get("qrToken") || "").trim();
        if (!qrToken) {
            window.location.replace(new URL("public-menu.html", window.location.href).href);
            return;
        }

        const $ = (selector) => document.querySelector(selector);
        const esc = (value) => String(value ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
        const money = (value) => typeof value === "number" && Number.isFinite(value) ? `${value.toLocaleString("vi-VN")}đ` : "0đ";
        const api = window.restaurantApi;
        const auth = window.restaurantAuth;

        const orderStatusLabels = {
            Pending: { text: "Chờ bếp nhận", cls: "is-pending" },
            SentToKitchen: { text: "Đã gửi bếp", cls: "is-pending" },
            Accepted: { text: "Đã nhận", cls: "is-confirmed" },
            Preparing: { text: "Đang chế biến", cls: "is-occupied" },
            Ready: { text: "Sẵn sàng phục vụ", cls: "is-available" },
            Completed: { text: "Hoàn tất", cls: "is-available" },
            Paid: { text: "Đã thanh toán", cls: "is-paid" },
            Cancelled: { text: "Đã hủy", cls: "is-cancelled" }
        };

        const state = {
            qrToken,
            tableId: Number(params.get("tableId")) || 0,
            table: null,
            menuPage: 1,
            menuTotal: 0,
            availableTotal: 0,
            menuLoading: false,
            menuVersion: 0,
            menuError: false,
            categories: [],
            foods: [],
            selectedCategory: "all",
            search: "",
            cart: [],
            myOrders: [],
            openOrders: [],
            ordersPage: 1,
            ordersTotal: 0,
            ordersLoading: false,
            ordersError: false,
            ordersVersion: 0,
            activeDish: null,
            busy: false
        };

        const menuFoods = new Map();

        function showNotice(text, type = "") {
            const el = $("#qrNotice");
            if (!text) {
                el.hidden = true;
                el.textContent = "";
                return;
            }
            el.textContent = text;
            el.className = `v2-notice${type ? ` is-${type}` : ""}`;
        el.hidden = false;
    }

    function normalizeSearch(value) {
        return String(value ?? "").toLocaleLowerCase("vi-VN").normalize("NFD")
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

    function renderTableContext() {
        const selected = state.table;
        $("#qrTableTitle").textContent = selected ? `Bàn ${selected.tableNumber} · ${selected.areaName || "Khu chung"}` : "Chưa chọn bàn";
    }

    function renderCategories() {
        const select = $("#qrMenuCategory");
        const shown = state.categories.filter((cat) => cat.count > 0 || cat.id === state.selectedCategory);
        select.innerHTML = '<option value="all">Tất cả danh mục</option>' + shown.map((cat) =>
            `<option value="${esc(cat.id)}">${esc(cat.name)}</option>`
        ).join("");
        select.value = state.selectedCategory;
    }

    function renderMenu() {
        const visible = state.foods;
        $("#qrFoodCount").textContent = `${state.menuTotal} món`;
        if (!visible.length) {
            $("#qrFoodGrid").innerHTML = '<div class="empty-state"><strong>Không tìm thấy món</strong><span>Thử từ khóa khác hoặc chọn Tất cả.</span></div>';
            return;
        }
        $("#qrFoodGrid").innerHTML = visible.map((food) => {
            const defSize = (food.sizes || []).find((s) => s.isDefault) || food.sizes[0];
            const initials = (food.foodName || "M").trim().split(/\s+/).slice(0, 2).map((w) => w[0]).join("").toLocaleUpperCase("vi-VN");
            const imgUrl = safeImageUrl(food.foodImageUrl);
            return `<article class="v2-food-card">
                <div class="v2-food-head">
                    <div class="v2-food-thumb" aria-hidden="true">
                        <span>${esc(initials)}</span>
                        ${imgUrl ? `<img src="${esc(imgUrl)}" alt="" loading="lazy" data-qr-food-img>` : ""}
                    </div>
                    <div>
                        <h3 class="v2-food-title">${esc(food.foodName)}</h3>
                        <p class="v2-food-desc">${money(defSize?.sizePrice)} · ${esc(defSize?.sizeName || "")}</p>
                    </div>
                </div>
                <button class="primary-action" type="button" data-add-food="${food.foodId}" ${state.busy ? "disabled" : ""}>Chọn món</button>
            </article>`;
        }).join("");
        $("#qrFoodGrid").querySelectorAll("[data-qr-food-img]").forEach((img) => {
            img.addEventListener("error", () => { img.hidden = true; });
        });
    }

    function renderCart() {
        const totalQty = state.cart.reduce((sum, item) => sum + item.quantity, 0);
        const totalPrice = state.cart.reduce((sum, item) => sum + item.unitPrice * item.quantity, 0);
        $("#qrCartCount").textContent = `${totalQty} phần`;
        $("#qrCartTotal").textContent = money(totalPrice);
        $("#qrSendOrderBtn").disabled = state.busy || state.ordersLoading || state.ordersError || !state.cart.length || !state.qrToken;
        $("#qrClearCartBtn").disabled = state.busy || !state.cart.length;

        const openOrder = findOpenOrder();
        $("#qrSendOrderBtn").textContent = state.busy ? "Đang gửi…" : openOrder ? `Gọi thêm vào đơn #${openOrder.orderId}` : "Gửi gọi món";

        if (!state.cart.length) {
            $("#qrCartList").innerHTML = '<p class="v2-notice">Giỏ món đang trống. Chọn món từ thực đơn.</p>';
            return;
        }
        $("#qrCartList").innerHTML = state.cart.map((item, idx) => `
            <div class="v2-cart-row">
                <div>
                    <strong>${esc(item.foodName)} (${esc(item.sizeName)})</strong>
                    ${item.toppingNames.length ? `<div class="v2-promo-meta">+ ${esc(item.toppingNames.join(", "))}</div>` : ""}
                    ${item.note ? `<div class="v2-promo-meta">Ghi chú: ${esc(item.note)}</div>` : ""}
                    <div class="v2-promo-meta">${money(item.unitPrice * item.quantity)}</div>
                </div>
                <div class="v2-qty-group">
                    <button class="v2-qty-btn" type="button" data-cart-idx="${idx}" data-delta="-1" aria-label="Giảm">−</button>
                    <strong>${item.quantity}</strong>
                    <button class="v2-qty-btn" type="button" data-cart-idx="${idx}" data-delta="1" aria-label="Tăng">+</button>
                </div>
            </div>`).join("");
    }

    function findOpenOrder() {
        return state.openOrders.find((o) =>
            !["Paid", "Cancelled"].includes(o.status) && (!state.tableId || o.tableId === state.tableId)
        ) || null;
    }

    function renderMyOrders() {
        const list = state.myOrders;
        $("#myOrdersCount").textContent = `${state.ordersTotal} đơn`;
        $("#myOrdersPage").textContent = `Trang ${state.ordersPage} / ${Math.max(1, Math.ceil(state.ordersTotal / 10))}`;
        $("#myOrdersPrev").disabled = state.ordersLoading || state.ordersPage <= 1;
        $("#myOrdersNext").disabled = state.ordersLoading || state.ordersPage * 10 >= state.ordersTotal;
        if (!list.length) {
            $("#myOrdersList").innerHTML = '<p class="v2-notice">Bạn chưa có đơn hàng nào.</p>';
            return;
        }
        $("#myOrdersList").innerHTML = list.map((o) => {
            const st = orderStatusLabels[o.status] || { text: o.status, cls: "" };
            return `<article class="v2-res-card">
                <div class="v2-res-head">
                    <strong>Đơn #${o.orderId} · Bàn ${esc(o.tableNumber || o.tableId)}</strong>
                    <span class="v2-badge ${st.cls}">${esc(st.text)}</span>
                </div>
                <div class="v2-res-meta">
                    <span>Tổng tiền: <strong>${money(o.totalAmount)}</strong></span>
                    ${o.items ? `<span>${o.items.length} dòng món</span>` : ""}
                </div>
            </article>`;
        }).join("");
    }

    async function loadMyOrders() {
        if (!auth.hasRole("Customer")) {
            state.myOrders = []; state.openOrders = []; state.ordersTotal = 0;
            renderMyOrders();
            return;
        }
        const version = ++state.ordersVersion;
        state.ordersLoading = true; state.ordersError = false; renderMyOrders(); renderCart();
        try {
            const [data, active] = await Promise.all([
                api.get(`/orders/my?page=${state.ordersPage}&pageSize=10`),
                state.tableId ? api.get(`/orders/my?status=open&tableId=${state.tableId}&page=1&pageSize=2`) : Promise.resolve({items:[],total:0})
            ]);
            if (version !== state.ordersVersion) return;
            if (!Array.isArray(data.items) || !Array.isArray(active.items) || !Number.isInteger(data.total) || !Number.isInteger(active.total)) throw new Error("Không đọc được danh sách đơn.");
            if (active.total > 1) throw new Error("Bàn có nhiều đơn đang mở. Vui lòng liên hệ nhân viên trước khi gọi thêm.");
            if (!data.items.length && state.ordersPage > 1) { state.ordersPage = Math.max(1, Math.ceil(data.total / 10)); return loadMyOrders(); }
            state.myOrders = data.items; state.ordersTotal = data.total; state.openOrders = active.items;
            for (const order of state.openOrders) window.restaurantRealtime?.joinOrder(order.orderId);
        } catch (error) {
            if (version !== state.ordersVersion) return;
            state.ordersError = true; state.openOrders = [];
            showNotice(error.message || "Không tải được đơn hiện tại. Hãy làm mới trước khi gửi gọi món.", "error");
        } finally { if (version === state.ordersVersion) { state.ordersLoading = false; renderMyOrders(); renderCart(); } }
    }
    for (const [id, delta] of [["#myOrdersPrev", -1], ["#myOrdersNext", 1]]) $(id).addEventListener("click", () => {
        if (!state.ordersLoading) { state.ordersPage += delta; loadMyOrders(); }
    });

    async function verifyQrToken(token, expectedTableId = 0) {
        const cleaned = String(token ?? "").trim();
        if (!cleaned) {
            state.qrToken = "";
            return false;
        }
        try {
            const table = await api.get(`/public/tables/resolve-qr?qrToken=${encodeURIComponent(cleaned)}`);
            if (expectedTableId && table.tableId !== expectedTableId) {
                state.qrToken = "";
                showNotice(`Mã QR này không khớp với bàn đã chọn (đây là mã của Bàn ${table.tableNumber}).`, "error");
                return false;
            }
            state.qrToken = cleaned;
            state.tableId = table.tableId;
            state.table = table;
            return true;
        } catch (error) {
            state.qrToken = "";
            showNotice(error.message || "Mã QR bàn không hợp lệ hoặc bàn đang tạm ngừng phục vụ.", "error");
            return false;
        }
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
            state.availableTotal=data.categories.reduce((sum,c)=>sum+c.count,0); state.menuTotal=data.total;
            state.menuError = false;
            state.foods=data.items.flatMap(c=>c.foods.map(f=>({...f,categoryId:String(c.categoryId)})));
            for (const [id] of menuFoods) if (!state.cart.some(item=>item.foodId===id)) menuFoods.delete(id);
            state.foods.forEach(food=>menuFoods.set(food.foodId,food));
            renderCategories(); renderMenu();
            if (focusResults) {
                $("#qrFoodGrid").scrollIntoView({ block: "start" });
                $("#qrFoodGrid").focus({ preventScroll: true });
            }
        } catch (error) {
            if (version !== state.menuVersion) return;
            state.menuError = true;
            $("#qrFoodCount").textContent = "Chưa tải được thực đơn";
            $("#qrFoodGrid").innerHTML = `<div class="empty-state"><strong>Chưa tải được thực đơn</strong><span>${esc(error.message)}</span></div>`;
        }
        finally { if (version === state.menuVersion) { state.menuLoading = false; renderMenuPager(); } }
    }
    let menuSearchTimer;
    for (const [id,delta] of [["#menuPrev",-1],["#menuNext",1]]) $(id).addEventListener("click",()=>{if (!state.menuLoading) {state.menuPage+=delta;loadMenu(true);}});

    async function loadInitialData() {
        try {
            if (!await verifyQrToken(state.qrToken, state.tableId)) return;
            renderTableContext();
            $("#qrWorkspace").hidden = false;
            await Promise.all([loadMenu(), loadMyOrders()]);
        } catch (error) {
            showNotice(error.message || "Không thể tải phiên gọi món tại bàn.", "error");
        }
    }

    function openDishDialog(foodId) {
        const food = menuFoods.get(foodId);
        if (!food) return;
        state.activeDish = food;
        $("#qrDishForm").reset();
        $("#qrDishTitle").textContent = food.foodName;
        const defSize = food.sizes.find((s) => s.isDefault) || food.sizes[0];
        $("#qrSizeOptions").innerHTML = food.sizes.map((s) => `
            <label class="v2-table-item">
                <span class="qr-dish-option">
                    <input type="radio" name="sizeId" value="${s.sizeId}" ${s.sizeId === defSize.sizeId ? "checked" : ""}>
                    <span>${esc(s.sizeName)}</span>
                </span>
                <strong>${money(s.sizePrice)}</strong>
            </label>`).join("");
        const toppings = food.toppings || [];
        $("#qrToppingWrap").hidden = !toppings.length;
        $("#qrToppingOptions").innerHTML = toppings.map((t) => {
            const outOfStock = t.stockQuantity !== null && t.stockQuantity !== undefined && t.stockQuantity <= 0;
            const disabled = !t.isAvailable || outOfStock;
            const stockLabel = outOfStock ? "Hết hàng" : t.stockQuantity != null ? `Còn ${t.stockQuantity}` : (!t.isAvailable ? "Tạm hết" : "");
            return `
            <label class="v2-table-item"${disabled ? ' style="opacity:0.6"' : ""}>
                <span class="qr-dish-option">
                    <input type="checkbox" name="toppingId" value="${t.toppingId}"${disabled ? " disabled" : ""}>
                    <span>${esc(t.toppingName)}${stockLabel ? ` <small>(${esc(stockLabel)})</small>` : ""}</span>
                </span>
                <strong>+${money(t.toppingPrice)}</strong>
            </label>`;
        }).join("");
        $("#qrDishDialog").showModal();
    }

    $("#qrMenuCategory").addEventListener("change", (event) => {
        clearTimeout(menuSearchTimer);
        state.selectedCategory = event.target.value;
        state.menuPage = 1; loadMenu();
    });

    $("#qrSearchInput").addEventListener("input", (event) => {
        state.search = normalizeSearch(event.target.value);
        clearTimeout(menuSearchTimer); menuSearchTimer = setTimeout(()=>{ state.menuPage=1;loadMenu(); },300);
    });

    $("#qrFoodGrid").addEventListener("click", (event) => {
        const btn = event.target.closest("[data-add-food]");
        if (!btn) return;
        openDishDialog(Number(btn.dataset.addFood));
    });

    $("#closeQrDishBtn").addEventListener("click", () => $("#qrDishDialog").close());

    function getQrCartToppingUsage(toppingId) {
        return state.cart.reduce((sum, item) => {
            const has = item.toppings?.some((t) => t.toppingId === toppingId);
            return sum + (has ? item.quantity : 0);
        }, 0);
    }

    $("#qrDishForm").addEventListener("submit", (event) => {
        event.preventDefault();
        const food = state.activeDish;
        if (!food) return;
        const sizeId = Number(event.target.querySelector('input[name="sizeId"]:checked')?.value);
        const size = food.sizes.find((s) => s.sizeId === sizeId) || food.sizes[0];
        const toppingIds = Array.from(event.target.querySelectorAll('input[name="toppingId"]:checked')).map((el) => Number(el.value));
        const selectedToppings = (food.toppings || []).filter((t) => toppingIds.includes(t.toppingId));
        const quantity = Math.max(1, Number($("#qrDishQty").value) || 1);
        for (const t of selectedToppings) {
            if (!t.isAvailable || (t.stockQuantity !== null && t.stockQuantity !== undefined && t.stockQuantity <= 0)) {
                showNotice(`Topping "${t.toppingName}" hiện đã hết hàng.`, "error");
                return;
            }
            if (t.stockQuantity != null) {
                const used = getQrCartToppingUsage(t.toppingId);
                if (used + quantity > t.stockQuantity) {
                    showNotice(`Topping "${t.toppingName}" chỉ còn ${t.stockQuantity} (trong giỏ đã có ${used}).`, "error");
                    return;
                }
            }
        }
        const note = $("#qrDishNote").value.trim();
        const unitPrice = size.sizePrice + selectedToppings.reduce((sum, t) => sum + t.toppingPrice, 0);

        state.cart.push({
            foodId: food.foodId,
            foodName: food.foodName,
            sizeId: size.sizeId,
            sizeName: size.sizeName,
            toppings: toppingIds.map((id) => ({ toppingId: id })),
            toppingNames: selectedToppings.map((t) => t.toppingName),
            quantity,
            note,
            unitPrice
        });
        $("#qrDishDialog").close();
        renderCart();
    });

    $("#qrCartList").addEventListener("click", (event) => {
        const btn = event.target.closest("[data-cart-idx]");
        if (!btn) return;
        const idx = Number(btn.dataset.cartIdx);
        const delta = Number(btn.dataset.delta);
        const cartItem = state.cart[idx];
        if (!cartItem) return;
        if (delta > 0 && cartItem.toppings?.length) {
            const food = menuFoods.get(cartItem.foodId);
            for (const entry of cartItem.toppings) {
                const topping = food?.toppings?.find((t) => t.toppingId === entry.toppingId);
                if (topping && topping.stockQuantity != null) {
                    const used = getQrCartToppingUsage(entry.toppingId);
                    if (used + delta > topping.stockQuantity) {
                        showNotice(`Topping "${topping.toppingName}" chỉ còn ${topping.stockQuantity}.`, "error");
                        return;
                    }
                }
            }
        }
        cartItem.quantity += delta;
        if (cartItem.quantity <= 0) state.cart.splice(idx, 1);
        renderCart();
    });

    $("#qrClearCartBtn").addEventListener("click", () => {
        state.cart = [];
        renderCart();
    });

    $("#qrSendOrderBtn").addEventListener("click", async () => {
        if (state.busy || state.ordersLoading || state.ordersError || !state.cart.length || !state.qrToken) return;
        const openOrder = findOpenOrder();
        if (!openOrder && !state.tableId) {
            showNotice("Vui lòng chọn bàn trước khi gửi gọi món.", "error");
            return;
        }
        state.busy = true;
        renderCart();
        const itemsPayload = state.cart.map((item) => ({
            foodId: item.foodId,
            sizeId: item.sizeId,
            quantity: item.quantity,
            note: item.note || null,
            toppings: item.toppings
        }));
        const idempotencyKey = (window.crypto?.randomUUID?.() || `qr-${Date.now()}-${Math.random().toString(16).slice(2)}`);
        try {
            if (openOrder) {
                await api.post(`/orders/${openOrder.orderId}/items`, {
                    items: itemsPayload,
                    tableQrToken: state.qrToken
                }, { headers: { "Idempotency-Key": idempotencyKey } });
                showNotice(`Đã gọi thêm món vào đơn #${openOrder.orderId}!`, "success");
            } else {
                const created = await api.post("/orders", {
                    tableId: state.tableId,
                    tableQrToken: state.qrToken,
                    note: $("#qrOrderNote").value.trim() || null,
                    items: itemsPayload
                }, { headers: { "Idempotency-Key": idempotencyKey } });
                showNotice(`Đã gửi đơn #${created?.orderId || ""} thành công!`, "success");
            }
            state.cart = [];
            $("#qrOrderNote").value = "";
            await loadMyOrders();
        } catch (error) {
            showNotice(error.message || "Không thể gửi gọi món.", "error");
        } finally {
            state.busy = false;
            renderCart();
        }
    });

    $("#refreshMyOrdersBtn").addEventListener("click", () => loadMyOrders());

    window.addEventListener("restaurant:realtime", (event) => {
        const evtName = String(event.detail?.event || "");
        if (/order|kitchen|table/i.test(evtName)) {
            loadMyOrders();
        }
        if (/topping/i.test(evtName)) {
            loadMenu();
        }
    });

    window.addEventListener("restaurant:realtime-connected", () => {
        loadMyOrders();
    });

    window.restaurantQrCart = {
        canAdd: () => Boolean(state.qrToken) && !state.busy && state.availableTotal > 0,
        chooseSuggestedDish: async (foodId, sizeId) => {
            if (!window.restaurantQrCart.canAdd()) return false;
            const data = await api.get(`/menu/paged?foodId=${foodId}&pageSize=1`);
            const food = data.items.flatMap(c=>c.foods).find(entry=>entry.foodId === foodId && entry.sizes.some(size=>size.sizeId === sizeId));
            if (food) menuFoods.set(food.foodId,food);
            if (!food) return false;
            openDishDialog(foodId);
            return true;
        }
    };

    auth.ready.then(() => {
        loadInitialData();
    });
})();