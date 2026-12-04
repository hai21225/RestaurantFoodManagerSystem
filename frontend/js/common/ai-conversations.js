(function () {
    const esc = (value) => String(value ?? "").replace(/[&<>"']/g, (c) => ({
        "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;"
    })[c]);

    function mount(container, type, { onLoad, onError, isBusy }) {
        const api = window.restaurantApi;
        let id = null;
        let page = 1;
        let rows = [];
        let hasMore = false;
        let details = null;
        let initialized = false;
        let loading = false;
        let generation = 0;
        const storageKey = () => `restaurant.aiConversation.${type}.${window.restaurantAuth.getUser()?.userId || "guest"}`;
        container.innerHTML = `<div class="ai-conversation-picker">
            <label>Hội thoại của bạn<select aria-label="Chọn hội thoại AI"></select></label>
            <button type="button" class="secondary-action" data-chat-new>Hội thoại mới</button>
            <button type="button" class="secondary-action" data-chat-more hidden>Thêm hội thoại</button>
            <button type="button" class="secondary-action" data-chat-older hidden>Tin cũ hơn</button>
        </div>`;
        const select = container.querySelector("select");
        const newer = container.querySelector("[data-chat-new]");
        const more = container.querySelector("[data-chat-more]");
        const older = container.querySelector("[data-chat-older]");
        const blocked = () => loading || isBusy();
        const guard = (action) => async () => {
            if (blocked()) { render(); return; }
            loading = true;
            try { await action(); } catch (error) { onError(error); } finally { loading = false; }
        };
        function render() {
            select.innerHTML = rows.length ? (id ? "" : '<option value="">Chọn hội thoại</option>') + rows.map((row) => `<option value="${esc(row.id)}">${esc(row.title)}</option>`).join("")
                : '<option value="">Chưa có hội thoại</option>';
            select.value = id || "";
            more.hidden = !hasMore;
            older.hidden = !details?.hasMore;
        }
        async function choose(nextId) {
            const epoch = generation;
            const loaded = await api.get(`/ai/conversations/${nextId}/messages`);
            if (epoch !== generation) return;
            id = nextId;
            details = loaded;
            window.sessionStorage.setItem(storageKey(), id);
            select.value = id;
            older.hidden = !details.hasMore;
            onLoad(details);
        }
        async function list(append = false) {
            const epoch = generation;
            const result = await api.get(`/ai/conversations?type=${type}&page=${append ? page + 1 : 1}`);
            if (epoch !== generation) return;
            page = append ? page + 1 : 1;
            rows = append ? [...rows, ...result.items] : result.items;
            hasMore = result.hasMore;
            if (id && !rows.some((row) => row.id === id)) rows.unshift({ id, title: "Hội thoại đang chọn" });
            render();
        }
        async function create() {
            const epoch = generation;
            const row = await api.post("/ai/conversations", { type });
            if (epoch !== generation) return;
            id = row.id;
            rows.unshift(row);
            render();
            await choose(id);
        }
        async function refresh() {
            await window.restaurantAuth.ready;
            if (!window.restaurantAuth.getToken()) await api.post("/ai/guest-session", {});
            id = window.sessionStorage.getItem(storageKey());
            await list();
            id ||= rows[0]?.id || null;
            if (id) {
                try { await choose(id); }
                catch (error) {
                    if (![401, 404].includes(error.status)) throw error;
                    rows = rows.filter((row) => row.id !== id);
                    id = null;
                    details = null;
                    window.sessionStorage.removeItem(storageKey());
                    render();
                    onLoad(null);
                }
            } else onLoad(null);
            initialized = true;
        }
        select.addEventListener("change", guard(() => choose(select.value)));
        newer.addEventListener("click", guard(create));
        more.addEventListener("click", guard(() => list(true)));
        older.addEventListener("click", guard(async () => {
            const epoch = generation;
            const before = Math.min(...details.messages.map((message) => message.turnNumber));
            const previous = await api.get(`/ai/conversations/${id}/messages?beforeTurn=${before}`);
            if (epoch !== generation) return;
            details = { ...details, messages: [...previous.messages, ...details.messages], hasMore: previous.hasMore };
            older.hidden = !details.hasMore;
            onLoad(details);
        }));
        window.addEventListener("restaurant:auth-changed", () => {
            generation++;
            id = null; rows = []; details = null; initialized = false;
            render(); onLoad(null);
        });
        return {
            refresh,
            async ensure() {
                if (!initialized) await refresh();
                if (!id) await create();
                return id;
            },
            async reload() { if (id) await choose(id); await list(); },
            async create() { if (!blocked()) await create(); },
            get id() { return id; }
        };
    }
    window.restaurantAiConversations = { mount };
})();
