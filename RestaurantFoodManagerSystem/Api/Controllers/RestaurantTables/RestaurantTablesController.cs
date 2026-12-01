using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/restaurant-tables")]
public class RestaurantTablesController : ControllerBase
{
    private readonly RestaurantTableService _restaurantTableService;

    public RestaurantTablesController(
        RestaurantTableService restaurantTableService)
    {
        _restaurantTableService = restaurantTableService;
    }

    [Authorize(Policy = AuthPolicies.PosOrCashier)]
    [HttpGet("paged")]
    public Task<object> Page(CancellationToken ct, [FromQuery] int page = 1, [FromQuery] int pageSize = 10,
        [FromQuery] string? search = null, [FromQuery] bool? active = null,
        [FromQuery] int? tableId = null, [FromQuery] string? area = null, [FromQuery] string? status = null)
    {
        if (User?.Identity?.IsAuthenticated == true && !User.IsInRole(AuthPolicies.Roles.Admin))
        {
            active = true;
            if (string.Equals(status?.Trim(), "deleted", StringComparison.OrdinalIgnoreCase)
                || string.Equals(status?.Trim(), "all", StringComparison.OrdinalIgnoreCase))
            {
                status = "active";
            }
        }
        return _restaurantTableService.GetPageAsync(page, pageSize, search, active, tableId, area, status, ct);
    }

    // GET: /api/restaurant-tables
    [Authorize(Policy = AuthPolicies.PosOrCashier)]
    [HttpGet]
    public async Task<IActionResult> GetAll(CancellationToken ct = default)
    {
        var tables = await _restaurantTableService
            .GetAllRestaurantTablesAsync(ct);

        return Ok(tables);
    }

    // GET: /api/restaurant-tables/5
    // Bếp cũng cần đọc số bàn trên phiếu; danh sách vẫn giới hạn cho POS/thu ngân.
    [Authorize(Policy = AuthPolicies.PosKitchenRead)]
    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id, CancellationToken ct = default)
    {
        var table = await _restaurantTableService
            .GetRestaurantTableByIdAsync(id, ct);
        return table is null ? NotFound() : Ok(table);
    }

    // POST: /api/restaurant-tables
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    [HttpPost]
    public async Task<IActionResult> Create(
        [FromBody] RestaurantTableDto dto,
        CancellationToken ct = default)
    {
        if (dto == null)
        {
            return BadRequest(new
            {
                message = "Invalid restaurant table data"
            });
        }

        var created = await _restaurantTableService.AddRestaurantTableAsync(dto, ct);

        return Ok(new
        {
            message = "Restaurant table created successfully", data = created
        });
    }

    // PUT: /api/restaurant-tables/5
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(
        int id,
        [FromBody] RestaurantTableDto dto,
        CancellationToken ct = default)
    {
        var result = await _restaurantTableService
            .UpdateRestaurantTableAsync(id, dto, ct);

        if (!result)
        {
            return NotFound(new
            {
                message = "Restaurant table not found"
            });
        }

        return Ok(new
        {
            message = "Restaurant table updated successfully"
        });
    }

    // DELETE: /api/restaurant-tables/5
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct = default)
    {
        var result = await _restaurantTableService
            .DeleteRestaurantTableAsync(id, ct);

        if (!result)
        {
            return NotFound(new
            {
                message = "Restaurant table not found"
            });
        }

        return Ok(new
        {
            message = "Restaurant table deleted successfully"
        });
    }

    // Status is calculated by the system. This endpoint only marks/unmarks maintenance.
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    [HttpPatch("{id:int}/maintenance")]
    public async Task<IActionResult> Maintenance(int id, [FromQuery] bool enabled, CancellationToken ct = default) =>
        await _restaurantTableService.SetMaintenanceAsync(id, enabled, ct) ? NoContent() : NotFound();

    // POST: /api/restaurant-tables/{id}/qr-token
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    [HttpPost("{id:int}/qr-token")]
    public async Task<IActionResult> RegenerateQrToken(int id, CancellationToken ct = default)
    {
        var token = await _restaurantTableService.RegenerateQrTokenAsync(id, ct);
        return token is null
            ? NotFound(new { message = "Restaurant table not found" })
            : Ok(new { tableId = id, qrToken = token });
    }

    // POST: /api/restaurant-tables/bulk
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    [HttpPost("bulk")]
    public async Task<IActionResult> BulkCreate(
        [FromBody] BulkCreateTablesRequest request,
        CancellationToken ct = default)
    {
        var created = await _restaurantTableService.BulkCreateTablesAsync(request, ct);
        return Ok(new
        {
            message = $"Created {created.Count} restaurant tables successfully",
            data = created
        });
    }
}
