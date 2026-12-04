(function () {
    const margin = 8;
    const step = 24;
    const arrows = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] };

    function viewport() {
        const visual = window.visualViewport;
        return {
            left: visual?.offsetLeft ?? 0,
            top: visual?.offsetTop ?? 0,
            width: Math.min(visual?.width ?? window.innerWidth, document.documentElement.clientWidth),
            height: visual?.height ?? window.innerHeight
        };
    }

    function bindHandle(handle, read, update, settle = () => {}) {
        let gesture;
        handle.addEventListener("pointerdown", (event) => {
            if (event.button !== 0 || gesture) return;
            const start = read();
            if (!start) return;
            gesture = { id: event.pointerId, x: event.clientX, y: event.clientY, start };
            handle.setPointerCapture(event.pointerId);
        });
        handle.addEventListener("pointermove", (event) => {
            if (gesture?.id !== event.pointerId) return;
            update(gesture.start, event.clientX - gesture.x, event.clientY - gesture.y);
        });
        handle.addEventListener("lostpointercapture", () => { gesture = null; settle(); });
        handle.addEventListener("keydown", (event) => {
            const direction = arrows[event.key];
            if (!direction || event.altKey || event.ctrlKey || event.metaKey) return;
            const start = read();
            if (!start) return;
            event.preventDefault();
            update(start, direction[0] * step, direction[1] * step);
            settle();
        });
    }

    function mount(dialog, trigger, onOpen) {
        const dock = document.createElement("span");
        dock.className = "ai-bubble-dock";
        const bubble = document.createElement("span");
        bubble.className = "ai-bubble";
        const moveBubble = document.createElement("button");
        moveBubble.type = "button";
        moveBubble.className = "ai-float-control";
        moveBubble.textContent = "✥";
        moveBubble.setAttribute("aria-label", "Di chuyển bong bóng chat, dùng phím mũi tên");
        moveBubble.title = "Kéo hoặc dùng phím mũi tên";
        trigger.before(dock);
        dock.append(bubble);
        bubble.append(trigger, moveBubble);
        trigger.setAttribute("aria-label", trigger.textContent.trim());
        trigger.setAttribute("aria-haspopup", "dialog");
        trigger.setAttribute("aria-controls", dialog.id);
        trigger.setAttribute("aria-expanded", "false");

        const minimize = dialog.querySelector("[data-ai-minimize]");
        const expand = dialog.querySelector("[data-ai-expand]");
        const movePanel = dialog.querySelector("[data-ai-move]");
        const resize = dialog.querySelector("[data-ai-resize]");
        let position;
        let bubblePosition;
        let size = { width: 540, height: 610 };
        let expanded = false;
        let dragBubble = false;
        let frame;
        const limit = (number, min, max) => Math.max(min, Math.min(number, max));

        function fit(left, top, width, height, view) {
            return {
                left: limit(left, view.left + margin, view.left + view.width - width - margin),
                top: limit(top, view.top + margin, view.top + view.height - height - margin)
            };
        }

        function place(element, point) {
            element.style.left = point.left + "px";
            element.style.top = point.top + "px";
        }

        function placePanel() {
            if (!dialog.open) return;
            const view = viewport();
            const availableWidth = Math.max(1, view.width - 2 * margin);
            const availableHeight = Math.max(1, view.height - 2 * margin);
            const width = expanded ? availableWidth : Math.min(size.width, availableWidth);
            const height = expanded ? availableHeight : Math.min(size.height, availableHeight);
            dialog.style.width = width + "px";
            dialog.style.height = height + "px";
            const initial = { left: view.left + view.width - width - margin, top: view.top + view.height - height - margin };
            const point = position ?? initial;
            place(dialog, expanded ? { left: view.left + margin, top: view.top + margin }
                : fit(point.left, point.top, width, height, view));
            const mobile = view.width <= 640;
            resize.hidden = mobile || expanded;
            movePanel.hidden = expanded;
        }

        function parkBubble() {
            if (!bubblePosition || dragBubble || dialog.open || !dock.getClientRects().length) return;
            const view = viewport();
            const { width, height } = bubble.getBoundingClientRect();
            const requested = fit(bubblePosition.left, bubblePosition.top, width, height, view);
            const leftEdge = view.left + margin, rightEdge = view.left + view.width - width - margin;
            const topEdge = view.top + margin, bottomEdge = view.top + view.height - height - margin;
            const candidates = [requested, ...[leftEdge, rightEdge].flatMap(left =>
                [requested.top, topEdge, bottomEdge - 72, bottomEdge].map(top => fit(left, top, width, height, view)))];
            const distance = point => Math.hypot(point.left - requested.left, point.top - requested.top);
            candidates.sort((a, b) => distance(a) - distance(b));
            // Check controls underneath the launcher as well as the site navigation.
            const blocksControl = (point) => {
                for (const x of [3, width / 4, width / 2, width * .75, width - 3]) {
                    for (const y of [3, height / 2, height - 3]) {
                        const stack = document.elementsFromPoint(point.left + x - view.left, point.top + y - view.top);
                        if (stack.some(el => !el.closest(".ai-bubble")
                            && el.closest("button, a[href], input, select, textarea, summary, nav, [role=button]"))) return true;
                    }
                }
                return false;
            };
            const point = candidates.find(candidate => !blocksControl(candidate));
            bubble.classList.toggle("is-floating", Boolean(point));
            dock.classList.toggle("is-floating", Boolean(point));
            if (point) place(bubble, point);
        }

        bindHandle(moveBubble, () => bubble.getBoundingClientRect(), (start, dx, dy) => {
            dragBubble = true;
            dock.style.setProperty("--ai-dock-width", start.width + "px");
            dock.style.setProperty("--ai-dock-height", start.height + "px");
            dock.classList.add("is-floating");
            bubble.classList.add("is-floating");
            bubblePosition = fit(start.left + dx, start.top + dy, start.width, start.height, viewport());
            place(bubble, bubblePosition);
        }, () => { dragBubble = false; parkBubble(); });
        bindHandle(movePanel, () => !expanded && dialog.getBoundingClientRect(), (start, dx, dy) => {
            position = fit(start.left + dx, start.top + dy, start.width, start.height, viewport());
            placePanel();
        });
        bindHandle(resize, () => !expanded && dialog.getBoundingClientRect(), (start, dx, dy) => {
            const view = viewport();
            size = {
                width: limit(start.width + dx, 300, view.width - 2 * margin),
                height: limit(start.height + dy, 280, view.height - 2 * margin)
            };
            placePanel();
        });

        function open() {
            if (dialog.open) return;
            dialog.show();
            bubble.hidden = true;
            trigger.setAttribute("aria-expanded", "true");
            placePanel();
            minimize.focus({ preventScroll: true });
            return onOpen?.();
        }

        trigger.addEventListener("click", open);
        minimize.addEventListener("click", () => dialog.close());
        expand.addEventListener("click", () => {
            expanded = !expanded;
            expand.setAttribute("aria-pressed", String(expanded));
            expand.setAttribute("aria-label", expanded ? "Khôi phục kích thước chat" : "Mở rộng chat");
            expand.textContent = expanded ? "▣" : "⛶";
            placePanel();
        });
        dialog.addEventListener("keydown", (event) => {
            if (event.key === "Escape") {
                event.preventDefault();
                event.stopPropagation();
                dialog.close();
            }
        });
        dialog.addEventListener("close", () => {
            if (dialog.open) return;
            bubble.hidden = false;
            trigger.setAttribute("aria-expanded", "false");
            parkBubble();
            trigger.focus({ preventScroll: true });
        });
        function scheduleLayout() {
            if (frame) return;
            frame = window.requestAnimationFrame(() => {
                frame = null;
                placePanel();
                parkBubble();
            });
        }
        window.addEventListener("resize", scheduleLayout);
        window.addEventListener("scroll", scheduleLayout, true);
        window.visualViewport?.addEventListener("resize", scheduleLayout);
        window.visualViewport?.addEventListener("scroll", scheduleLayout);
        return { open, layout: placePanel };
    }

    window.restaurantAiFloatingChat = { mount };
})();
