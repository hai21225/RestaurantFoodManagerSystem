(function () {
    const auth = window.restaurantAuth;
    const pages = new URL("../../pages/", document.currentScript.src);
    const destinations = [
        ["public-menu.html", "Thực đơn"],
        ["reservations.html", "Đặt bàn"],
        ["account.html", "Tài khoản"]
    ];
    let header;

    function isCustomer(user) {
        return Array.isArray(user?.roles) && user.roles.length > 0 && user.roles.every((role) => role === "Customer");
    }

    function render(user) {
        const show = isCustomer(user);
        document.body.classList.toggle("customer-layout", show);
        if (!show) {
            header?.remove();
            header = null;
            return;
        }
        if (header) return;

        header = document.createElement("header");
        header.className = "customer-header";
        header.innerHTML = `
            <div class="customer-header-inner">
                <a class="v2-public-brand" href="${new URL("public-menu.html", pages).href}">
                    <img src="${new URL("../assets/brand/dong-hai-logo.svg", pages).href}" width="152" height="42" alt="Đông Hải">
                </a>
                <nav class="customer-nav" aria-label="Điều hướng khách hàng"></nav>
                <button class="secondary-action customer-logout" type="button">Đăng xuất</button>
            </div>`;

        const nav = header.querySelector(".customer-nav");
        destinations.forEach(([page, label]) => {
            const link = document.createElement("a");
            const target = new URL(page, pages);
            const active = target.pathname === window.location.pathname;
            link.href = active ? window.location.href : target.href;
            link.textContent = label;
            if (active) link.setAttribute("aria-current", "page");
            nav.append(link);
        });
        header.querySelector(".customer-logout").addEventListener("click", auth.logout);
        document.body.prepend(header);
    }

    let requestVersion = 0;
    async function refresh() {
        const version = ++requestVersion;
        const token = auth.getToken();
        if (!token) return render(null);

        if (!auth.isPublicPage()) {
            await auth.ready;
            if (version === requestVersion) render(auth.isPageAllowed() ? auth.getUser() : null);
            return;
        }

        if (!isCustomer(auth.getUser())) return render(null);
        try {
            const user = await window.restaurantApi.get("/users/me");
            if (version === requestVersion && token === auth.getToken()) render(user);
        } catch {
            if (version === requestVersion) render(null);
        }
    }

    window.addEventListener("restaurant:auth-changed", refresh);
    refresh();
})();
