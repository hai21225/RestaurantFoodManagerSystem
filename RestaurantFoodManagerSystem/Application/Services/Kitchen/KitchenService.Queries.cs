using Microsoft.EntityFrameworkCore;

public sealed partial class KitchenService
{
    /// <summary>
    /// Danh sách phiếu bếp cho màn hình bếp.
    ///
    /// <para>
    /// <c>status=open</c> ⇒ chỉ trả phiếu đang mở (bếp poll 3–5s nên không cần phiếu đã
    /// đóng, tránh danh sách phình vô hạn). Kèm số bàn, tên phục vụ và số món để bếp
    /// nhìn 1 màn hình là đủ, không phải gọi thêm <c>GET /api/orders/{id}</c> (C-13).
    /// </para>
    ///
    /// <para>
    /// <b>Đợt 3 / B6 — <c>since</c>:</b> chỉ trả phiếu **có thay đổi** kể từ mốc đó
    /// (gửi mới / bắt đầu nấu / hoàn thành) ⇒ bếp poll liên tục mà không phải tải lại
    /// toàn bộ phiếu đang mở mỗi lần. Mẫu dùng đúng: **lần đầu** gọi **không** kèm
    /// <c>since</c> (lấy hết), các lần sau kèm mốc của lần trước.
    /// </para>
    /// </summary>
    public async Task<List<KitchenOrderResponse>> GetOrdersAsync(
        CancellationToken ct = default,
        string? status = null,
        DateTime? since = null,
        int? page = null,
        int? pageSize = null,
        List<int>? ticketIds = null)
    {
        var openOnly = string.Equals(status, "open", StringComparison.OrdinalIgnoreCase);

        var query = from ko in _db.KitchenOrders.AsNoTracking()
                    join o in _db.Orders.AsNoTracking() on ko.OrderId equals o.OrderId
                    join t in _db.RestaurantTables.AsNoTracking() on o.TableId equals t.TableId into tableGroup
                    from t in tableGroup.DefaultIfEmpty()
                    join u in _db.Users.AsNoTracking() on o.CreatedBy equals u.Id into userGroup
                    from u in userGroup.DefaultIfEmpty()
//<<<<<<< HEAD
//                    where !openOnly || (ko.Status != KitchenStatuses.Completed && ko.Status != KitchenStatuses.Cancelled)
//                    select new { ko, TableNumber = t.TableNumber, WaiterName = u.UserFullName };
//=======
                    join sender in _db.Users.AsNoTracking() on ko.SubmittedByUserId equals (int?)sender.Id into senderGroup
                    from sender in senderGroup.DefaultIfEmpty()
                    where !openOnly || (ko.Status != KitchenStatuses.Completed && ko.Status != KitchenStatuses.Cancelled)
                    select new { ko, TableNumber = t.TableNumber, WaiterName = u.UserFullName, SubmittedByName = sender.UserFullName };
//>>>>>>> dong
        if (ticketIds is not null) query = query.Where(r => ticketIds.Contains(r.ko.KitchenOrderId));
        if (since.HasValue)
        {
            var mark = since.Value;
            query = query.Where(r => r.ko.SentAt > mark || r.ko.StartedAt > mark || r.ko.CompletedAt > mark
                || (from history in _db.OrderItemStatusHistories
                    join item in _db.KitchenOrderItems on history.OrderItemId equals item.OrderItemId
                    where history.CreatedAt > mark && item.KitchenOrderId == r.ko.KitchenOrderId select history).Any());
        }
        query = query.OrderBy(r => r.ko.Priority).ThenBy(r => r.ko.SentAt).ThenBy(r => r.ko.KitchenOrderId);
        if (page.HasValue || pageSize.HasValue)
        {
            var skip = Paging.ResolveSkip(page ?? 1, pageSize ?? Paging.DefaultPageSize);
            query = query.Skip(skip).Take(pageSize ?? Paging.DefaultPageSize);
        }
        var rows = await query.ToListAsync(ct);
        var selectedIds = rows.Select(r => r.ko.KitchenOrderId).ToList();
        var itemCounts = await _db.KitchenOrderItems.AsNoTracking().Where(x => selectedIds.Contains(x.KitchenOrderId))
            .GroupBy(x => x.KitchenOrderId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

        return rows.Select(r =>
        {
            var dto = KitchenOrderResponse.From(r.ko);
            dto.TableNumber = r.TableNumber ?? string.Empty;
            // Alias cũ được giữ để client cũ còn đọc được; UI mới chỉ dùng nguồn trên phiếu.
            dto.WaiterName = r.SubmittedByName ?? r.WaiterName;
            dto.SubmittedByName = r.SubmittedByName;
            dto.ItemCount = itemCounts.GetValueOrDefault(r.ko.KitchenOrderId);
            return dto;
        }).ToList();
    }

    public async Task<object> GetQueueAsync(int page, int pageSize, string? search, string? priority, string? sort, CancellationToken ct)
    {
        var skip = Paging.ResolveSkip(page, pageSize);
        if (priority is not (null or "all" or "high" or "normal")) throw new ArgumentException("Invalid priority");
        if (sort is not (null or "oldest" or "priority")) throw new ArgumentException("Invalid sort");
        var query = _db.KitchenOrders.AsNoTracking().Where(x => x.Status != KitchenStatuses.Completed && x.Status != KitchenStatuses.Cancelled);
        if (priority == "high") query = query.Where(x => x.Priority > 0);
        if (priority == "normal") query = query.Where(x => x.Priority == 0);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
//<<<<<<< HEAD
//            query = query.Where(k => (from o in _db.Orders
//                join t in _db.RestaurantTables on o.TableId equals t.TableId
//                join u in _db.Users on o.CreatedBy equals u.Id
//                where o.OrderId == k.OrderId && (t.TableNumber.Contains(term) || u.UserFullName.Contains(term)) select o).Any()
//=======
            var matchesUnknown = "Chưa xác định".Contains(term, StringComparison.OrdinalIgnoreCase);
            query = query.Where(k => (from o in _db.Orders
                join t in _db.RestaurantTables on o.TableId equals t.TableId
                where o.OrderId == k.OrderId && t.TableNumber.Contains(term) select o).Any()
                || ((k.SubmittedByType == OrderSubmitterTypes.Customer || k.SubmittedByType == OrderSubmitterTypes.Staff)
                    && _db.Users.Any(u => u.Id == k.SubmittedByUserId && u.UserFullName.Contains(term)))
                || (matchesUnknown && ((k.SubmittedByType != OrderSubmitterTypes.Customer && k.SubmittedByType != OrderSubmitterTypes.Staff)
                    || !_db.Users.Any(u => u.Id == k.SubmittedByUserId && u.UserFullName.Trim() != "")))
//>>>>>>> dong
                || (from ki in _db.KitchenOrderItems join oi in _db.OrderItems on ki.OrderItemId equals oi.Id
                    join fs in _db.FoodSizes on oi.SizeId equals fs.SizeId join f in _db.Foods on fs.FoodId equals f.FoodId
                    where ki.KitchenOrderId == k.KitchenOrderId && f.FoodName.Contains(term) select ki).Any());
        }
        var total = await query.CountAsync(ct);
        var ordered = sort == "priority" ? query.OrderBy(x => x.Priority > 0 ? 0 : 1).ThenBy(x => x.SentAt).ThenBy(x => x.KitchenOrderId)
            : query.OrderBy(x => x.SentAt).ThenBy(x => x.KitchenOrderId);
        var ids = await ordered.Skip(skip).Take(pageSize).Select(x => x.KitchenOrderId).ToListAsync(ct);
        var items = ids.Count == 0 ? new List<KitchenOrderResponse>() : await GetOrdersAsync(ct, ticketIds: ids);
        var byId = items.ToDictionary(x => x.KitchenOrderId);
        var pendingQuery = from item in _db.KitchenOrderItems.AsNoTracking()
            join ticket in _db.KitchenOrders on item.KitchenOrderId equals ticket.KitchenOrderId
            join order in _db.Orders on ticket.OrderId equals order.OrderId
            where ticket.Status != KitchenStatuses.Completed && ticket.Status != KitchenStatuses.Cancelled
                && order.Status != OrderStatuses.Paid && order.Status != OrderStatuses.Cancelled && item.Status == "Pending"
            select new { item.Quanlity, ticket.SentAt };
        var pending = await pendingQuery.GroupBy(x => 1).Select(g => new { count = g.Count(), quantity = g.Sum(x => x.Quanlity), oldest = g.Min(x => x.SentAt) }).FirstOrDefaultAsync(ct);
        return new { items = ids.Select(id => byId[id]), total, page, pageSize, pending };

    }

    public async Task<KitchenOrderResponse?> GetTicketAsync(int id, CancellationToken ct) =>
        (await GetOrdersAsync(ct, ticketIds: new List<int> { id })).FirstOrDefault();

    /// <summary>
    /// Danh sách món của phiếu bếp (Nhóm C/GĐ7). Bổ sung <c>foodName</c>/<c>sizeName</c>/<c>quantity</c>
    /// (join từ order item) và giữ nguyên <c>quanlity</c> cũ.
    /// </summary>
    public Task<List<KitchenItemResponse>> GetItemsAsync(int kitchenOrderId, CancellationToken ct) =>
        (from ki in _db.KitchenOrderItems.AsNoTracking()
         join oi in _db.OrderItems on ki.OrderItemId equals oi.Id
         join fs in _db.FoodSizes on oi.SizeId equals fs.SizeId
         join f in _db.Foods on fs.FoodId equals f.FoodId
         where ki.KitchenOrderId == kitchenOrderId
         orderby ki.Id
         select new KitchenItemResponse
         {
             Id = ki.Id,
             KitchenOrderId = ki.KitchenOrderId,
             OrderItemId = ki.OrderItemId,
             Quanlity = ki.Quanlity,
             Status = ki.Status,
             Note = ki.Note,
             FoodName = f.FoodName,
             SizeName = fs.SizeName
         }).ToListAsync(ct);
}
