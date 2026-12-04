using System.Data;
using Microsoft.EntityFrameworkCore;
using RestaurantFoodManagerSystem.Infrastructure.Persistence;

public static class RestaurantTableStatuses
{
    public const string Available = "Available";
    public const string Occupied = "Occupied";
    public const string Reserved = "Reserved";
    public const string Maintenance = "Maintenance";
}

public class RestaurantTableService
{
    private readonly AppDbContext _db;
    public RestaurantTableService(AppDbContext db) { _db=db; }

    public async Task<RestaurantTableDto?> GetRestaurantTableByIdAsync(int id, CancellationToken ct = default)
    {
        var x = await _db.RestaurantTables
            .Include(t => t.Area)
            .FirstOrDefaultAsync(t => t.TableId == id, ct);
        if (x is null) return null;
        await SaveRefreshedStatusAsync(x, ct);
        var dto = Map(x);
        if (string.Equals(dto.Status, RestaurantTableStatuses.Reserved, StringComparison.OrdinalIgnoreCase))
        {
            var active = await LoadActiveReservationsByTableAsync([x.TableId], ct);
            if (active.TryGetValue(x.TableId, out var reservation))
            {
                dto.ActiveReservation = MapActiveReservation(reservation, DateTime.UtcNow);
            }
        }
        return dto;
    }

    public Task<object> GetPageAsync(int page, int pageSize, string? search, bool? active, CancellationToken ct) =>
        GetPageAsync(page, pageSize, search, active, tableId: null, area: null, status: null, ct);

    public async Task<object> GetPageAsync(int page, int pageSize, string? search, bool? active, int? tableId, string? area, string? status, CancellationToken ct)
    {
        var skip = Paging.ResolveSkip(page, pageSize);
        var windowEnd = DateTime.UtcNow.AddHours(2);
        var query = _db.RestaurantTables.AsNoTracking();
        if (tableId.HasValue) query = query.Where(x => x.TableId == tableId.Value);
        if (active.HasValue) query = query.Where(x => x.IsActive == active.Value);
        if (!string.IsNullOrWhiteSpace(search)) query = query.Where(x => x.TableNumber.Contains(search.Trim()));

        var normalizedArea = area?.Trim();
        if (!string.IsNullOrEmpty(normalizedArea) && !string.Equals(normalizedArea, "all", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(normalizedArea, "unassigned", StringComparison.OrdinalIgnoreCase))
                query = query.Where(x => x.AreaId == null);
            else if (int.TryParse(normalizedArea, out var areaId))
                query = query.Where(x => x.AreaId == areaId);
        }

        var normalizedStatus = status?.Trim().ToLowerInvariant();
        if (normalizedStatus is "active")
            query = query.Where(x => x.IsActive);
        else if (normalizedStatus is "deleted")
            query = query.Where(x => !x.IsActive);
        else if (normalizedStatus is "inactive" or "maintenance")
            query = query.Where(x => x.IsActive && x.Status == RestaurantTableStatuses.Maintenance);
        else if (normalizedStatus is "serving" or "occupied")
            query = query.Where(x => x.IsActive && x.Status != RestaurantTableStatuses.Maintenance
                && _db.Orders.Any(o => o.TableId == x.TableId && o.Status != OrderStatuses.Paid && o.Status != OrderStatuses.Cancelled));
        else if (normalizedStatus is "reserved")
            query = query.Where(x => x.IsActive && x.Status != RestaurantTableStatuses.Maintenance
                && !_db.Orders.Any(o => o.TableId == x.TableId && o.Status != OrderStatuses.Paid && o.Status != OrderStatuses.Cancelled)
                && _db.TableReservations.Any(r => r.TableId == x.TableId
                    && (r.Status == TableReservationStatuses.Pending || r.Status == TableReservationStatuses.Confirmed)
                    && r.ReservedFrom <= windowEnd));
        else if (normalizedStatus is "empty" or "available")
            query = query.Where(x => x.IsActive && x.Status != RestaurantTableStatuses.Maintenance
                && !_db.Orders.Any(o => o.TableId == x.TableId && o.Status != OrderStatuses.Paid && o.Status != OrderStatuses.Cancelled)
                && !_db.TableReservations.Any(r => r.TableId == x.TableId
                    && (r.Status == TableReservationStatuses.Pending || r.Status == TableReservationStatuses.Confirmed)
                    && r.ReservedFrom <= windowEnd));

        var total = await query.CountAsync(ct);
        var rows = await query.Include(x => x.Area).OrderBy(x => x.TableNumber).ThenBy(x => x.TableId).Skip(skip).Take(pageSize).ToListAsync(ct);
        var ids = rows.Select(x => x.TableId).ToList();
        var occupied = await LoadOccupiedTableIdsAsync(ids, ct);
        var reservations = await LoadActiveReservationsByTableAsync(ids, ct);
        var now = DateTime.UtcNow;
        var items = rows.Select(x => {
            reservations.TryGetValue(x.TableId, out var reservation);
            var dto = Map(x);
            dto.Status = ResolveStatus(x, occupied.Contains(x.TableId), reservation is not null);
            if (dto.Status == RestaurantTableStatuses.Reserved && reservation is not null) dto.ActiveReservation = MapActiveReservation(reservation, now);
            return dto;
        }).ToList();

        var activeTables = _db.RestaurantTables.AsNoTracking().Where(x => x.IsActive);
        var inactiveCount = await activeTables.CountAsync(x => x.Status == RestaurantTableStatuses.Maintenance, ct);
        var servingCount = await activeTables.CountAsync(x => x.Status != RestaurantTableStatuses.Maintenance
            && _db.Orders.Any(o => o.TableId == x.TableId && o.Status != OrderStatuses.Paid && o.Status != OrderStatuses.Cancelled), ct);
        var reservedCount = await activeTables.CountAsync(x => x.Status != RestaurantTableStatuses.Maintenance
            && !_db.Orders.Any(o => o.TableId == x.TableId && o.Status != OrderStatuses.Paid && o.Status != OrderStatuses.Cancelled)
            && _db.TableReservations.Any(r => r.TableId == x.TableId
                && (r.Status == TableReservationStatuses.Pending || r.Status == TableReservationStatuses.Confirmed)
                && r.ReservedFrom <= windowEnd), ct);
        var activeTotal = await activeTables.CountAsync(ct);
        var summary = new
        {
            empty = Math.Max(0, activeTotal - inactiveCount - servingCount - reservedCount),
            serving = servingCount,
            reserved = reservedCount,
            inactive = inactiveCount
        };

        return new { items, total, page, pageSize, summary };
    }

    public async Task<object> GetPublicPageAsync(int page, int pageSize, int? areaId, string? search, CancellationToken ct)
    {
        var skip = Paging.ResolveSkip(page, pageSize);
        var windowEnd = DateTime.UtcNow.AddHours(2);
        var query = _db.RestaurantTables.AsNoTracking().Where(x => x.IsActive);
        if (areaId.HasValue) query = query.Where(x => x.AreaId == areaId.Value);
        if (!string.IsNullOrWhiteSpace(search)) query = query.Where(x => x.TableNumber.Contains(search.Trim()));

        var total = await query.CountAsync(ct);
        var availableTotal = await query.Where(x => x.Status != RestaurantTableStatuses.Maintenance
            && !_db.Orders.Any(o => o.TableId == x.TableId && o.Status != OrderStatuses.Paid && o.Status != OrderStatuses.Cancelled)
            && !_db.TableReservations.Any(r => r.TableId == x.TableId
                && (r.Status == TableReservationStatuses.Pending || r.Status == TableReservationStatuses.Confirmed)
                && r.ReservedFrom <= windowEnd))
            .CountAsync(ct);

        var rows = await query.Include(x => x.Area).OrderBy(x => x.TableNumber).ThenBy(x => x.TableId).Skip(skip).Take(pageSize).ToListAsync(ct);
        var ids = rows.Select(x => x.TableId).ToList();
        var occupied = await LoadOccupiedTableIdsAsync(ids, ct);
        var reservations = await LoadActiveReservationsByTableAsync(ids, ct);
        var items = rows.Select(x =>
        {
            var status = ResolveStatus(x, occupied.Contains(x.TableId), reservations.ContainsKey(x.TableId));
            return new PublicTableDto
            {
                TableId = x.TableId,
                TableNumber = x.TableNumber,
                Capacity = x.Capacity,
                AreaId = x.AreaId,
                AreaName = x.Area?.AreaName ?? string.Empty,
                Status = status
            };
        }).ToList();

        return new { items, total, availableTotal, page, pageSize };
    }

    public async Task<List<RestaurantTableDto>> GetAllRestaurantTablesAsync(CancellationToken ct = default)
    {
        // Include khu vực trong cùng truy vấn bàn; vẫn chỉ thêm MỘT truy vấn cho occupied và MỘT cho reservation.
        var xs = await _db.RestaurantTables
            .AsNoTracking()
            .Include(x => x.Area)
            .ToListAsync(ct);

        var tableIds = xs.Select(x => x.TableId).ToList();
        var occupied = await LoadOccupiedTableIdsAsync(tableIds, ct);
        var activeReservations = await LoadActiveReservationsByTableAsync(tableIds, ct);
        var now = DateTime.UtcNow;

        return xs.Select(x =>
        {
            activeReservations.TryGetValue(x.TableId, out var activeReservation);
            var status = ResolveStatus(x, occupied.Contains(x.TableId), activeReservation is not null);
            var dto = Map(x);
            dto.Status = status;
            if (status == RestaurantTableStatuses.Reserved && activeReservation is not null)
            {
                dto.ActiveReservation = MapActiveReservation(activeReservation, now);
            }
            return dto;
        }).ToList();
    }

    // Nhóm B6: bàn đã soft-delete không còn chiếm số bàn (unique index có HasFilter IsActive).
    public async Task<RestaurantTableDto> AddRestaurantTableAsync(RestaurantTableDto r, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(r.TableNumber) || r.Capacity <= 0)
            throw new ArgumentException("Table number and positive capacity are required");

        var number = r.TableNumber.Trim();
        if (await HasActiveTableNumberAsync(number, null, ct))
            throw new InvalidOperationException("Table number already exists");

        if (r.AreaId.HasValue)
        {
            await EnsureAreaExistsAsync(r.AreaId.Value, requireActive: true, ct);
        }

        var x = new RestaurantTable
        {
            TableNumber = number,
            Capacity = r.Capacity,
            AreaId = r.AreaId,
            IsActive = true,
            Status = RestaurantTableStatuses.Available,
            QrToken = GenerateQrToken()
        };
        await _db.RestaurantTables.AddAsync(x, ct);
        await _db.SaveChangesAsync(ct);

        var dto = Map(x);
        if (x.AreaId.HasValue)
        {
            dto.AreaName = await _db.TableAreas.AsNoTracking()
                .Where(a => a.AreaId == x.AreaId.Value)
                .Select(a => a.AreaName)
                .FirstOrDefaultAsync(ct) ?? string.Empty;
        }

        return dto;
    }

    public async Task<bool> UpdateRestaurantTableAsync(int id, RestaurantTableDto r, CancellationToken ct = default)
    {
        var x = await _db.RestaurantTables.FindAsync([id], ct);
        if (x is null) return false;

        if (!string.IsNullOrWhiteSpace(r.TableNumber))
        {
            var number = r.TableNumber.Trim();

            // Batch A2 (15.7): kiểm trùng trước khi ghi để trả lỗi nghiệp vụ rõ ràng thay vì
            // để unique index ném DbUpdateException kèm message SQL ra controller.
            if (!string.Equals(x.TableNumber, number, StringComparison.Ordinal) &&
                await HasActiveTableNumberAsync(number, id, ct))
            {
                throw new InvalidOperationException("Table number already exists");
            }

            x.TableNumber = number;
        }

        if (r.Capacity > 0) x.Capacity = r.Capacity;

        if (r.AreaId.HasValue)
        {
            await EnsureAreaExistsAsync(r.AreaId.Value, requireActive: false, ct);
        }
        // null = bỏ phân khu; luôn gán để client có thể xoá AreaId cũ.
        x.AreaId = r.AreaId;

        await RefreshStatusAsync(x, ct);
        return await _db.SaveChangesAsync(ct) > 0;
    }

    public async Task<bool> DeleteRestaurantTableAsync(int id, CancellationToken ct = default)
    {
        // Serializable để kiểm tra "bàn có đơn mở" và soft-delete là một khối, tránh
        // một đơn vừa được tạo chen giữa lúc kiểm tra và lúc xoá.
        await using var tx = await _db.Database.BeginTransactionAsync(ct);

        var x = await _db.RestaurantTables.FirstOrDefaultAsync(t => t.TableId == id, ct);
        if (x is null) return false;

        if (await HasOpenOrderAsync(id, ct))
            throw new InvalidOperationException("Table has an open order and cannot be deleted");

        x.IsActive = false;
        x.Status = RestaurantTableStatuses.Maintenance;
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<bool> SetMaintenanceAsync(int id, bool enabled, CancellationToken ct = default)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(ct);

        var x = await _db.RestaurantTables.FirstOrDefaultAsync(t => t.TableId == id, ct);
        if (x is null) return false;

        // Ngừng phục vụ bàn đang có đơn mở sẽ làm đơn mất bàn hợp lệ.
        if (enabled && await HasOpenOrderAsync(id, ct))
            throw new InvalidOperationException("Table has an open order and cannot be put in maintenance");

        if (enabled)
        {
            // Bảo trì là trạng thái vận hành, KHÔNG phải soft-delete: bàn vẫn active
            // và vẫn hiển thị trên frontend với nhãn "Bảo trì".
            x.Status = RestaurantTableStatuses.Maintenance;
        }
        else
        {
            // Đây cũng là thao tác khôi phục bàn đã soft-delete.
            x.IsActive = true;
            x.Status = RestaurantTableStatuses.Available;
            await RefreshStatusAsync(x, ct);
        }

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// Tính lại trạng thái bàn. Được gọi như hệ quả phụ SAU khi transaction chính đã commit
    /// (payment/order), nên xung đột <c>RowVersion</c> ở đây không được làm hỏng kết quả nghiệp vụ:
    /// thử lại trên dữ liệu mới thay vì ném 409.
    /// </summary>
    public async Task RefreshStatusForTableAsync(int id, CancellationToken ct = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            var x = await _db.RestaurantTables.FindAsync([id], ct);
            if (x is null) return;
            await RefreshStatusAsync(x, ct);

            try
            {
                await _db.SaveChangesAsync(ct);
                return;
            }
            catch (ConcurrencyConflictException) when (attempt < 2)
            {
                // Bỏ bản ghi cũ để lần sau đọc lại trạng thái mới nhất.
                _db.Entry(x).State = EntityState.Detached;
            }
        }
    }

    private async Task SaveRefreshedStatusAsync(RestaurantTable x, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            await RefreshStatusAsync(x, ct);
            try
            {
                await _db.SaveChangesAsync(ct);
                return;
            }
            catch (ConcurrencyConflictException) when (attempt < 2)
            {
                await _db.Entry(x).ReloadAsync(ct);
            }
        }
    }

    private async Task RefreshStatusAsync(RestaurantTable x, CancellationToken ct)
    {
        // Bàn đã soft-delete hoặc đang bảo trì chủ động: giữ nguyên Maintenance.
        // Khi kết thúc bảo trì, SetMaintenanceAsync đặt Status=Available trước khi gọi hàm này.
        if (!x.IsActive || IsMaintenance(x.Status))
        {
            x.Status = RestaurantTableStatuses.Maintenance;
            return;
        }

        var occupied = (await LoadOccupiedTableIdsAsync([x.TableId], ct)).Contains(x.TableId);
        if (occupied)
        {
            x.Status = RestaurantTableStatuses.Occupied;
            return;
        }

        var hasReservation = (await LoadActiveReservationsByTableAsync([x.TableId], ct)).ContainsKey(x.TableId);
        x.Status = hasReservation ? RestaurantTableStatuses.Reserved : RestaurantTableStatuses.Available;
    }

    private Task<bool> HasActiveTableNumberAsync(
        string tableNumber,
        int? excludeTableId,
        CancellationToken ct) =>
        _db.RestaurantTables.AnyAsync(
            x => x.TableNumber == tableNumber
                 && x.IsActive
                 && (!excludeTableId.HasValue || x.TableId != excludeTableId.Value),
            ct);

    /// <summary>
    /// Bàn chỉ được trả về trạng thái trống sau khi đơn đã <c>Paid</c> hoặc <c>Cancelled</c>.
    /// <c>Completed</c> chỉ là bếp/khách đã xong món, chưa thu tiền nên bàn vẫn đang sử dụng.
    /// </summary>
    private Task<bool> HasOpenOrderAsync(int tableId, CancellationToken ct) =>
        _db.Orders.AnyAsync(
            o => o.TableId == tableId
                 && o.Status != OrderStatuses.Paid
                 && o.Status != OrderStatuses.Cancelled,
            ct);

    /// <summary>
    /// Trả về các bàn đang có đơn mở trong MỘT truy vấn. Dùng chung cho danh sách (tránh N+1)
    /// và cho từng bàn. Đơn <c>Completed</c> vẫn tính là mở cho tới khi <c>Paid</c>.
    /// </summary>
    private async Task<HashSet<int>> LoadOccupiedTableIdsAsync(
        IReadOnlyCollection<int> tableIds,
        CancellationToken ct)
    {
        if (tableIds.Count == 0)
        {
            return [];
        }

        var occupied = await _db.Orders.AsNoTracking()
            .Where(o => tableIds.Contains(o.TableId)
                        && o.Status != OrderStatuses.Paid
                        && o.Status != OrderStatuses.Cancelled)
            .Select(o => o.TableId)
            .Distinct()
            .ToListAsync(ct);

        return occupied.ToHashSet();
    }

    private async Task EnsureAreaExistsAsync(
        int areaId,
        bool requireActive,
        CancellationToken ct)
    {
        var query = _db.TableAreas.AsNoTracking().Where(x => x.AreaId == areaId);
        if (requireActive)
        {
            query = query.Where(x => x.IsActive);
        }

        if (!await query.AnyAsync(ct))
        {
            throw new ArgumentException(requireActive
                ? "Table area not found or inactive"
                : "Table area not found");
        }
    }

    private async Task<Dictionary<int, TableReservation>> LoadActiveReservationsByTableAsync(
        IReadOnlyCollection<int> tableIds,
        CancellationToken ct)
    {
        if (tableIds.Count == 0)
        {
            return [];
        }

        var windowEnd = DateTime.UtcNow.AddHours(2);
        var reservations = await _db.TableReservations.AsNoTracking()
            .Where(r => tableIds.Contains(r.TableId)
                        && (r.Status == TableReservationStatuses.Pending
                            || r.Status == TableReservationStatuses.Confirmed)
                        && r.ReservedFrom <= windowEnd)
            .OrderBy(r => r.ReservedFrom)
            .ToListAsync(ct);

        var result = new Dictionary<int, TableReservation>();
        foreach (var r in reservations)
        {
            result.TryAdd(r.TableId, r);
        }
        return result;
    }

    private static ActiveReservationDto MapActiveReservation(TableReservation r, DateTime nowUtc)
    {
        var deadline = r.ReservedTo == default ? r.ReservedFrom : r.ReservedTo;
        return new ActiveReservationDto
        {
            ReservationId = r.ReservationId,
            CustomerName = r.CustomerName,
            CustomerPhone = r.CustomerPhone,
            PartySize = r.PartySize,
            ReservedFrom = r.ReservedFrom,
            ReservedTo = r.ReservedTo,
            Status = r.Status,
            DepositStatus = r.DepositStatus,
            DepositAmount = r.DepositAmount,
            IsOverdue = nowUtc > deadline
        };
    }

    private static string ResolveStatus(RestaurantTable x, bool occupied, bool reserved) =>
        !x.IsActive || IsMaintenance(x.Status)
            ? RestaurantTableStatuses.Maintenance
            : occupied
                ? RestaurantTableStatuses.Occupied
                : reserved
                    ? RestaurantTableStatuses.Reserved
                    : RestaurantTableStatuses.Available;

    private static bool IsMaintenance(string? status) =>
        string.Equals(status, RestaurantTableStatuses.Maintenance, StringComparison.OrdinalIgnoreCase);

    public async Task<string?> RegenerateQrTokenAsync(int id, CancellationToken ct = default)
    {
        var x = await _db.RestaurantTables.FirstOrDefaultAsync(t => t.TableId == id, ct);
        if (x is null) return null;

        x.QrToken = GenerateQrToken();
        await _db.SaveChangesAsync(ct);
        return x.QrToken;
    }

    public async Task<List<RestaurantTableDto>> BulkCreateTablesAsync(
        BulkCreateTablesRequest request,
        CancellationToken ct = default)
    {
        if (request.Capacity <= 0)
            throw new ArgumentException("Capacity must be positive");

        if (request.StartNumber <= 0 || request.EndNumber < request.StartNumber)
            throw new ArgumentException("Invalid table number range");

        if (request.EndNumber - request.StartNumber + 1 > 100)
            throw new ArgumentException("Cannot create more than 100 tables at once");

        if (request.AreaId.HasValue)
        {
            await EnsureAreaExistsAsync(request.AreaId.Value, requireActive: true, ct);
        }

        var prefix = request.Prefix?.Trim() ?? string.Empty;
        var numbers = Enumerable.Range(request.StartNumber, request.EndNumber - request.StartNumber + 1)
            .Select(n => $"{prefix}{n}")
            .ToList();

        var existing = await _db.RestaurantTables.AsNoTracking()
            .Where(t => t.IsActive && numbers.Contains(t.TableNumber))
            .Select(t => t.TableNumber)
            .ToListAsync(ct);

        if (existing.Count > 0)
            throw new InvalidOperationException($"Table number already exists: {string.Join(", ", existing)}");

        var areaName = request.AreaId.HasValue
            ? await _db.TableAreas.AsNoTracking()
                .Where(a => a.AreaId == request.AreaId.Value)
                .Select(a => a.AreaName)
                .FirstOrDefaultAsync(ct) ?? string.Empty
            : string.Empty;

        var tables = numbers.Select(num => new RestaurantTable
        {
            TableNumber = num,
            Capacity = request.Capacity,
            AreaId = request.AreaId,
            IsActive = true,
            Status = RestaurantTableStatuses.Available,
            QrToken = GenerateQrToken()
        }).ToList();

        await _db.RestaurantTables.AddRangeAsync(tables, ct);
        await _db.SaveChangesAsync(ct);

        return tables.Select(t =>
        {
            var dto = Map(t);
            dto.AreaName = areaName;
            return dto;
        }).ToList();
    }

    private static string GenerateQrToken() => Guid.NewGuid().ToString("N");

    private static RestaurantTableDto Map(RestaurantTable x) => new()
    {
        TableId = x.TableId,
        TableNumber = x.TableNumber,
        Capacity = x.Capacity,
        Status = x.Status,
        AreaId = x.AreaId,
        AreaName = x.Area?.AreaName ?? string.Empty,
        IsActive = x.IsActive,
        QrToken = x.QrToken
    };
}
