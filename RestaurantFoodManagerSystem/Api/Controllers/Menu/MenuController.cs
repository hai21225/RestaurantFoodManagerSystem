using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

[ApiController, Route("api/menu")]
[AllowAnonymous]
public sealed class MenuController : ControllerBase
{
    [HttpGet("paged")]
    public Task<object> Page([FromServices] MenuService service, int page = 1, int pageSize = 10, int? categoryId = null,
        int? foodId = null, string? search = null, CancellationToken ct = default) => service.GetPageAsync(page, pageSize, categoryId, foodId, search, ct);

    [HttpGet]
    public Task<object> Get([FromServices] MenuService service, CancellationToken ct) => service.GetMenuAsync(ct);
}
