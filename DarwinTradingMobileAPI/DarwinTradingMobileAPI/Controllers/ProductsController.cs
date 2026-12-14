using DarwinTradingMobileAPI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace DarwinTradingMobileAPI.Controllers;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public class ProductsController : AppControllerBase
{
    private readonly AuthService _service;
    private readonly ProductService _products;
    public ProductsController(AuthService service, ProductService products)
    {
        _service = service;
        _products = products;
    }

    public class ProductRequest
    {
        public string? Name { get; set; }
        public int CategoryId { get; set; }
        public string? Measurement { get; set; }
        /// <summary>Leave empty to have the system generate one.</summary>
        public string? Barcode { get; set; }
        /// <summary>Pieces, or kilos (3 decimals) for an item sold per kilo.</summary>
        public decimal LowStockThreshold { get; set; }
        /// <summary>"piece" or "kilo". Empty on edit = keep the current one.</summary>
        public string? Unit { get; set; }
        /// <summary>
        /// Pieces in a box (whole number, at least 2) when the item is also sold by the box; 0 = not sold by the box.
        /// Empty on edit = keep the current one (an older phone app sends none). Changing it clears the box price.
        /// </summary>
        public decimal? BoxSize { get; set; }
    }

    public class BoxPriceRequest
    {
        /// <summary>The box size the phone showed: if it changed meanwhile nothing is saved.</summary>
        public decimal ExpectedBoxSize { get; set; }
        /// <summary>The box price the phone showed (empty = not set): if it changed meanwhile nothing is saved.</summary>
        public decimal? ExpectedOld { get; set; }
        public decimal NewPrice { get; set; }
        /// <summary>For someone who is not an Admin: the approving Admin's login.</summary>
        public string? ApproverUsername { get; set; }
        public string? ApproverPassword { get; set; }
        /// <summary>The user said yes to a box price not higher than the cost of its pieces.</summary>
        public bool ConfirmedAtOrBelowCost { get; set; }
    }

    public class CategoryRequest
    {
        public string? Name { get; set; }
        public string? Description { get; set; }
    }

    // GET api/Products?search=&categoryId=&stock=all|low|out&page=1&pageSize=50
    [HttpGet]
    public IActionResult GetProducts(
        [FromQuery] string? search,
        [FromQuery] int? categoryId,
        [FromQuery] string? stock,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50)
    {
        if (!HasAccess("products")) return NoAccess();

        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var stockFilter = (stock ?? "all").Trim().ToLowerInvariant();
        if (stockFilter != "low" && stockFilter != "out")
        {
            stockFilter = "all";
        }

        return Ok(_service.GetProducts(
            search, categoryId, stockFilter, page, pageSize));
    }

    // GET api/Products/5
    [HttpGet("{id:int}")]
    public IActionResult GetProduct(int id)
    {
        if (!HasAccess("products")) return NoAccess();

        var product = _service.GetProduct(id);
        if (product == null)
        {
            return NotFound(new { message = "Product not found." });
        }

        return Ok(product);
    }

    // POST api/Products   { name, categoryId, measurement, barcode?, lowStockThreshold }
    [HttpPost]
    public IActionResult CreateProduct([FromBody] ProductRequest r)
    {
        if (!HasAccess("products")) return NoAccess();

        var outcome = _products.CreateProduct(
            r.Name, r.CategoryId, r.Measurement, r.Barcode,
            r.LowStockThreshold, CurrentUserId(), r.Unit, r.BoxSize);

        if (outcome.Result != ProductResult.Ok) return Fail(outcome);

        return Ok(_service.GetProduct(outcome.Id)?.Product);
    }

    // PUT api/Products/5
    [HttpPut("{id:int}")]
    public IActionResult UpdateProduct(int id, [FromBody] ProductRequest r)
    {
        if (!HasAccess("products")) return NoAccess();

        var outcome = _products.UpdateProduct(
            id, r.Name, r.CategoryId, r.Measurement, r.Barcode,
            r.LowStockThreshold, CurrentUserId(), r.Unit, r.BoxSize);

        if (outcome.Result != ProductResult.Ok) return Fail(outcome);

        return Ok(_service.GetProduct(id)?.Product);
    }

    // PUT api/Products/5/box-price   { expectedBoxSize, expectedOld, newPrice, approverUsername?, approverPassword?, confirmedAtOrBelowCost }
    // The same approval as a selling price change on the desktop: an Admin or the Superadmin, or an Admin's login.
    [HttpPut("{id:int}/box-price")]
    public IActionResult ChangeBoxPrice(int id, [FromBody] BoxPriceRequest r)
    {
        if (!HasAccess("products")) return NoAccess();

        // the price itself is checked under the row lock, against the box size and piece price stored now
        var approval = Approve(true, r.ApproverUsername, r.ApproverPassword, out var approver,
            "a box price change", "Inventory");
        if (approval != null) return approval;
        if (approver is null)
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                code = "APPROVAL_NEEDED",
                message = "An Admin or the Superadmin must approve this box price change."
            });

        var outcome = _products.ChangeBoxPrice(
            id, r.ExpectedBoxSize, r.ExpectedOld, r.NewPrice, r.ConfirmedAtOrBelowCost, CurrentUserId(), approver);

        return outcome.Result switch
        {
            BoxPriceResult.Ok => Ok(_service.GetProduct(id)?.Product),
            BoxPriceResult.NotFound => NotFound(new { message = outcome.Message }),
            BoxPriceResult.Changed => Conflict(new { code = "BOX_PRICE_CHANGED", message = outcome.Message }),
            BoxPriceResult.AtOrBelowCost => Conflict(new { code = "AT_OR_BELOW_COST", message = outcome.Message }),
            _ => BadRequest(new { message = outcome.Message })
        };
    }

    // GET api/Products/categories
    [HttpGet("categories")]
    public IActionResult GetCategories()
    {
        if (!HasAccess("products")) return NoAccess();

        return Ok(_service.GetCategories());
    }

    // POST api/Products/categories   { name, description? }
    [HttpPost("categories")]
    public IActionResult CreateCategory([FromBody] CategoryRequest r)
    {
        if (!HasAccess("products")) return NoAccess();

        var outcome = _products.CreateCategory(r.Name, r.Description, CurrentUserId());

        if (outcome.Result != ProductResult.Ok)
            return Fail(new ProductOutcome(outcome.Result, 0, outcome.Message));

        return Ok(new AuthService.CategoryDto(outcome.Id, outcome.Name, 0));
    }

    // GET api/Dashboard/summary: the stock figures need Products, the delivery figures need Delivery,
    // and Dashboard gives both (these are counts the user can already see in those lists, not sales money).
    [HttpGet("~/api/Dashboard/summary")]
    public IActionResult GetDashboardSummary()
    {
        bool all = HasAccess("dashboard");
        bool stock = all || HasAccess("products");
        bool deliveries = all || HasAccess("delivery");
        if (!stock && !deliveries) return NoAccess();

        return Ok(_service.GetDashboardSummary(stock, deliveries));
    }

    private IActionResult Fail(ProductOutcome o) => o.Result switch
    {
        ProductResult.Invalid => BadRequest(new { message = o.Message }),
        ProductResult.BadCategory => BadRequest(new { message = o.Message }),
        ProductResult.NotFound => NotFound(new { message = o.Message }),
        ProductResult.DuplicateBarcode => Conflict(new { code = "DUPLICATE_BARCODE", message = o.Message }),
        ProductResult.DuplicateCategory => Conflict(new { code = "DUPLICATE_CATEGORY", message = o.Message }),
        ProductResult.DuplicateProduct => Conflict(new { code = "DUPLICATE_PRODUCT", message = o.Message }),
        ProductResult.UnitLocked => Conflict(new { code = "UNIT_LOCKED", message = o.Message }),
        _ => StatusCode(500, new { message = "Something went wrong. Check the API logs." })
    };

}