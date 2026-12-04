(function () {
    const fail = (message, status = 400) => Object.assign(new Error(message), { status });
    const periods = { day: "Ngày", week: "Tuần", month: "Tháng" };
    function queryOf(input = {}) {
        const period = input.period || "day", date = String(input.date || "").trim();
        if (!Object.hasOwn(periods, period)) throw fail("Chọn kỳ ngày, tuần hoặc tháng.");
        if (date) {
            if (!/^\d{4}-\d{2}-\d{2}$/.test(date) || date.startsWith("0000")) throw fail("Ngày báo cáo không hợp lệ.");
            const parsed = new Date(`${date}T00:00:00Z`);
            if (!Number.isFinite(parsed.getTime()) || parsed.toISOString().slice(0, 10) !== date) throw fail("Ngày báo cáo không hợp lệ.");
        }
        return { period, date };
    }
    function vnDate(value) {
        const date = new Date(/[zZ]$|[+-]\d\d:\d\d$/.test(value) ? value : `${value}Z`);
        if (!Number.isFinite(date.getTime())) throw fail("Không đọc được mốc thời gian báo cáo.", 502);
        const parts = new Intl.DateTimeFormat("en-CA", { timeZone: "Asia/Ho_Chi_Minh", year: "numeric", month: "2-digit", day: "2-digit" }).formatToParts(date);
        return ["year", "month", "day"].map((type) => parts.find((p) => p.type === type).value).join("-");
    }
    function queryString(query) {
        const params = new URLSearchParams({ period: query.period });
        if (query.date) params.set("date", query.date);
        return params.toString();
    }
    const finite = (value) => typeof value === "number" && Number.isFinite(value);
    class ReportingSession {
        constructor({ api, auth, paged = false }) {
            this.api = api; this.auth = auth; this.paged = paged;
            this.summary = null; this.tables = []; this.tableError = "";
            this.tablePage = 1; this.tableTotal = 0; this.tablesLoading = false; this.tablesVersion = 0;
            this.dashboardLoading = false; this.dashboardVersion = 0;
            this.report = null; this.applied = null; this.loadedAt = null;
            this.revenueLoading = false; this.revenueVersion = 0; this.exporting = false;
            this.topDishes = null; this.topDishesApplied = null; this.topDishesLoading = false; this.topDishesVersion = 0;
            this.profitability = null; this.profitabilityApplied = null; this.profitabilityLoading = false; this.profitabilityVersion = 0;
        }
        hasAccess() { return this.auth.hasRole("Admin"); }
        assertAccess() {
            if (!this.hasAccess()) {
                this.summary = null; this.tables = []; this.report = null; this.applied = null;
                this.topDishes = null; this.topDishesApplied = null; this.profitability = null; this.profitabilityApplied = null;
                throw fail("Chỉ Quản trị viên được xem tổng quan và báo cáo doanh thu.", 403);
            }
        }
        async loadDashboard() {
            this.assertAccess();
            const version = ++this.dashboardVersion;
            const tableVersion = ++this.tablesVersion;
            this.dashboardLoading = true; this.tablesLoading = this.paged; this.summary = null; this.tables = []; this.tableError = "";
            try {
                const tablePath = this.paged ? `/restaurant-tables/paged?page=${this.tablePage}&pageSize=10` : "/restaurant-tables";
                const [summary, tables] = await Promise.allSettled([this.api.get("/reports/dashboard"), this.api.get(tablePath)]);
                if (version !== this.dashboardVersion) return null;
                if (summary.status === "rejected") throw summary.reason;
                const data = summary.value;
                if (!data || !Array.isArray(data.recentOrders) || !data.tables || !data.kitchen
                    || ![data.revenueToday, data.paidOrderCountToday, data.openOrderCount, data.lowStockCount,
                        data.tables.total, data.tables.available, data.tables.occupied, data.tables.maintenance,
                        data.kitchen.open, data.kitchen.pending, data.kitchen.preparing, data.kitchen.ready].every(finite)) throw fail("Dữ liệu tổng quan chưa đầy đủ. Hãy làm mới.", 502);
                this.summary = data;
                if (tableVersion === this.tablesVersion) {
                    if (tables.status === "fulfilled") {
                        const payload = tables.value;
                        if (this.paged) {
                            if (Array.isArray(payload?.items) && Number.isInteger(payload.total)) {
                                this.tableTotal = payload.total;
                                const last = Math.max(1, Math.ceil(payload.total / 10));
                                if (!payload.items.length && this.tablePage > last) {
                                    this.tablePage = last;
                                    this.tablesLoading = false;
                                    await this.loadDashboardTables(last);
                                } else {
                                    this.tables = payload.items;
                                }
                            } else {
                                this.tableError = "Không đọc được trang danh sách bàn.";
                            }
                        } else if (Array.isArray(payload)) {
                            this.tables = payload;
                            this.tableTotal = payload.length;
                        } else {
                            this.tableError = "Không đọc được danh sách bàn.";
                        }
                    } else {
                        this.tableError = tables.reason.message || "Không đọc được danh sách bàn.";
                    }
                }
                return data;
            } finally {
                if (version === this.dashboardVersion) this.dashboardLoading = false;
                if (tableVersion === this.tablesVersion) this.tablesLoading = false;
            }
        }
        async loadDashboardTables(page = this.tablePage) {
            this.assertAccess();
            const targetPage = Math.max(1, Number(page) || 1);
            const version = ++this.tablesVersion;
            this.tablesLoading = true; this.tableError = "";
            try {
                const payload = await this.api.get(this.paged ? `/restaurant-tables/paged?page=${targetPage}&pageSize=10` : "/restaurant-tables");
                if (version !== this.tablesVersion) return null;
                if (this.paged) {
                    if (!Array.isArray(payload?.items) || !Number.isInteger(payload.total)) throw fail("Không đọc được trang danh sách bàn.", 502);
                    const last = Math.max(1, Math.ceil(payload.total / 10));
                    if (!payload.items.length && targetPage > last) {
                        this.tablePage = last;
                        return this.loadDashboardTables(last);
                    }
                    this.tablePage = targetPage;
                    this.tableTotal = payload.total;
                    this.tables = payload.items;
                } else {
                    if (!Array.isArray(payload)) throw fail("Không đọc được danh sách bàn.", 502);
                    this.tablePage = 1;
                    this.tableTotal = payload.length;
                    this.tables = payload;
                }
                return this.tables;
            } catch (error) {
                if (version === this.tablesVersion) { this.tableError = error.message || "Không đọc được danh sách bàn."; this.tables = []; }
                throw error;
            } finally {
                if (version === this.tablesVersion) this.tablesLoading = false;
            }
        }
        async loadRevenue(input = {}) {
            this.assertAccess();
            if (this.exporting) throw fail("Chờ xuất CSV xong trước khi đổi kỳ báo cáo.", 409);
            const query = queryOf(input), version = ++this.revenueVersion;
            this.revenueLoading = true; this.report = null; this.applied = null;
            try {
                const data = await this.api.get(`/reports/revenue?${queryString(query)}`);
                if (version !== this.revenueVersion) return null;
                if (!data || data.period !== query.period || !Array.isArray(data.groups)
                    || ![data.totalRevenue, data.orderCount, data.averagePerOrder].every(finite)
                    || !data.groups.every((g) => finite(g.revenue) && finite(g.orderCount))) throw fail("Dữ liệu báo cáo chưa đầy đủ. Hãy tải lại.", 502);
                const startDate = vnDate(data.from); vnDate(data.to);
                this.report = data;
                // Nếu không chọn ngày, cố định ngày server đã dùng để CSV không trôi kỳ qua nửa đêm.
                this.applied = { period: query.period, date: query.date || startDate };
                this.loadedAt = new Date().toISOString();
                return data;
            } catch (error) { if (version !== this.revenueVersion) return null; throw error; }
            finally { if (version === this.revenueVersion) this.revenueLoading = false; }
        }
        matches(input) {
            if (!this.report || !this.applied || this.revenueLoading) return false;
            try { const query = queryOf(input); return query.period === this.applied.period && query.date === this.applied.date; }
            catch (_) { return false; }
        }
        async exportCsv() {
            this.assertAccess();
            if (this.exporting || this.revenueLoading || !this.report || !this.applied) throw fail("Tải báo cáo thành công trước khi xuất CSV.", 409);
            const query = { ...this.applied };
            const filename = `doanh-thu-${query.period}-${vnDate(this.report.from)}.csv`;
            this.exporting = true;
            try { return await this.api.download(`/reports/revenue/export.csv?${queryString(query)}`, filename); }
            finally { this.exporting = false; }
        }
        async loadTopDishes(input = {}, limit = 10) {
            this.assertAccess();
            if (this.exporting) throw fail("Chờ xuất CSV xong trước khi đổi kỳ báo cáo.", 409);
            const query = queryOf(input), safeLimit = Math.max(1, Number(limit) || 10), version = ++this.topDishesVersion;
            this.topDishesLoading = true; this.topDishes = null; this.topDishesApplied = null;
            try {
                const data = await this.api.get(`/reports/top-dishes?${queryString(query)}&limit=${safeLimit}`);
                if (version !== this.topDishesVersion) return null;
                if (!Array.isArray(data)) throw fail("Dữ liệu top món chưa đầy đủ. Hãy tải lại.", 502);
                this.topDishes = data;
                this.topDishesApplied = { period: query.period, date: query.date, limit: safeLimit };
                return data;
            } catch (error) { if (version !== this.topDishesVersion) return null; throw error; }
            finally { if (version === this.topDishesVersion) this.topDishesLoading = false; }
        }
        async loadProfitability(input = {}, page = 1) {
            this.assertAccess();
            if (this.exporting) throw fail("Chờ xuất CSV xong trước khi đổi kỳ báo cáo.", 409);
            const query = queryOf(input), version = ++this.profitabilityVersion;
            this.profitabilityLoading = true; this.profitability = null; this.profitabilityApplied = null;
            try {
                const data = await this.api.get(this.paged ? `/reports/profitability/paged?${queryString(query)}&page=${page}&pageSize=10` : `/reports/profitability?${queryString(query)}`);
                if (version !== this.profitabilityVersion) return null;
                if (!data || !Array.isArray(data.items)
                    || ![data.totalRevenue, data.totalCogs, data.totalGrossProfit, data.grossMarginPct, data.missingRecipeOrCostCount].every(finite))
                    throw fail("Dữ liệu giá vốn & lợi nhuận chưa đầy đủ. Hãy tải lại.", 502);
                const startDate = vnDate(data.from); vnDate(data.to);
                this.profitability = data;
                this.profitabilityApplied = { period: query.period, date: query.date || startDate };
                return data;
            } catch (error) { if (version !== this.profitabilityVersion) return null; throw error; }
            finally { if (version === this.profitabilityVersion) this.profitabilityLoading = false; }
        }
        async exportTopDishesCsv() {
            this.assertAccess();
            if (this.exporting || this.topDishesLoading || !this.topDishes || !this.topDishesApplied) throw fail("Tải báo cáo top món trước khi xuất CSV.", 409);
            const q = this.topDishesApplied;
            const dateTag = q.date || vnDate(new Date().toISOString());
            const filename = `top-mon-${q.period}-${dateTag}.csv`;
            this.exporting = true;
            try { return await this.api.download(`/reports/top-dishes/export.csv?${queryString(q)}&limit=${q.limit}`, filename); }
            finally { this.exporting = false; }
        }
        async exportProfitabilityCsv() {
            this.assertAccess();
            if (this.exporting || this.profitabilityLoading || !this.profitability || !this.profitabilityApplied) throw fail("Tải báo cáo giá vốn trước khi xuất CSV.", 409);
            const q = { ...this.profitabilityApplied };
            const filename = `loi-nhuan-${q.period}-${vnDate(this.profitability.from)}.csv`;
            this.exporting = true;
            try { return await this.api.download(`/reports/profitability/export.csv?${queryString(q)}`, filename); }
            finally { this.exporting = false; }
        }
    }
    window.restaurantReporting = { ReportingSession, queryOf, queryString, vnDate, periods };
})();
