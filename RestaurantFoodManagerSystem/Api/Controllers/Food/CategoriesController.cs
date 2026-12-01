using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/categories")]
public class CategoriesController : ControllerBase
{
    private readonly CategoryService _categoryService;

    public CategoriesController(CategoryService categoryService)
    {
        _categoryService = categoryService;
    }


    // ===================================================
    // GET /api/categories
    //
    // GET /api/categories?name=drink
    // ===================================================

    private bool CanViewInactive =>
        (User.Identity?.IsAuthenticated ?? false) &&
        (User.IsInRole(AuthPolicies.Roles.Admin) || User.IsInRole(AuthPolicies.Roles.WarehouseManager));

    [Authorize(Policy = AuthPolicies.WarehouseDesk)]
    [HttpGet("paged")]
    public Task<object> Page(CancellationToken ct, [FromQuery] int page = 1, [FromQuery] int pageSize = 10,
        [FromQuery] string? search = null, [FromQuery] bool? active = null) =>
        _categoryService.GetPageAsync(page, pageSize, search, active, ct);

    [AllowAnonymous]
    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] string? name,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            var categories =
                await _categoryService
                    .GetCategoriesByNameAsync(name, CanViewInactive, ct);

            return Ok(categories);
        }

        var result =
            await _categoryService
                .GetAllCategoriesAsync(CanViewInactive, ct);

        return Ok(result);
    }


    // ===================================================
    // GET /api/categories/5
    // ===================================================

    [AllowAnonymous]
    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id, CancellationToken ct = default)
    {
        // Không tồn tại ⇒ service ném KeyNotFoundException ⇒ 404 (ApiExceptionFilter).
        var category =
            await _categoryService
                .GetCategoryByIdAsync(id, ct);

        if (!category.IsActive && !CanViewInactive)
        {
            return NotFound(new { message = "Category not found" });
        }

        return Ok(category);
    }


    // ===================================================
    // POST /api/categories
    // ===================================================

    [Authorize(Policy = AuthPolicies.WarehouseDesk)]
    [HttpPost]
    public async Task<IActionResult> Create(
        [FromBody] CategoryDTO dto,
        CancellationToken ct = default)
    {
        var result =
            await _categoryService
                .CreateCategoryAsync(dto, ct);

        if (!result)
        {
            return BadRequest(new
            {
                message = "Failed to create category"
            });
        }

        return Ok(new
        {
            message = "Category created successfully"
        });
    }


    // ===================================================
    // PUT /api/categories/5
    // ===================================================

    [Authorize(Policy = AuthPolicies.WarehouseDesk)]
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(
        int id,
        [FromBody] CategoryDTO dto,
        CancellationToken ct = default)
    {
        // ID lấy từ URL, không tin ID client gửi trong body
        dto.Id = id;

        var result =
            await _categoryService
                .UpdateCategoryAsync(dto, ct);

        if (!result)
        {
            return NotFound(new
            {
                message = "Category not found"
            });
        }

        return Ok(new
        {
            message = "Category updated successfully"
        });
    }


    // ===================================================
    // PATCH /api/categories/5/active
    // ===================================================

    [Authorize(Policy = AuthPolicies.WarehouseDesk)]
    [HttpPatch("{id:int}/active")]
    public async Task<IActionResult> SetActive(
        int id,
        [FromBody] UpdateActiveRequest request,
        CancellationToken ct = default)
    {
        var result = await _categoryService
            .SetActiveAsync(id, request.IsActive, ct);

        if (!result)
        {
            return NotFound(new
            {
                message = "Category not found"
            });
        }

        return Ok(new
        {
            message = "Category active status updated successfully"
        });
    }


    // ===================================================
    // DELETE /api/categories/5
    // ===================================================

    [Authorize(Policy = AuthPolicies.WarehouseDesk)]
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct = default)
    {
        var result = await _categoryService
            .DeleteCategoryAsync(id, ct);

        if (!result)
        {
            return NotFound(new
            {
                message = "Category not found"
            });
        }

        return Ok(new
        {
            message = "Category deleted successfully"
        });
    }
}
