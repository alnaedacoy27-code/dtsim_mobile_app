using DarwinTradingMobileAPI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace DarwinTradingMobileAPI.Controllers;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public class DeliveriesController : AppControllerBase
{
    private readonly AuthService _service;

    public DeliveriesController(AuthService service)
    {
        _service = service;
    }

    // ---------------- requests ----------------
    public class BatchRequest
    {
        public int SupplierId { get; set; }
        public DateTime DeliveryDate { get; set; }
    }

    public class ItemRequest
    {
        public int ProductId { get; set; }
        /// <summary>Pieces, kilos (up to 3 decimals) or whole packs.</summary>
        public decimal Quantity { get; set; }
        public string CostMode { get; set; } = "piece";   // "piece" or "pack"
        /// <summary>Pieces in one pack, or kilos in one sack / bag.</summary>
        public decimal PackSize { get; set; } = 1;
        public decimal EnteredCost { get; set; }
        public decimal Price { get; set; }
        public bool CostChangeConfirmed { get; set; }
        /// <summary>For a supplier price change by someone who is not an Admin: the approving Admin's login.</summary>
        public string? ApproverUsername { get; set; }
        public string? ApproverPassword { get; set; }
    }

    public class FromOrderRequest
    {
        public int PurchaseOrderId { get; set; }
        public DateTime DeliveryDate { get; set; }
    }

    /// <summary>What was found when checking one line of a delivery from a purchase order (pieces / kilos).</summary>
    public class CheckRequest
    {
        public decimal Arrived { get; set; }
        public decimal Over { get; set; }
        public decimal Damaged { get; set; }
        public decimal Wrong { get; set; }
        /// <summary>Per pack for a pack line, otherwise per piece / kilo.</summary>
        public decimal EnteredCost { get; set; }
        public decimal Price { get; set; }
        public bool CostChangeConfirmed { get; set; }
        public string? ApproverUsername { get; set; }
        public string? ApproverPassword { get; set; }
    }

    // ---------------- purchase orders (made and sent on the desktop) ----------------
    // GET api/Deliveries/orders   (sent orders with items still to come)
    [HttpGet("orders")]
    public IActionResult GetOrdersToReceive()
    {
        if (!HasAccess("delivery")) return NoAccess();
        return Ok(_service.GetOrdersToReceive());
    }

    // POST api/Deliveries/from-order   { purchaseOrderId, deliveryDate }
    [HttpPost("from-order")]
    public IActionResult CreateFromOrder([FromBody] FromOrderRequest request)
    {
        if (!HasAccess("delivery")) return NoAccess();

        var outcome = _service.CreateBatchFromOrder(request.PurchaseOrderId, request.DeliveryDate, CurrentUserId());
        return outcome.Result switch
        {
            BatchResult.Ok => Ok(new { id = outcome.Id, batchNo = outcome.BatchNo }),
            BatchResult.AlreadyChecking => Conflict(new
            {
                code = "ALREADY_CHECKING",
                message = "A delivery from this order is already being checked (" + outcome.BatchNo +
                          "). Finish or delete it first."
            }),
            BatchResult.Empty => BadRequest(new { message = "Nothing is owed on this order any more." }),
            BatchResult.NotFound => NotFound(new { message = "This order no longer exists." }),
            _ => Problem(outcome.Result)
        };
    }

    // PUT api/Deliveries/5/items/9/check
    [HttpPut("{id:int}/items/{itemId:int}/check")]
    public IActionResult CheckItem(int id, int itemId, [FromBody] CheckRequest r)
    {
        if (!HasAccess("delivery")) return NoAccess();

        var approval = Approve(r.CostChangeConfirmed, r.ApproverUsername, r.ApproverPassword, out var approver);
        if (approval != null) return approval;

        var outcome = _service.CheckDeliveryLine(id, itemId, r.Arrived, r.Over, r.Damaged, r.Wrong,
            r.EnteredCost, r.Price, r.CostChangeConfirmed, CurrentUserId(), approver);
        if (outcome.Result == BatchResult.Ok) return Ok(new { message = "Saved." });
        if (outcome.Result == BatchResult.Invalid && outcome.Problem != null) return BadRequest(new { message = outcome.Problem });
        if (outcome.Result == BatchResult.NotDraft)
            return Conflict(new { message = "This delivery was already sent to inventory." });
        return Problem(outcome.Result);
    }

    // ---------------- suppliers ----------------
    // GET api/Deliveries/suppliers
    [HttpGet("suppliers")]
    public IActionResult GetSuppliers()
    {
        if (!HasAccess("delivery")) return NoAccess();
        return Ok(_service.GetSuppliers());
    }

    // ---------------- batches ----------------
    // GET api/Deliveries?filter=all|draft|sent
    [HttpGet]
    public IActionResult GetBatches([FromQuery] string? filter)
    {
        if (!HasAccess("delivery")) return NoAccess();

        var f = (filter ?? "all").Trim().ToLowerInvariant();
        if (f != "draft" && f != "sent") f = "all";

        return Ok(_service.GetBatches(f));
    }

    // GET api/Deliveries/5
    [HttpGet("{id:int}")]
    public IActionResult GetBatch(int id)
    {
        if (!HasAccess("delivery")) return NoAccess();

        var batch = _service.GetBatchDetail(id);
        if (batch == null) return NotFound(new { message = "Batch not found." });
        return Ok(batch);
    }

    // GET api/Deliveries/5/last-price/12   (last price from this supplier for a product)
    [HttpGet("{id:int}/last-price/{productId:int}")]
    public IActionResult GetLastPrice(int id, int productId)
    {
        if (!HasAccess("delivery")) return NoAccess();
        var last = _service.GetLastSupplierPrice(id, productId);
        if (last == null) return Ok(new { found = false });
        return Ok(last);
    }

    // POST api/Deliveries   { supplierId, deliveryDate }
    [HttpPost]
    public IActionResult CreateBatch([FromBody] BatchRequest request)
    {
        if (!HasAccess("delivery")) return NoAccess();

        var outcome = _service.CreateDeliveryBatch(
            request.SupplierId, request.DeliveryDate, CurrentUserId());

        if (outcome.Result != BatchResult.Ok) return Problem(outcome.Result);
        return Ok(new { id = outcome.Id, batchNo = outcome.BatchNo });
    }

    // PUT api/Deliveries/5   { supplierId, deliveryDate }
    [HttpPut("{id:int}")]
    public IActionResult UpdateBatch(int id, [FromBody] BatchRequest request)
    {
        if (!HasAccess("delivery")) return NoAccess();

        var result = _service.UpdateDeliveryBatch(
            id, request.SupplierId, request.DeliveryDate, CurrentUserId());

        return result == BatchResult.Ok ? Ok(new { message = "Saved." }) : Problem(result);
    }

    // DELETE api/Deliveries/5   (drafts only)
    [HttpDelete("{id:int}")]
    public IActionResult DeleteBatch(int id)
    {
        if (!HasAccess("delivery")) return NoAccess();

        var result = _service.DeleteDeliveryBatch(id, CurrentUserId());
        return result == BatchResult.Ok ? Ok(new { message = "Deleted." }) : Problem(result);
    }

    // ---------------- lines ----------------
    // POST api/Deliveries/5/items
    [HttpPost("{id:int}/items")]
    public IActionResult SaveItem(int id, [FromBody] ItemRequest r)
    {
        if (!HasAccess("delivery")) return NoAccess();

        var approval = Approve(r.CostChangeConfirmed, r.ApproverUsername, r.ApproverPassword, out var approver);
        if (approval != null) return approval;

        var result = _service.SaveDeliveryItem(
            id, r.ProductId, r.Quantity, r.CostMode, r.PackSize,
            r.EnteredCost, r.Price, r.CostChangeConfirmed, CurrentUserId(), approver);

        return result == BatchResult.Ok ? Ok(new { message = "Saved." }) : Problem(result);
    }

    // DELETE api/Deliveries/5/items/9
    [HttpDelete("{id:int}/items/{itemId:int}")]
    public IActionResult RemoveItem(int id, int itemId)
    {
        if (!HasAccess("delivery")) return NoAccess();

        var result = _service.RemoveDeliveryItem(id, itemId);
        return result == BatchResult.Ok ? Ok(new { message = "Removed." }) : Problem(result);
    }

    // POST api/Deliveries/5/send   (puts the batch into inventory)
    [HttpPost("{id:int}/send")]
    public IActionResult SendBatch(int id)
    {
        if (!HasAccess("delivery")) return NoAccess();

        var result = _service.SendDeliveryBatch(id, CurrentUserId());
        return result == BatchResult.Ok ? Ok(new { message = "Sent to inventory." }) : Problem(result);
    }

    // ---------------- helpers ----------------
    /// <summary>
    /// Who approves a supplier price change: the signed-in user when they are an Admin or the Superadmin (role read live
    /// from the database), otherwise an Admin whose login came with the request. Returns the answer to send when that
    /// login is wrong, otherwise null (approver is null when nobody approved).
    /// </summary>
    private IActionResult? Approve(bool confirmed, string? username, string? password, out string? approver)
    {
        approver = null;
        if (!confirmed) return null;
        if (PriceApproval.IsApproverRole(Me?.Role))
        {
            approver = _service.GetFullName(CurrentUserId());
            return null;
        }
        if (string.IsNullOrEmpty(username)) return null;
        var check = _service.VerifySupervisor(username, password, CurrentUserId());
        if (!check.Approved)
            return StatusCode(StatusCodes.Status403Forbidden, new { code = "APPROVAL_FAILED", message = check.Message });
        approver = check.ApproverName;
        return null;
    }

    private IActionResult Problem(BatchResult result)
    {
        return result switch
        {
            BatchResult.NotFound => NotFound(new { message = "Batch or supplier not found." }),
            BatchResult.NotDraft => Conflict(new { message = "This batch was already sent or changed." }),
            BatchResult.Empty => BadRequest(new { message = "The batch has no items yet." }),
            BatchResult.BadDate => BadRequest(new { message = "The delivery date cannot be in the future." }),
            BatchResult.Invalid => BadRequest(new { message = "Check the quantity, cost and selling price." }),
            BatchResult.PriceLocked => Conflict(new { code = "PRICE_LOCKED", message = "The supplier's cost price for this item is locked." }),
            BatchResult.ApprovalNeeded => StatusCode(StatusCodes.Status403Forbidden, new { code = "APPROVAL_NEEDED", message = "An Admin or the Superadmin must approve this price change." }),
            BatchResult.OnOrder => Conflict(new { code = "ON_ORDER", message = "This item is on the order: check its line instead of adding it again." }),
            BatchResult.OrderClosed => Conflict(new { message = "The purchase order was closed or cancelled on the desktop." }),
            BatchResult.NoPrice => BadRequest(new { message = "An item has no selling price yet. Check it and type its selling price." }),
            _ => StatusCode(500, new { message = "Something went wrong. Check the API logs." })
        };
    }

}