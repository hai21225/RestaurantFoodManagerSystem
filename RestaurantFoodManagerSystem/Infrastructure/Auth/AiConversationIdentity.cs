using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using RestaurantFoodManagerSystem.Application.Services.Ai;
using RestaurantFoodManagerSystem.Infrastructure.Persistence;

namespace RestaurantFoodManagerSystem.Infrastructure.Auth;

public sealed class AiConversationIdentity(AppDbContext db, ICurrentUser currentUser, IHttpContextAccessor accessor)
{
    public const string CookieName = "restaurant.aiGuest";

    public async Task<AiConversationActor> ResolveAsync(bool createGuest, CancellationToken ct)
    {
        var http = accessor.HttpContext ?? throw new InvalidOperationException("Không có HTTP context.");
        if (http.Request.Headers.ContainsKey("Authorization") && http.User.Identity?.IsAuthenticated != true)
            throw new BadHttpRequestException("Phiên đăng nhập không hợp lệ.", StatusCodes.Status401Unauthorized);
        if (http.User.Identity?.IsAuthenticated == true && currentUser.UserId is int userId)
            return new(userId, null, http.User.IsInRole("Admin"));

        var token = http.Request.Cookies[CookieName];
        if (!string.IsNullOrEmpty(token) && token.Length <= 128)
        {
            var hash = Hash(token);
            var session = await db.AiGuestSessions.AsNoTracking().SingleOrDefaultAsync(x => x.TokenHash == hash && x.ExpiresAtUtc > DateTime.UtcNow, ct);
            if (session != null) return new(null, session.Id);
        }
        if (!createGuest) throw new BadHttpRequestException("Phiên khách đã hết hạn. Vui lòng bắt đầu phiên chat mới.", StatusCodes.Status401Unauthorized);
        var rawToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var now = DateTime.UtcNow;
        var guest = new AiGuestSession { Id = Guid.NewGuid(), TokenHash = Hash(rawToken), CreatedAtUtc = now, ExpiresAtUtc = now.AddHours(24) };
        db.AiGuestSessions.Add(guest);
        await db.SaveChangesAsync(ct);
        http.Response.Cookies.Append(CookieName, rawToken, new CookieOptions { HttpOnly = true,
            Secure = http.Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/api/ai", Expires = guest.ExpiresAtUtc });
        return new(null, guest.Id);
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
