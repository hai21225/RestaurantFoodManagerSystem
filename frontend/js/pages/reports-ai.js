(function() {
        const api = window.restaurantApi;
        const auth = window.restaurantAuth;
        let chat;
        let suggestedDraft = null;
        const $ = (id) => document.getElementById(id);

        const esc = (value) => String(value ? ? "").replace(/[&<>"']/g, (c) => ({
            "&": "&amp;",
            "<": "&lt;",
            ">": "&gt;",
            '"': "&quot;",
            "'": "&#39;"
        })[c]);

        function formatMarkdownLite(raw) {
            const lines = String(raw ? ? "").split(/\r?\n/);
            const html = [];
            let inList = false;

            const inline = (str) => esc(str).replace(/\*\*(.+?)\*\*/g, "<strong>$1</strong>");

            for (const rawLine of lines) {
                const line = rawLine.trim();
                if (!line) {
                    if (inList) { html.push("</ul>");
                        inList = false; }
                    continue;
                }
                if (line.startsWith("### ") || line.startsWith("## ")) {
                    if (inList) { html.push("</ul>");
                        inList = false; }
                    html.push(`<h3>${inline(line.replace(/^#{2,3}\s+/, ""))}</h3>`);
                    continue;
                }
                if (line.startsWith("- ") || line.startsWith("* ")) {
                    if (!inList) { html.push("<ul>");
                        inList = true; }
                    html.push(`<li>${inline(line.slice(2))}</li>`);
                    continue;
                }
                if (inList) { html.push("</ul>");
                    inList = false; }
                html.push(`<p>${inline(line)}</p>`);
            }
            if (inList) html.push("</ul>");
            return html.join("");
        }

        const state = {
            initialized: false,
            busy: false,
            configLoaded: false,
            configBusy: false,
            turns: [],
            metrics: [],
            tables: [],
            followUps: []
        };

        function applyConversation(details) {
            const messages = details ? .messages || [];
            state.turns = messages.map((message) => ({
                ...(message.responsePayloadJson ? JSON.parse(message.responsePayloadJson) : {}),
                role: message.messageRole,
                content: message.status === "Failed" ? "Lượt phân tích không hoàn tất. Hãy gửi lại câu hỏi." :
                    message.status === "Processing" ? "Lượt phân tích đang được xử lý. Tải lại hội thoại để kiểm tra." : message.content
            }));
            const latest = [...messages].reverse().find((message) => message.messageRole === "assistant" && message.status === "Completed" && message.responsePayloadJson);
            const payload = latest ? JSON.parse(latest.responsePayloadJson) : {};
            state.metrics = payload.metrics || [];
            state.tables = payload.tables || [];
            state.followUps = payload.suggestedFollowUps || [];
            renderChat();
            renderEvidence();
        }

        function setConfigNotice(text, isError = false) {
            const node = $("aiConfigMessage");
            if (!node) return;
            node.hidden = !text;
            node.textContent = text || "";
            node.classList.toggle("is-error", Boolean(isError));
        }

        function setSendStatus(text, isError = false) {
            const message = $("aiAdminSendStatus");
            message.hidden = !text;
            message.textContent = text;
            message.classList.toggle("is-error", isError);
        }

        function updateBadge(online, text) {
            const badge = $("aiConnectionBadge");
            if (!badge) return;
            badge.textContent = text;
            badge.classList.toggle("is-online", Boolean(online));
            badge.classList.toggle("is-fallback", online === false);
        }

        function setConfigBusy(busy) {
            state.configBusy = busy;
            for (const id of["aiBaseUrlInput", "aiModelInput", "aiApiKeyInput", "aiPingBtn", "aiSaveConfigBtn"]) {
                $(id).disabled = busy;
            }
        }

        async function loadConfig() {
            if (state.configLoaded || state.configBusy || !auth.hasRole("Admin")) return;
            setConfigBusy(true);
            updateBadge(null, "Đang tải cấu hình…");
            setConfigNotice("");
            try {
                const cfg = await api.get("/ai/config");
                state.configLoaded = true;
                $("aiBaseUrlInput").value = cfg.baseUrl || "";
                $("aiModelInput").value = cfg.model || "";
                $("aiApiKeyInput").placeholder = cfg.hasApiKey ?
                    "Đã lưu khóa. Để trống để giữ nguyên." :
                    "Chỉ nhập nếu máy chủ yêu cầu";
                updateBadge(null, cfg.baseUrl ? "Đã lưu địa chỉ · Chưa kiểm tra" : "Chưa có địa chỉ Qwen");
            } catch (err) {
                updateBadge(false, "Không đọc được cấu hình AI");
                setConfigNotice(err.message, true);
            } finally {
                setConfigBusy(false);
            }
        }

        async function pingConfig() {
            if (state.configBusy || !auth.hasRole("Admin")) return;
            setConfigBusy(true);
            setConfigNotice("Đang kiểm tra kết nối Qwen…");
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
                updateBadge(res.reachable, res.reachable ? "Máy chủ Qwen phản hồi" : "Chưa kết nối được Qwen");
                setConfigNotice(res.message, !res.reachable);
            } catch (err) {
                updateBadge(false, "Lỗi kiểm tra kết nối");
                setConfigNotice(err.message, true);
            } finally {
                setConfigBusy(false);
            }
        }

        async function saveConfig() {
            if (state.configBusy || !auth.hasRole("Admin")) return;
            setConfigBusy(true);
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
                $("aiApiKeyInput").placeholder = cfg.hasApiKey ?
                    "Đã lưu khóa. Để trống để giữ nguyên." :
                    "Chỉ nhập nếu máy chủ yêu cầu";
                state.configLoaded = true;
                updateBadge(null, cfg.baseUrl ? "Đã lưu địa chỉ · Chưa kiểm tra" : "Chưa có địa chỉ Qwen");
                setConfigNotice(cfg.baseUrl ?
                    "Đã lưu cấu hình Qwen." :
                    "Đã bỏ địa chỉ Qwen. Trợ lý sẽ dùng dữ liệu báo cáo có sẵn.");
            } catch (err) {
                setConfigNotice(err.message, true);
            } finally {
                setConfigBusy(false);
            }
        }

        function renderChat() {
            const list = $("aiAdminChatList");
            if (!list) return;

            if (!state.turns.length) {
                list.innerHTML = `
                <article class="ai-turn ai-turn--assistant">
                    <div class="ai-turn-meta"><span>Trợ lý AI Đông Hải</span></div>
                    <div class="ai-markdown">
                        <p>Chào bạn! Bạn muốn xem tình hình nhà hàng hôm nay hay hỏi về món bán chạy, tồn kho và hoạt động của bếp?</p>
                    </div>
                </article>`;
            } else {
                list.innerHTML = state.turns.map((turn, idx) => {
                            if (turn.role === "user") {
                                return `<article class="ai-turn ai-turn--user"><strong>Bạn:</strong> ${esc(turn.content)}</article>`;
                            }
                            const modeLabel = turn.isStreaming ?
                                esc(turn.statusNote || "Đang trả lời…") :
                                turn.aiMode === "qwen" ? "Qwen" : turn.aiMode === "fallback" ? "Tổng hợp từ báo cáo" : "";
                            const bodyHtml = turn.content ?
                                formatMarkdownLite(turn.content) :
                                `<p class="ai-thinking-status">${esc(turn.statusNote || "Đang chuẩn bị câu trả lời…")}</p>`;
                            return `
                    <article class="ai-turn ai-turn--assistant" data-turn-index="${idx}">
                        <div class="ai-turn-meta">
                            <span data-turn-period><strong>Trợ lý AI Đông Hải</strong>${turn.periodLabel ? ` · ${esc(turn.periodLabel)}` : ""}</span>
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
        metricsEl.hidden = state.metrics.length === 0;
        tablesEl.hidden = state.tables.length === 0;
        $("aiEvidenceEmpty").hidden = !metricsEl.hidden || !tablesEl.hidden;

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
                    <div class="report-table-wrap" role="region" aria-label="${esc(tbl.title)}" tabindex="0">
                        <table class="revenue-table">
                            <thead><tr>${(tbl.columns || []).map((c) => `<th scope="col">${esc(c)}</th>`).join("")}</tr></thead>
                            <tbody>
                                ${(tbl.rows || []).length
                                    ? tbl.rows.map((r) => `<tr>${r.map((cell, idx) => idx === 0 ? `<th scope="row">${esc(cell)}</th>` : `<td>${esc(cell)}</td>`).join("")}</tr>`).join("")
                                    : `<tr><td colspan="${(tbl.columns || []).length || 1}" class="table-empty">Chưa có dữ liệu phát sinh.</td></tr>`}
                            </tbody>
                        </table>
                    </div>
                </section>`).join("")
            : "";
    }

    function setBusy(busy) {
        state.busy = busy;
        const sendBtn = $("aiAdminSendBtn");
        if (sendBtn) {
            sendBtn.disabled = busy;
            sendBtn.textContent = busy ? "Đang gửi…" : "Gửi";
        }
        $("aiClearChatBtn").disabled = busy;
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
        if (periodEl) periodEl.innerHTML = `<strong>Trợ lý AI Đông Hải</strong>${turn.periodLabel ? ` · ${esc(turn.periodLabel)}` : ""}`;
        if (modeEl) modeEl.textContent = turn.isStreaming
            ? (turn.statusNote || "Đang trả lời…")
            : (turn.aiMode === "qwen" ? "Qwen" : "Tổng hợp từ báo cáo");
        if (bodyEl) {
            bodyEl.classList.toggle("ai-streaming-cursor", Boolean(turn.isStreaming));
            bodyEl.innerHTML = turn.content
                ? formatMarkdownLite(turn.content)
                : `<p class="ai-thinking-status">${esc(turn.statusNote || "Đang chuẩn bị câu trả lời…")}</p>`;
        }
        list.scrollTop = list.scrollHeight;
    }

    async function sendPrompt(promptText, sliceHint = null) {
        const trimmed = String(promptText ?? "").trim();
        if (!trimmed || state.busy) return;
        const identity = auth.getToken();
        setSendStatus("Đang gửi tin nhắn…");
        setBusy(true);
        try {
            const conversationId = await chat.ensure();
            if (identity !== auth.getToken()) return;
            const assistantTurn = { role: "assistant", content: "", isStreaming: true, statusNote: "Đang chuẩn bị câu trả lời…" };
            state.turns.push({ role: "user", content: trimmed }, assistantTurn);
            const turnIdx = state.turns.length - 1;
            renderChat();
            let completed = false;
            await api.streamPost("/ai/admin/analyze/stream", {
                conversationId, clientRequestId: window.crypto.randomUUID(), prompt: trimmed,
                ...(sliceHint ? { sliceHint } : {})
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
                    updateStreamingTurnDom(turnIdx);
                    completed = true;
                }
            });
            if (!completed) throw new Error("Chưa nhận kết quả cuối. Hãy tải lại hội thoại trước khi gửi lại.");
            if (identity === auth.getToken()) {
                setSendStatus("");
                try {
                    await chat.reload();
                } catch (_) {
                    if (identity === auth.getToken()) setSendStatus("Đã nhận câu trả lời. Chưa tải lại được lịch sử hội thoại.", true);
                }
                return true;
            }
        } catch (error) {
            if (identity !== auth.getToken()) return;
            try { await chat.reload(); } catch (_) { applyConversation(null); }
            const message = /Backend|CORS/.test(error.message || "")
                ? "Mất kết nối. Bạn thử gửi lại nhé." : error.message;
            setSendStatus(message || "Chưa gửi được câu hỏi. Bạn thử lại nhé.", true);
        } finally {
            if (identity !== auth.getToken()) setSendStatus("");
            setBusy(false);
        }
    }

    function showView(config) {
        $("aiChatViewBtn").setAttribute("aria-pressed", String(!config));
        $("aiConfigViewBtn").setAttribute("aria-pressed", String(config));
        $("aiChatView").hidden = config;
        $("aiConfigView").hidden = !config;
        if (config) loadConfig();
    }

    function suggestPrompt(prompt, sliceHint = null) {
        const input = $("aiAdminPromptInput");
        suggestedDraft = { prompt, sliceHint };
        input.value = prompt;
        input.focus();
    }

    function init() {
        if (state.initialized || !$("tabAiAssistantPanel") || !auth.hasRole("Admin")) return;
        state.initialized = true;
        chat = window.restaurantAiConversations.mount($("aiReportConversationPicker"), "AdminAnalytics", {
            onLoad: applyConversation, onError: (error) => setSendStatus(error.message, true), isBusy: () => state.busy
        });
        setBusy(true);
        chat.refresh().catch((error) => setSendStatus(error.message, true)).finally(() => setBusy(false));
        renderChat();
        renderEvidence();

        $("aiChatViewBtn").addEventListener("click", () => showView(false));
        $("aiConfigViewBtn").addEventListener("click", () => showView(true));
        $("aiPingBtn").addEventListener("click", pingConfig);
        $("aiSaveConfigBtn").addEventListener("click", saveConfig);
        for (const id of ["aiBaseUrlInput", "aiModelInput", "aiApiKeyInput"]) {
            $(id).addEventListener("input", () => {
                updateBadge(null, "Có thay đổi chưa lưu");
                setConfigNotice("");
            });
        }

        $("aiAdminForm")?.addEventListener("submit", (e) => {
            e.preventDefault();
            const input = $("aiAdminPromptInput");
            const draft = input.value;
            if (!draft.trim() || state.busy) return;
            const identity = auth.getToken();
            const suggestion = suggestedDraft?.prompt === draft ? suggestedDraft : null;
            suggestedDraft = null;
            input.value = "";
            sendPrompt(draft, suggestion?.sliceHint).then((completed) => {
                if (identity !== auth.getToken()) return;
                if (!completed && !input.value) {
                    input.value = draft;
                    suggestedDraft = suggestion;
                }
            });
        });

        $("aiSliceChips")?.addEventListener("click", (e) => {
            const btn = e.target.closest("[data-ai-slice]");
            if (!btn || state.busy) return;
            suggestPrompt(btn.dataset.aiPrompt, btn.dataset.aiSlice);
        });

        $("aiFollowUpBar")?.addEventListener("click", (e) => {
            const btn = e.target.closest("[data-ai-followup]");
            if (!btn || state.busy) return;
            suggestPrompt(btn.dataset.aiFollowup);
        });

        $("aiClearChatBtn")?.addEventListener("click", () => {
            if (!state.busy) chat.reload().catch((error) => setSendStatus(error.message, true));
        });
    }

    window.restaurantAdminAi = { activate: init };
})();