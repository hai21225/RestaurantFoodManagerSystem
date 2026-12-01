using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using RestaurantFoodManagerSystem.Infrastructure.Persistence;

public class UserService
{
    private readonly AppDbContext _db;
    private readonly IMemoryCache? _cache;

    public UserService(AppDbContext db, IMemoryCache? cache = null)
    {
        _db = db;
        _cache = cache;
    }

    public async Task<UserDto?> FindUserByUsernameAsync(string username, CancellationToken ct = default)
    {
        var normalizedUsername = username?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalizedUsername))
        {
            return null;
        }

        var user = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.UserName == normalizedUsername, ct);

        return user is null ? null : ToDto(user);
    }

    /// <summary>
    /// Tìm user để đăng nhập bằng username <b>hoặc</b> email (không phân biệt hoa/thường).
    /// Dùng riêng cho luồng login; các luồng kiểm tra trùng username vẫn dùng
    /// <see cref="FindUserByUsernameAsync"/> để không đổi quy tắc đăng ký.
    /// </summary>
    public async Task<UserDto?> FindUserByLoginAsync(string identifier, CancellationToken ct = default)
    {
        var normalized = identifier?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return null;
        }

        // ToLowerInvariant để không phụ thuộc culture của host (ví dụ locale Thổ Nhĩ Kỳ).
        var lowered = normalized.ToLowerInvariant();

        var user = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(
                u => u.UserName.ToLower() == lowered || u.UserEmail.ToLower() == lowered,
                ct);

        return user is null ? null : ToDto(user);
    }

    private static UserDto ToDto(Users user)
    {
        return new UserDto
        {
            UserId = user.Id,
            UserName = user.UserName,
            Email = user.UserEmail,
            Password = user.UserPassword,
            FullName = user.UserFullName,
            Phone = user.UserPhone,
            IsActive = user.IsActive,
            TokenVersion = user.TokenVersion,
            CreatedAt = user.CreatedAt,
            UpdatedAt = user.UpdatedAt
        };
    }

    /// <summary>
    /// Danh sách nhân viên/khách hàng kèm tên role (GĐ6/A2, V2) — phục vụ <c>GET /api/users</c>.
    /// Đọc 3 bảng rồi ghép trong bộ nhớ để tránh N+1.
    /// </summary>
    public async Task<object> GetPageAsync(int page, int pageSize, string? userType, string? role,
        bool? isActive, string? search, CancellationToken ct = default)
    {
        var skip = Paging.ResolveSkip(page, pageSize);
        if (userType is not (null or "all" or "staff" or "customer")) throw new ArgumentException("Loại tài khoản không hợp lệ.");
        var links = from ur in _db.UserRoles.AsNoTracking()
                    join r in _db.Roles.AsNoTracking() on ur.RoleId equals r.RoleId
                    select new { ur.UserId, r.RoleName };
        var query = _db.Users.AsNoTracking();
        if (userType == "customer") query = query.Where(u => links.Any(r => r.UserId == u.Id && r.RoleName == "Customer"));
        if (userType == "staff") query = query.Where(u => !links.Any(r => r.UserId == u.Id && r.RoleName == "Customer"));
        var summaryTotal = await query.CountAsync(ct);
        var summaryActive = await query.CountAsync(u => u.IsActive, ct);
        var adminIds = await _db.Users.AsNoTracking().Where(u => u.IsActive && links.Any(r => r.UserId == u.Id && r.RoleName == "Admin")).Select(u => u.Id).ToListAsync(ct);
        if (isActive.HasValue) query = query.Where(u => u.IsActive == isActive.Value);
        if (role == "none") query = query.Where(u => !links.Any(r => r.UserId == u.Id));
        else if (!string.IsNullOrWhiteSpace(role)) query = query.Where(u => links.Any(r => r.UserId == u.Id && r.RoleName == role));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(u => (u.UserName ?? "").ToLower().Contains(term) || (u.UserFullName ?? "").ToLower().Contains(term)
                || (u.UserEmail ?? "").ToLower().Contains(term) || (u.UserPhone ?? "").ToLower().Contains(term));
        }
        var total = await query.CountAsync(ct);
        var users = await query.OrderBy(u => u.Id).Skip(skip).Take(pageSize).ToListAsync(ct);
        var ids = users.Select(u => u.Id).ToList();
        var pageRoles = await links.Where(r => ids.Contains(r.UserId)).ToListAsync(ct);
        var items = users.Select(u => new UserListItemResponse {
            UserId = u.Id, UserName = u.UserName ?? "", FullName = u.UserFullName ?? "", Email = u.UserEmail ?? "",
            Phone = u.UserPhone ?? "", IsActive = u.IsActive,
            Roles = pageRoles.Where(r => r.UserId == u.Id).Select(r => r.RoleName).OrderBy(r => r).ToList()
        }).ToList();
        return new { page, pageSize, total, items, activeAdminIds = adminIds,
            summary = new { total = summaryTotal, active = summaryActive, inactive = summaryTotal - summaryActive, activeAdmins = adminIds.Count } };
    }

    public Task<List<UserListItemResponse>> GetAllWithRolesAsync(CancellationToken ct = default) =>
        GetAllWithRolesAsync(null, null, null, null, ct);

    public async Task<List<UserListItemResponse>> GetAllWithRolesAsync(
        string? userType,
        string? role,
        bool? isActive,
        string? search,
        CancellationToken ct = default)
    {
        var query = _db.Users.AsNoTracking();
        if (isActive.HasValue)
        {
            query = query.Where(u => u.IsActive == isActive.Value);
        }

        var users = await query
            .OrderBy(u => u.Id)
            .ToListAsync(ct);

        var roleLinks = await (from ur in _db.UserRoles.AsNoTracking()
                               join r in _db.Roles.AsNoTracking() on ur.RoleId equals r.RoleId
                               select new { ur.UserId, r.RoleName })
            .ToListAsync(ct);

        var rolesByUser = roleLinks
            .GroupBy(x => x.UserId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => x.RoleName).OrderBy(name => name).ToList());

        var normalizedType = userType?.Trim();
        var normalizedRole = role?.Trim();
        var normalizedSearch = search?.Trim();

        IEnumerable<UserListItemResponse> items = users.Select(u => new UserListItemResponse
        {
            UserId = u.Id,
            UserName = u.UserName ?? string.Empty,
            FullName = u.UserFullName ?? string.Empty,
            Email = u.UserEmail ?? string.Empty,
            Phone = u.UserPhone ?? string.Empty,
            IsActive = u.IsActive,
            Roles = rolesByUser.TryGetValue(u.Id, out var roles) ? roles : []
        });

        if (string.Equals(normalizedType, "customer", StringComparison.OrdinalIgnoreCase))
        {
            items = items.Where(x => x.Roles.Contains(AuthPolicies.Roles.Customer, StringComparer.OrdinalIgnoreCase));
        }
        else if (string.Equals(normalizedType, "staff", StringComparison.OrdinalIgnoreCase))
        {
            items = items.Where(x => !x.Roles.Contains(AuthPolicies.Roles.Customer, StringComparer.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(normalizedRole))
        {
            items = items.Where(x => x.Roles.Contains(normalizedRole, StringComparer.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(normalizedSearch))
        {
            items = items.Where(x =>
                x.UserName.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase) ||
                x.FullName.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase) ||
                x.Email.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase) ||
                x.Phone.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase));
        }

        return items.ToList();
    }

    public async Task<CustomerSummaryResponse?> GetCustomerSummaryAsync(int userId, CancellationToken ct = default)
    {
        if (!await _db.Users.AsNoTracking().AnyAsync(u => u.Id == userId, ct))
        {
            return null;
        }

        var orderCount = await _db.Orders.AsNoTracking()
            .CountAsync(o => o.CustomerUserId == userId && o.Status != OrderStatuses.Cancelled, ct);

        var totalSpent = await _db.Orders.AsNoTracking()
            .Where(o => o.CustomerUserId == userId && o.Status == OrderStatuses.Paid)
            .SumAsync(o => (decimal?)o.TotalAmount, ct) ?? 0m;

        var reservationCount = await _db.TableReservations.AsNoTracking()
            .CountAsync(r => r.CustomerUserId == userId, ct);

        return new CustomerSummaryResponse
        {
            UserId = userId,
            OrderCount = orderCount,
            TotalSpent = totalSpent,
            ReservationCount = reservationCount
        };
    }

    /// <summary>
    /// Hồ sơ của một user kèm role (P4) — dùng cho <c>GET /api/users/me</c>.
    /// Trả <c>null</c> khi không tìm thấy user (controller đổi thành 404).
    /// </summary>
    public async Task<UserProfileResponse?> GetProfileAsync(int userId, CancellationToken ct = default)
    {
        var user = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, ct);

        if (user is null)
        {
            return null;
        }

        var roles = await UserRoleService.QueryRoleNamesByUserIdAsync(_db, userId, ct);

        return new UserProfileResponse
        {
            UserId = user.Id,
            UserName = user.UserName ?? string.Empty,
            FullName = user.UserFullName ?? string.Empty,
            Email = user.UserEmail ?? string.Empty,
            Phone = user.UserPhone ?? string.Empty,
            IsActive = user.IsActive,
            Roles = roles,
            CreatedAt = user.CreatedAt,
            UpdatedAt = user.UpdatedAt
        };
    }

    /// <summary>
    /// Cập nhật hồ sơ tự phục vụ (P4) — chỉ sửa fullName/email/phone, không đụng role hay
    /// trạng thái tài khoản. Email vẫn là định danh nên phải duy nhất (không phân biệt hoa/thường).
    /// </summary>
    /// <exception cref="KeyNotFoundException">Không tìm thấy user.</exception>
    /// <exception cref="ArgumentException">Dữ liệu không hợp lệ.</exception>
    /// <exception cref="InvalidOperationException">Email đã thuộc user khác.</exception>
    public Task<UserProfileResponse> UpdateProfileAsync(
        int userId,
        UpdateProfileRequest request,
        CancellationToken ct = default) =>
        UpdateContactAsync(userId, request.FullName, request.Email, request.Phone, ct);

    /// <summary>
    /// Admin sửa hồ sơ nhân viên (Batch A) — cùng phạm vi field với hồ sơ tự phục vụ,
    /// không đổi được username/role/trạng thái qua endpoint này.
    /// </summary>
    public Task<UserProfileResponse> UpdateUserAsync(
        int userId,
        UpdateUserRequest request,
        CancellationToken ct = default) =>
        UpdateContactAsync(userId, request.FullName, request.Email, request.Phone, ct);

    /// <summary>
    /// Admin khoá/mở tài khoản nhân viên (Batch A). Chặn tự khoá chính mình và chặn khoá
    /// Admin đang hoạt động cuối cùng để không tự biến hệ thống thành không còn người quản trị.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Không tìm thấy user.</exception>
    /// <exception cref="InvalidOperationException">Vi phạm quy tắc an toàn.</exception>
    public async Task<UserProfileResponse> SetActiveAsync(
        int userId,
        bool isActive,
        int? actingUserId,
        CancellationToken ct = default)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct)
            ?? throw new KeyNotFoundException("User not found");

        // Idempotent: gửi lại đúng trạng thái hiện tại không phải lỗi.
        if (user.IsActive != isActive)
        {
            if (!isActive)
            {
                if (actingUserId == userId)
                {
                    throw new InvalidOperationException("You cannot lock your own account");
                }

                if (await HasRoleAsync(userId, AuthPolicies.Roles.Admin, ct)
                    && !await HasAnotherActiveAdminAsync(userId, ct))
                {
                    throw new InvalidOperationException("Cannot lock the last active Admin account");
                }
            }

            user.IsActive = isActive;
            user.TokenVersion++;
            user.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            _cache?.Remove($"auth:user:{user.Id}");
        }

        return await GetProfileAsync(userId, ct)
            ?? throw new InvalidOperationException("User not found after update");
    }

    /// <summary>
    /// Phần tải user + validate + ghi dùng chung cho tự sửa hồ sơ và Admin sửa hồ sơ nhân viên.
    /// </summary>
    private async Task<UserProfileResponse> UpdateContactAsync(
        int userId,
        string? rawFullName,
        string? rawEmail,
        string? rawPhone,
        CancellationToken ct)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct)
            ?? throw new KeyNotFoundException("User not found");

        var fullName = rawFullName?.Trim() ?? string.Empty;
        var email = rawEmail?.Trim() ?? string.Empty;
        var phone = rawPhone?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(fullName))
        {
            throw new ArgumentException("Full name is required");
        }

        if (fullName.Length > 150)
        {
            throw new ArgumentException("Full name must be at most 150 characters");
        }

        if (string.IsNullOrWhiteSpace(email))
        {
            throw new ArgumentException("Email is required");
        }

        if (email.Length > 150)
        {
            throw new ArgumentException("Email must be at most 150 characters");
        }

        if (!IsValidEmail(email))
        {
            throw new ArgumentException("Email format is invalid");
        }

        if (phone.Length > 20)
        {
            throw new ArgumentException("Phone must be at most 20 characters");
        }

        // LOWER() dịch được trên cả SQL Server lẫn SQLite ⇒ bắt trùng email không phân biệt hoa/thường
        // đúng như unique index của DB thật (collation mặc định không phân biệt hoa/thường).
        var normalizedEmail = email.ToLowerInvariant();
        var emailTaken = await _db.Users.AnyAsync(
            x => x.Id != user.Id && x.UserEmail.ToLower() == normalizedEmail,
            ct);

        if (emailTaken)
        {
            throw new InvalidOperationException("Email already exists");
        }

        user.UserFullName = fullName;
        user.UserEmail = email;
        user.UserPhone = phone;
        user.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        return await GetProfileAsync(userId, ct)
            ?? throw new InvalidOperationException("User not found after update");
    }

    private Task<bool> HasRoleAsync(int userId, string roleName, CancellationToken ct) =>
        (from ur in _db.UserRoles
         join r in _db.Roles on ur.RoleId equals r.RoleId
         where ur.UserId == userId && r.RoleName == roleName
         select ur.UserId)
        .AnyAsync(ct);

    public Task<bool> HasAnotherActiveAdminAsync(int excludeUserId, CancellationToken ct = default) =>
        (from ur in _db.UserRoles
         join r in _db.Roles on ur.RoleId equals r.RoleId
         join u in _db.Users on ur.UserId equals u.Id
         where r.RoleName == AuthPolicies.Roles.Admin
            && ur.UserId != excludeUserId
            && u.IsActive
         select ur.UserId)
        .AnyAsync(ct);

    public static bool IsValidEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        var trimmed = email.Trim();

        // Chỉ nhận địa chỉ trần (không nhận dạng "Tên <email>") và không chứa khoảng trắng.
        return MailAddress.TryCreate(trimmed, out var address)
               && string.Equals(address.Address, trimmed, StringComparison.OrdinalIgnoreCase)
               && !trimmed.Any(char.IsWhiteSpace);
    }

    public async Task<bool> AddUserAsync(UserDto userdto, CancellationToken ct = default)
    {
        var username = userdto.UserName?.Trim();
        var email = userdto.Email?.Trim();
        var fullName = userdto.FullName?.Trim() ?? string.Empty;
        var phone = userdto.Phone?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(email))
        {
            throw new ArgumentException("Username and email are required");
        }

        // Độ dài phải khớp cột DB; thiếu kiểm tra sẽ sinh DbUpdateException ("truncated") khi lưu.
        if (username.Length > 100)
        {
            throw new ArgumentException("Username must be at most 100 characters");
        }

        if (email.Length > 150)
        {
            throw new ArgumentException("Email must be at most 150 characters");
        }

        if (!IsValidEmail(email))
        {
            throw new ArgumentException("Email format is invalid");
        }

        if (fullName.Length > 150)
        {
            throw new ArgumentException("Full name must be at most 150 characters");
        }

        if (phone.Length > 20)
        {
            throw new ArgumentException("Phone must be at most 20 characters");
        }

        if (await _db.Users.AnyAsync(x => x.UserName == username, ct))
        {
            throw new InvalidOperationException("Username already exists");
        }

        // LOWER() dịch được trên SQL Server lẫn SQLite ⇒ bắt trùng email không phân biệt
        // hoa/thường, khớp unique index của DB thật.
        var normalizedEmail = email.ToLowerInvariant();
        if (await _db.Users.AnyAsync(x => x.UserEmail.ToLower() == normalizedEmail, ct))
        {
            throw new InvalidOperationException("Email already exists");
        }

        var user = new Users
        {
            UserName = username,
            UserPassword = userdto.Password ?? "",
            UserFullName = fullName,
            UserEmail = email,
            UserPhone = phone,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        await _db.Users.AddAsync(user, ct);
        return await _db.SaveChangesAsync(ct) > 0;

    }
}
