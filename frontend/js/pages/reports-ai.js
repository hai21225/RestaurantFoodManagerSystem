(function () {
    const api = window.restaurantApi;
    const auth = window.restaurantAuth;
    let chat;
    const $ = (id) => document.getElementById(id);

    const esc = (value) => String(value ?? "").replace(/[&<>"']/g, (c) => ({
        "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;"
    })[c]);

    function formatMarkdownLite(raw) {
        const lines = String(raw ?? "").split(/\r?\n/);
        const html = [];
        let inList = false;

        const inline = (str) => esc(str).replace(/\*\*(.+?)\*\*/g, "<strong>$1</strong>");

        for (const rawLine of lines) {
            const line = rawLine.trim();
            if (!line) {
                if (inList) { html.push("</ul>"); inList = false; }
                continue;
            }
            if (line.startsWith("### ") || line.startsWith("## ")) {
                if (inList) { html.push("</ul>"); inList = false; }
                html.push(`<h3>${inline(line.replace(/^#{2,3}\s+/, ""))}</h3>`);
                continue;
            }
            if (line.startsWith("- ") || line.startsWith("* ")) {
                if (!inList) { html.push("<ul>"); inList = true; }
                html.push(`<li>${inline(line.slice(2))}</li>`);
                continue;
            }
            if (inList) { html.push("</ul>"); inList = false; }
            html.push(`<p>${inline(line)}</p>`);
        }
        if (inList) html.push("</ul>");
        return html.join("");
    }

    const state = {
        initialized: false,
        busy: false,
        configLoaded: false,
        turns: [],
        metrics: [],
        tables: [],
        followUps: []
    };

    function applyConversation(details) {
        const messages = details?.messages || [];
        state.turns = messages.map((message) => ({
            ...(message.responsePayloadJson ? JSON.parse(message.responsePayloadJson) : {}),
            role: message.messageRole,
            content: message.status === "Failed" ? "Lượt phân tích không hoàn tất. Hãy gửi lại câu hỏi."
                : message.status === "Processing" ? "Lượt phân tích đang được xử lý. Tải lại hội thoại để kiểm tra." : message.content
        }));
        const latest = [...messages].reverse().find((message) => message.messageRole === "assistant" && message.status === "Completed" && message.responsePayloadJson);
        const payload = latest ? JSON.parse(latest.responsePayloadJson) : {};
        state.metrics = payload.metrics || []; state.tables = payload.tables || [];
        state.followUps = payload.suggestedFollowUps || [];
        renderChat(); renderEvidence();
    }

    function setConfigNotice(text, isError = false) {
        const node = $("aiConfigMessage");
        if (!node) return;
        node.hidden = !text;
        node.textContent = text || "";
        node.classList.toggle("is-error", Boolean(isError));
    }

    function updateBadge(online, text) {
        const badge = $("aiConnectionBadge");
        if (!badge) return;
        badge.textContent = text;
        badge.classList.toggle("is-online", Boolean(online));
        badge.classList.toggle("is-fallback", !online);
    }

    async function loadConfig() {
        if (!auth.hasRole("Admin")) return;
        try {
            const cfg = await api.get("/ai/config");
            state.configLoaded = true;
            $("aiBaseUrlInput").value = cfg.baseUrl || "";
            $("aiModelInput").value = cfg.model || "";
            $("aiApiKeyInput").placeholder = cfg.hasApiKey
                ? `Đã lưu key (${cfg.maskedApiKey}) — để trống nếu giữ nguyên`
                : "Không bắt buộc nếu Kaggle không đặt key";
            if (cfg.baseUrl) {
                updateBadge(true, `Đã cấu hình ngrok · ${cfg.model}`);
            } else {
                updateBadge(false, "Chế độ nội bộ C# (Chưa gắn link ngrok)");
            }
        } catch (err) {
            updateBadge(false, "Không đọc được cấu hình AI");
            setConfigNotice(err.message, true);
        }
    }

    async function pingConfig() {
        if (state.busy) return;
        setBusy(true);
        setConfigNotice("Đang kiểm tra kết nối tới Kaggle / ngrok…");
        try {
            const baseUrl = $("aiBaseUrlInput").value.trim();
            const rawKey = $("aiApiKeyInput").value.trim();
            const res = await api.post("/ai/config/ping", {
                baseUrl,
                apiKey: rawKey || null
            });
            if (res.normalizedBaseUrl) {
                $("aiBaseUrlInput").value = res.normalizedBaseUrl;
            }
            if (Array.isArray(res.availableModels) && res.availableModels.length > 0) {
                $("aiModelList").innerHTML = res.availableModels
                    .map((m) => `<option value="${esc(m)}"></option>`).join("");
                if (!$("aiModelInput").value.trim() || !res.availableModels.includes($("aiModelInput").value.trim())) {
                    $("aiModelInput").value = res.activeModel || res.availableModels[0];
                }
            }
            updateBadge(res.reachable, res.reachable ? `Qwen sẵn sàng (${res.latencyMs}ms)` : "Mất kết nối ngrok · Dùng C# dự phòng");
            setConfigNotice(res.message, !res.reachable);
        } catch (err) {
            updateBadge(false, "Lỗi kiểm tra kết nối");
            setConfigNotice(err.message, true);
        } finally {
            setBusy(false);
        }
    }

    async function saveConfig() {
        if (state.busy) return;
        setBusy(true);
        setConfigNotice("");
        try {
            const baseUrl = $("aiBaseUrlInput").value.trim();
            const model = $("aiModelInput").value.trim();
            const rawKey = $("aiApiKeyInput").value;
            const cfg = await api.put("/ai/config", {
                baseUrl,
                model,
                apiKey: rawKey.trim() ? rawKey.trim() : null,
                clearApiKey: false
            });
            $("aiBaseUrlInput").value = cfg.baseUrl || "";
            $("aiModelInput").value = cfg.model || "";
            $("aiApiKeyInput").value = "";
            $("aiApiKeyInput").placeholder = cfg.hasApiKey
                ? `Đã lưu key (${cfg.maskedApiKey}) — để trống nếu giữ nguyên`
                : "Không bắt buộc nếu Kaggle không đặt key";
            updateBadge(Boolean(cfg.baseUrl), cfg.baseUrl ? `Đã lưu · ${cfg.model}` : "Chế độ nội bộ C#");
            setConfigNotice(cfg.baseUrl
                ? "Đã lưu cấu hình kết nối Qwen runtime. Bạn có thể đặt câu hỏi phân tích ngay."
                : "Đã xoá URL ngrok — hệ thống chuyển về chế độ tổng hợp số liệu C# nội bộ.");
        } catch (err) {
            setConfigNotice(err.message, true);
        } finally {
            setBusy(false);
        }
    }

    function renderChat() {
        const list = $("aiAdminChatList");
        if (!list) return;

        if (!state.turns.length) {
            list.innerHTML = `
                <article class="ai-turn ai-turn--assistant">
                    <div class="ai-turn-meta"><span>trợ lí AI donghai</span><span>5 mảng dữ liệu thực</span></div>
                    <div class="ai-markdown">
                        <p>Xin chào Quản trị viên! Tôi đối chiếu trực tiếp dữ liệu thật từ hệ thống trên <strong>5 mảng vận hành</strong>: Doanh thu &amp; khung giờ, Thực đơn &amp; biên lợi nhuận (COGS), Dự báo tồn kho nguyên liệu, Tốc độ bếp &amp; huỷ món, Bàn/Đặt chỗ &amp; Khuyến mãi.</p>
                        <p>Hãy chọn một gợi ý nhanh phía trên hoặc nhập câu hỏi bất kỳ (ví dụ: <em>"So sánh doanh thu 7 ngày qua và chỉ ra nguyên liệu sắp hết"</em>).</p>
                    </div>
                </article>`;
        } else {
            list.innerHTML = state.turns.map((turn, idx) => {
                if (turn.role === "user") {
                    return `<article class="ai-turn ai-turn--user"><strong>Bạn:</strong> ${esc(turn.content)}</article>`;
                }
                const modeLabel = turn.isStreaming
                    ? esc(turn.statusNote || "Đang gõ trực tiếp…")
                    : turn.aiMode === "qwen"
                        ? `Qwen (${esc(turn.model || "LLM")} · ${turn.latencyMs || 0}ms)`
                        : "Tổng hợp định lượng C# (Dự phòng chuẩn xác)";
                const bodyHtml = turn.content
                    ? formatMarkdownLite(turn.content)
                    : `<p class="ai-thinking-status">${esc(turn.statusNote || "Đang truy vấn số liệu SQL…")}</p>`;
                return `
                    <article class="ai-turn ai-turn--assistant" data-turn-index="${idx}">
                        <div class="ai-turn-meta">
                            <span data-turn-period><strong>trợ lí AI donghai</strong> · ${esc(turn.periodLabel || "")}</span>
                            <span data-turn-mode>${modeLabel}</span>
                        </div>
                        <div class="ai-markdown${turn.isStreaming ? " ai-streaming-cursor" : ""}" data-turn-body>${bodyHtml}</div>
                    </article>`;
            }).join("");
            list.scrollTop = list.scrollHeight;
        }

        const followWrap = $("aiFollowUpBar");
        if (followWrap) {
            followWrap.hidden = !state.followUps.length;
            followWrap.innerHTML = state.followUps.map((q) =>
                `<button type="button" class="ai-chip ai-chip--small" data-ai-followup="${esc(q)}" ${state.busy ? "disabled" : ""}>${esc(q)}</button>`
            ).join("");
        }
    }

    function renderEvidence() {
        const metricsEl = $("aiAdminMetrics");
        const tablesEl = $("aiAdminTables");
        if (!metricsEl || !tablesEl) return;

        metricsEl.innerHTML = state.metrics.map((m) => `
            <article class="summary-tile tone-${esc(m.tone || "neutral")}">
                <span>${esc(m.label)}</span>
                <strong>${esc(m.value)}</strong>
                <small>${esc(m.subtext || "")}</small>
            </article>`).join("");

        tablesEl.innerHTML = state.tables.length
            ? state.tables.map((tbl) => `
                <section class="panel report-detail">
                    <div class="panel-header"><h4>${esc(tbl.title)}</h4></div>
                    <div class="report-table-wrap">
                        <table class="revenue-table">
                            <thead><tr>${(tbl.columns || []).map((c) => `<th>${esc(c)}</th>`).join("")}</tr></thead>
                            <tbody>
                                ${(tbl.rows || []).length
                                    ? tbl.rows.map((r) => `<tr>${r.map((cell, idx) => idx === 0 ? `<th scope="row">${esc(cell)}</th>` : `<td>${esc(cell)}</td>`).join("")}</tr>`).join("")
                                    : `<tr><td colspan="${(tbl.columns || []).length || 1}" class="table-empty">Chưa có dữ liệu phát sinh.</td></tr>`}
                            </tbody>
                        </table>
                    </div>
                </section>`).join("")
            : `<section class="panel report-detail"><p class="reporting-caption" style="margin:0;">Các chỉ số KPI và bảng đối chiếu chi tiết sẽ hiển thị tại đây ngay sau khi phân tích.</p></section>`;
    }

    function setBusy(busy) {
        state.busy = busy;
        const sendBtn = $("aiAdminSendBtn");
        if (sendBtn) {
            sendBtn.disabled = busy;
            sendBtn.textContent = busy ? "Đang phân tích…" : "Gửi phân tích";
        }
        for (const id of ["aiPingBtn", "aiSaveConfigBtn", "aiClearChatBtn", "aiAdminPromptInput"]) {
            const el = $(id);
            if (el) el.disabled = busy;
        }
        document.querySelectorAll("[data-ai-slice], [data-ai-followup], .ai-conversation-picker button, .ai-conversation-picker select").forEach((btn) => {
            btn.disabled = busy;
        });
    }

    function updateStreamingTurnDom(turnIndex) {
        const list = $("aiAdminChatList");
        if (!list) return;
        const turn = state.turns[turnIndex];
        const card = list.querySelector(`[data-turn-index="${turnIndex}"]`);
        if (!turn || !card) {
            renderChat();
            return;
        }
        const periodEl = card.querySelector("[data-turn-period]");
        const modeEl = card.querySelector("[data-turn-mode]");
        const bodyEl = card.querySelector("[data-turn-body]");
        if (periodEl) periodEl.innerHTML = `<strong>trợ lí AI donghai</strong> · ${esc(turn.periodLabel || "")}`;
        if (modeEl) modeEl.textContent = turn.isStreaming
            ? (turn.statusNote || "Đang gõ trực tiếp…")
            : (turn.aiMode === "qwen" ? `Qwen (${turn.model || "LLM"} · ${turn.latencyMs || 0}ms)` : "Tổng hợp định lượng C# (Dự phòng chuẩn xác)");
        if (bodyEl) {
            bodyEl.classList.toggle("ai-streaming-cursor", Boolean(turn.isStreaming));
            bodyEl.innerHTML = turn.content
                ? formatMarkdownLite(turn.content)
                : `<p class="ai-thinking-status">${esc(turn.statusNote || "Đang truy vấn số liệu SQL…")}</p>`;
        }
        list.scrollTop = list.scrollHeight;
    }

    async function sendPrompt(promptText, sliceHint = null) {
        const trimmed = String(promptText ?? "").trim();
        if (!trimmed || state.busy) return;
        const identity = auth.getToken();
        setBusy(true);
        try {
            const conversationId = await chat.ensure();
            if (identity !== auth.getToken()) return;
            const assistantTurn = { role: "assistant", content: "", isStreaming: true, statusNote: "Đang truy vấn và phân tích…" };
            state.turns.push({ role: "user", content: trimmed }, assistantTurn);
            const turnIdx = state.turns.length - 1;
            renderChat();
            let completed = false;
            await api.streamPost("/ai/admin/analyze/stream", {
                conversationId, clientRequestId: window.crypto.randomUUID(), prompt: trimmed,
                ...(sliceHint ? { sliceHint } : {}),
                periodHint: $("reportPeriod")?.value || null
            }, (eventName, data) => {
                if (identity !== auth.getToken() || conversationId !== chat.id) return;
                if (eventName === "status") {
                    assistantTurn.statusNote = data.message;
                    updateStreamingTurnDom(turnIdx);
                } else if (eventName === "meta") {
                    state.metrics = data.metrics || [];
                    state.tables = data.tables || [];
                    state.followUps = data.suggestedFollowUps || [];
                    assistantTurn.periodLabel = data.periodLabel || "";
                    renderEvidence(); updateStreamingTurnDom(turnIdx);
                } else if (eventName === "delta") {
                    assistantTurn.content += data.text || "";
                    updateStreamingTurnDom(turnIdx);
                } else if (eventName === "done") {
                    assistantTurn.content = data.answer || "";
                    assistantTurn.isStreaming = false;
                    assistantTurn.aiMode = data.aiMode;
                    assistantTurn.model = data.model;
                    assistantTurn.latencyMs = data.latencyMs;
                    updateStreamingTurnDom(turnIdx);
                    completed = true;
                    updateBadge(data.aiMode === "qwen", data.aiMode === "qwen" ? `Qwen trực tuyến (${data.latencyMs}ms)` : "Đang dùng bộ tổng hợp C# dự phòng");
                }
            });
            if (!completed) throw new Error("Chưa nhận kết quả cuối. Hãy tải lại hội thoại trước khi gửi lại.");
            if (identity === auth.getToken()) await chat.reload();
        } catch (error) {
            if (identity !== auth.getToken()) return;
            try { await chat.reload(); } catch (_) { applyConversation(null); }
            setConfigNotice(error.message, true);
        } finally { setBusy(false); }
    }

    function init() {
        if (state.initialized || !$("tabAiAssistantPanel")) return;
        state.initialized = true;
        const picker = document.createElement("div");
        $("aiAdminChatList").before(picker);
        chat = window.restaurantAiConversations.mount(picker, "AdminAnalytics", {
            onLoad: applyConversation, onError: (error) => setConfigNotice(error.message, true), isBusy: () => state.busy
        });
        setBusy(true);
        chat.refresh().catch((error) => setConfigNotice(error.message, true)).finally(() => setBusy(false));
        renderChat();
        renderEvidence();

        $("aiPingBtn")?.addEventListener("click", pingConfig);
        $("aiSaveConfigBtn")?.addEventListener("click", saveConfig);

        $("aiAdminForm")?.addEventListener("submit", (e) => {
            e.preventDefault();
            const val = $("aiAdminPromptInput").value.trim();
            if (!val) return;
            $("aiAdminPromptInput").value = "";
            sendPrompt(val, null);
        });

        $("aiSliceChips")?.addEventListener("click", (e) => {
            const btn = e.target.closest("[data-ai-slice]");
            if (!btn || state.busy) return;
            sendPrompt(btn.dataset.aiPrompt || btn.textContent, btn.dataset.aiSlice);
        });

        $("aiFollowUpBar")?.addEventListener("click", (e) => {
            const btn = e.target.closest("[data-ai-followup]");
            if (!btn || state.busy) return;
            sendPrompt(btn.dataset.aiFollowup, null);
        });

        $("aiClearChatBtn")?.addEventListener("click", () => {
            if (!state.busy) chat.reload().catch((error) => setConfigNotice(error.message, true));
        });
    }

    window.restaurantAdminAi = {
        activate() {
            init();
            if (!state.configLoaded) {
                loadConfig();
            }
        }
    };
})();
