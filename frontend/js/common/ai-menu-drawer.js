(function () {
    let chat;
    const changedFields = new Set();
    const esc = (value) => String(value ?? "").replace(/[&<>"']/g, (c) => ({
        "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;"
    })[c]);
    const money = (value) => `${Number(value || 0).toLocaleString("vi-VN", { maximumFractionDigits: 0 })}đ`;

    const ALLERGEN_OPTIONS = [
        { key: "cay", label: "Không cay" },
        { key: "hai san", label: "Kiêng hải sản" },
        { key: "dau phong", label: "Kiêng đậu phộng" },
        { key: "hanh", label: "Không hành" },
        { key: "sua", label: "Kiêng sữa/phô mai" },
        { key: "bo", label: "Kiêng thịt bò" }
    ];

    const state = {
        busy: false,
        partySize: 2,
        budget: "",
        excluded: new Set(),
        turns: [],
        lastCombo: null,
        toast: null
    };

    function applyConversation(details) {
        const messages = details?.messages || [];
        state.turns = messages.filter((message) => message.status === "Completed" || message.status === "Failed")
            .map((message) => ({ id: message.id, role: message.messageRole,
                payload: message.responsePayloadJson ? JSON.parse(message.responsePayloadJson) : null,
                content: message.status === "Failed" && !message.content
                    ? "Lượt trả lời chưa hoàn tất. Bạn có thể gửi lại câu hỏi." : message.content }));
        const latest = [...messages].reverse().find((message) => message.messageRole === "assistant" && message.responsePayloadJson);
        state.lastCombo = latest ? JSON.parse(latest.responsePayloadJson) : null;
        const context = details?.contextStateJson ? JSON.parse(details.contextStateJson) : {};
        state.partySize = context.partySize || 2;
        state.budget = context.budget ?? "";
        state.excluded = new Set(context.excludedAllergens || []);
        changedFields.clear();
        const dialog = document.getElementById("aiMenuDrawer");
        if (dialog) {
            dialog.querySelector("#aiPartySizeInput").value = state.partySize;
            dialog.querySelector("#aiBudgetInput").value = state.budget;
        }
        renderAllergenChips(); renderCombo(); renderHistory();
    }

    function getCartAdapter() {
        if (window.restaurantOrderCart) return { mode: "pos", adapter: window.restaurantOrderCart };
        if (window.restaurantQrCart) return { mode: "qr", adapter: window.restaurantQrCart };
        return { mode: "public", adapter: null };
    }

    function formatAdviceHtml(text) {
        return esc(text || "").replace(/\*\*(.+?)\*\*/g, "<strong>$1</strong>");
    }

    function ensureDrawerDom() {
        let dialog = document.getElementById("aiMenuDrawer");
        if (dialog) return dialog;

        dialog = document.createElement("dialog");
        dialog.id = "aiMenuDrawer";
        dialog.className = "form-dialog ai-menu-drawer";
        dialog.setAttribute("aria-labelledby", "aiDrawerTitle");
        dialog.innerHTML = `
            <div class="ai-drawer-shell">
                <div class="ai-drawer-header">
                    <div>
                        <p class="eyebrow">Trợ lý thực đơn Sahara</p>
                        <h2 id="aiDrawerTitle">Gợi ý món phù hợp</h2>
                        <small style="color:var(--muted,#74695f);">Đối chiếu món và công thức hiện có; hãy báo nhân viên nếu có dị ứng</small>
                    </div>
                    <button class="dialog-close-button" type="button" id="aiDrawerCloseBtn" aria-label="Đóng">×</button>
                </div>
                <div class="ai-drawer-body">
                    <div id="aiMenuConversationPicker"></div>
                    <div class="ai-filter-box">
                        <div class="ai-filter-row">
                            <label class="ai-config-field">
                                <span>Số người dùng bữa (tham khảo)</span>
                                <input id="aiPartySizeInput" type="number" min="1" max="30" step="1" value="2">
                            </label>
                            <label class="ai-config-field">
                                <span>Ngân sách tham khảo (VNĐ)</span>
                                <input id="aiBudgetInput" type="number" min="0" step="50000" placeholder="VD: 500000 (Tùy chọn)">
                            </label>
                        </div>
                        <div>
                            <span style="display:block;font-size:0.82rem;font-weight:600;color:var(--muted,#74695f);margin-bottom:6px;">Kiêng / Dị ứng (chọn nhanh, không bắt buộc)</span>
                            <div class="ai-chip-bar" id="aiAllergenChips" style="margin-bottom:0;"></div>
                        </div>
                    </div>

                    <div class="ai-chip-bar" id="aiQuickMenuPrompts" style="margin-bottom:0;">
                        <button type="button" class="ai-chip ai-chip--small" data-ai-quick="Gợi ý món phù hợp đang phục vụ">Món đang phục vụ</button>
                        <button type="button" class="ai-chip ai-chip--small" data-ai-quick="Gợi ý thực đơn gia đình dễ ăn từ các món đang phục vụ">Món cho gia đình</button>
                        <button type="button" class="ai-chip ai-chip--small" data-ai-quick="Gợi ý món rau, salad hoặc món hấp nếu có, kèm đồ uống">Thanh đạm &amp; Đồ uống</button>
                    </div>

                    <form id="aiMenuConsultForm" class="ai-compose-form">
                        <input id="aiMenuPromptInput" type="text" maxlength="500" placeholder="VD: 3 người, không ăn được thịt bò, thích món gà...">
                        <button class="primary-action" type="submit" id="aiMenuSubmitBtn">Tư vấn ngay</button>
                    </form>

                    <div id="aiDrawerToast" class="ai-toast" role="status" hidden></div>
                    <div id="aiMenuComboContainer"></div>
                    <div id="aiMenuChatHistory" class="ai-chat-stream" style="max-height:260px;"></div>
                </div>
            </div>`;
        document.body.appendChild(dialog);

        dialog.querySelector("#aiDrawerCloseBtn").addEventListener("click", () => dialog.close());
        dialog.addEventListener("click", (e) => {
            if (e.target === dialog) dialog.close();
        });

        dialog.querySelector("#aiPartySizeInput").addEventListener("change", (e) => {
            state.partySize = Math.max(1, Math.min(30, Number(e.target.value) || 2));
            e.target.value = state.partySize;
            changedFields.add("partySize");
        });

        dialog.querySelector("#aiBudgetInput").addEventListener("input", (e) => {
            state.budget = e.target.value.trim();
            changedFields.add("budget");
        });

        dialog.querySelector("#aiAllergenChips").addEventListener("click", (e) => {
            const btn = e.target.closest("[data-allergen]");
            if (!btn || state.busy) return;
            const key = btn.dataset.allergen;
            if (state.excluded.has(key)) state.excluded.delete(key);
            else state.excluded.add(key);
            changedFields.add("excludedAllergens");
            renderAllergenChips();
        });

        dialog.querySelector("#aiQuickMenuPrompts").addEventListener("click", (e) => {
            const btn = e.target.closest("[data-ai-quick]");
            if (!btn || state.busy) return;
            submitConsult(btn.dataset.aiQuick);
        });

        dialog.querySelector("#aiMenuConsultForm").addEventListener("submit", (e) => {
            e.preventDefault();
            const input = dialog.querySelector("#aiMenuPromptInput");
            const text = input.value.trim();
            input.value = "";
            submitConsult(text);
        });

        dialog.querySelector("#aiMenuComboContainer").addEventListener("click", (e) => {
            const button = e.target.closest("[data-ai-choose-size]");
            if (!button || state.busy) return;
            const items = state.lastCombo?.resultFormat === "recommendations"
                ? state.lastCombo.recommendations : state.lastCombo?.suggestedItems;
            const item = items?.find((entry) => entry.sizeId === Number(button.dataset.aiChooseSize));
            if (item) chooseDish(item);

        });

        chat = window.restaurantAiConversations.mount(dialog.querySelector("#aiMenuConversationPicker"), "MenuConsult", {
            onLoad: applyConversation, onError: (error) => showToast(error.message, true), isBusy: () => state.busy
        });
        return dialog;
    }

    function showToast(text, isError = false) {
        const el = document.getElementById("aiDrawerToast");
        if (!el) return;
        el.hidden = !text;
        el.textContent = text || "";
        el.classList.toggle("is-error", Boolean(isError));
    }

    async function chooseDish(item) {
        const { adapter } = getCartAdapter();
        if (!adapter?.canAdd()) {
            showToast("Hãy chọn bàn sẵn sàng hoặc xác nhận mã QR bàn trước khi chọn món.", true);
            return;
        }
        try {
            // Mở form hiện có; chỉ người dùng xác nhận size và số lượng mới thêm vào giỏ.
            if (await adapter.chooseSuggestedDish(item.foodId, item.sizeId)) {
                document.getElementById("aiMenuDrawer").close();
            } else showToast("Món vừa chọn hiện không còn phục vụ. Vui lòng chọn món khác.", true);
        } catch (error) { showToast(error.message || "Không thể mở lựa chọn món.", true); }
    }

    function recommendationHtml(result, interactive = true) {
        const disclaimer = "Gợi ý mang tính tham khảo, chưa giữ món. Khả năng phục vụ và giá được xác nhận khi đặt món.";
        const answer = String(result.answer || "").replace(disclaimer, "").trim();
        const { mode, adapter } = getCartAdapter();
        return `<section class="ai-combo-card" aria-label="Món gợi ý">
            <div class="ai-combo-header"><h3>Món gợi ý</h3></div>
            <p>${formatAdviceHtml(answer)}</p>
            <div>${(result.recommendations || []).map(item => `<div class="ai-combo-item">
                <div class="ai-combo-item-info"><strong>${esc(item.foodName)} (${esc(item.sizeName)})</strong>
                <small>${money(item.unitPrice)}/phần · ${esc(item.categoryName)}</small>
                <p>${esc(item.reason)}</p></div>
                ${interactive && mode !== "public" ? `<button type="button" class="secondary-action" data-ai-choose-size="${item.sizeId}" ${adapter?.canAdd() ? "" : "disabled"}>Chọn món</button>` : ""}
            </div>`).join("")}</div>
            <p class="ai-menu-disclaimer">${esc(disclaimer)}</p>
        </section>`;
    }

    function renderAllergenChips() {
        const wrap = document.getElementById("aiAllergenChips");
        if (!wrap) return;
        wrap.innerHTML = ALLERGEN_OPTIONS.map((opt) => {
            const active = state.excluded.has(opt.key);
            return `<button type="button" class="ai-chip ai-chip--small${active ? " is-active" : ""}" data-allergen="${esc(opt.key)}" aria-pressed="${active}">${esc(opt.label)}</button>`;
        }).join("");
    }

    function renderCombo() {
        const box = document.getElementById("aiMenuComboContainer");
        if (!box) return;
        const combo = state.lastCombo;
        if (combo?.resultFormat === "recommendations") {
            box.innerHTML = recommendationHtml(combo);
            return;
        }
        if (!combo || !Array.isArray(combo.suggestedItems) || !combo.suggestedItems.length) {
            box.innerHTML = combo?.answer ? `<p class="ai-turn">${formatAdviceHtml(combo.answer)}</p>` : "";
            return;
        }

        const { mode, adapter } = getCartAdapter();
        const canAdd = Boolean(adapter && adapter.canAdd());

        const promoHtml = combo.matchedPromotion
            ? `<div class="ai-promo-callout">Ưu đãi đủ điều kiện: <strong>${esc(combo.matchedPromotion.name)}</strong> — tiết kiệm dự kiến <strong>${money(combo.matchedPromotion.estimatedDiscount)}</strong></div>`
            : "";

        let actionFooter = "";
        if (mode === "public") {
            const loggedInCustomer = window.restaurantAuth?.hasRole?.("Customer");
            const reserveHref = loggedInCustomer ? "reservations.html" : "register.html";
            actionFooter = `
                <div class="ai-config-actions" style="justify-content:space-between;">
                    <a class="primary-action" href="${reserveHref}">Đặt bàn trước</a>
                    <a class="secondary-action" href="qr-order.html">Đã ngồi tại bàn? Quét QR</a>
                </div>`;
        }

        box.innerHTML = `
            <section class="ai-combo-card" aria-label="Combo lịch sử">
                <div class="ai-combo-header">
                    <h3>Combo lịch sử (${combo.resolvedPartySize || state.partySize} khách)</h3>
                    <span class="ai-status-pill ${combo.aiMode === "qwen" ? "is-online" : "is-fallback"}">
                        ${combo.aiMode === "qwen" ? "AI Qwen tư vấn" : "Gợi ý thực đơn chuẩn"}
                    </span>
                </div>
                <p style="margin:0;line-height:1.5;font-size:0.93rem;">${formatAdviceHtml(combo.answer)}</p>
                <div>
                    ${combo.suggestedItems.map((item) => `
                        <div class="ai-combo-item">
                            <div class="ai-combo-item-info">
                                <strong>${esc(item.foodName)} (${esc(item.sizeName)}) × ${item.quantity}</strong>
                                <small>${esc(item.categoryName)} · ${money(item.unitPrice)}/phần${item.reason ? ` — ${esc(item.reason)}` : ""}</small>
                            </div>
                            <div class="ai-combo-item-right">
                                <strong>${money(item.lineTotal)}</strong>
                                ${mode !== "public" ? `<button type="button" class="secondary-action" data-ai-choose-size="${item.sizeId}" ${canAdd ? "" : "disabled"} style="min-height:38px;padding:4px 10px;">Chọn món</button>` : ""}
                            </div>
                        </div>`).join("")}
                </div>
                ${promoHtml}
                <div class="ai-combo-totals">
                    <span>Tạm tính sau ưu đãi dự kiến:</span>
                    <strong>${money(combo.estimatedPayable)}</strong>
                </div>
                ${actionFooter}
            </section>`;
    }

    function renderHistory() {
        const list = document.getElementById("aiMenuChatHistory");
        if (!list) return;
        if (!state.turns.length) {
            list.innerHTML = "";
            return;
        }
        const latestAssistant = [...state.turns].reverse().find(t => t.role === "assistant" && t.payload);
        list.innerHTML = state.turns.filter(t => t !== latestAssistant).map((t) =>
            t.role === "user"
                ? `<div class="ai-turn ai-turn--user"><strong>Yêu cầu:</strong> ${esc(t.content)}</div>`
                : `<div class="ai-turn ai-turn--assistant">${t.payload?.resultFormat === "recommendations" ? recommendationHtml(t.payload, false) : formatAdviceHtml(t.content)}</div>`
        ).join("");
    }

    function setBusy(busy) {
        state.busy = busy;
        const btn = document.getElementById("aiMenuSubmitBtn");
        if (btn) {
            btn.disabled = busy;
            btn.textContent = busy ? "Đang tìm món…" : "Tư vấn ngay";
        }
        document.querySelectorAll("[data-ai-quick], [data-allergen], #aiPartySizeInput, #aiBudgetInput, #aiMenuPromptInput, #aiMenuConversationPicker button, #aiMenuConversationPicker select").forEach((el) => {
            el.disabled = busy;
        });
    }

    function renderWaiting() {
        const box = document.getElementById("aiMenuComboContainer");
        if (!box) return;
        box.innerHTML = `<section class="ai-combo-card" aria-label="Đang tìm món phù hợp" aria-busy="true">
            <p class="ai-menu-waiting" role="status">Đang tìm món phù hợp<span class="ai-menu-waiting-dots" aria-hidden="true">…</span></p>
        </section>`;
    }

    async function submitConsult(promptText) {
        if (state.busy) return;
        const patch = {};
        if (changedFields.has("partySize")) patch.partySize = state.partySize;
        if (changedFields.has("budget")) patch.budget = Number(state.budget) > 0 ? Number(state.budget) : null;
        if (changedFields.has("excludedAllergens")) patch.excludedAllergens = [...state.excluded];
        const identity = window.restaurantAuth.getToken();
        showToast(""); setBusy(true); renderWaiting();
        let finalPayload = null;
        try {
            const conversationId = await chat.ensure();
            if (identity !== window.restaurantAuth.getToken()) return;
            renderWaiting();
            await window.restaurantApi.streamPost("/ai/menu/consult/stream", {
                conversationId, clientRequestId: window.crypto.randomUUID(), prompt: promptText || "", ...patch
            }, (eventName, data) => {
                if (identity !== window.restaurantAuth.getToken() || conversationId !== chat.id) return;
                if (eventName === "status") renderWaiting();
                if (eventName === "done") finalPayload = data;
            });
            if (!finalPayload) throw new Error("Mất kết nối trước khi nhận kết quả. Hãy tải lại hội thoại để kiểm tra.");
            if (identity !== window.restaurantAuth.getToken()) return;
            await chat.reload();
        } catch (error) {
            if (identity !== window.restaurantAuth.getToken()) return;
            try { await chat.reload(); } catch (_) { renderCombo(); }
            showToast(error.message || "Không thể hoàn tất lượt tư vấn.", true);
        } finally { setBusy(false); renderCombo(); }
    }

    async function openDrawer() {
        const dialog = ensureDrawerDom();
        if (state.busy) {
            if (!dialog.open) dialog.showModal();
            renderWaiting();
            return;
        }
        dialog.querySelector("#aiPartySizeInput").value = state.partySize;
        dialog.querySelector("#aiBudgetInput").value = state.budget;
        showToast("");
        renderAllergenChips();
        renderCombo();
        renderHistory();
        if (!dialog.open) dialog.showModal();
        setBusy(true);
        try { await chat.refresh(); } catch (error) { showToast(error.message, true); }
        finally { setBusy(false); }
    }

    document.addEventListener("click", (e) => {
        const trigger = e.target.closest("[data-open-ai-menu]");
        if (trigger) {
            e.preventDefault();
            openDrawer();
        }
    });

    window.restaurantAiMenu = { open: openDrawer };
})();
