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
        /// <summary>Pieces, kilos (up to 3 decimals) or whole packs. By weight ("kilo"): the pieces received.</summary>
        public decimal Quantity { get; set; }
        public string CostMode { get; set; } = "piece";   // "piece", "pack" or "kilo"
        /// <summary>Pieces in one pack, or kilos in one sack / bag.</summary>
        public decimal PackSize { get; set; } = 1;
        /// <summary>By weight ("kilo") only: the total kilos on the supplier's receipt (up to 3 decimals).</summary>
        public decimal WeightKg { get; set; }
        /// <summary>Cost of one piece / kilo / pack; by weight ("kilo"): the price of one kilo.</summary>
        public decimal EnteredCost { get; set; }
        public decimal Price { get; set; }
        public bool CostChangeConfirmed { get; set; }
        /// <summary>For a supplier price change by someone who is not an Admin: the approving Admin's login.</summary>
        public string? ApproverUsername { get; set; }
        public string? ApproverPassword { get; set; }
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

    // GET api/Deliveries/5/last-price/12?mode=kilo   (last price from this supplier for a product)
    // mode "kilo": the last line bought by weight; anything else (or none): the last piece or pack line.
    [HttpGet("{id:int}/last-price/{productId:int}")]
    public IActionResult GetLastPrice(int id, int productId, [FromQuery] string? mode)
    {
        if (!HasAccess("delivery")) return NoAccess();
        var last = _service.GetLastSupplierPrice(id, productId, mode);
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

        // a by-weight line with numbers that cannot be used says what is wrong, in plain words
        if (r.CostMode == "kilo")
        {
            var weightProblem = WeightCost.Problem(r.Quantity, r.WeightKg, r.EnteredCost);
            if (weightProblem.Length > 0) return BadRequest(new { message = weightProblem });
        }

        var approval = Approve(r.CostChangeConfirmed, r.ApproverUsername, r.ApproverPassword, out var approver);
        if (approval != null) return approval;

        var result = _service.SaveDeliveryItem(
            id, r.ProductId, r.Quantity, r.CostMode, r.PackSize,
            r.EnteredCost, r.Price, r.CostChangeConfirmed, CurrentUserId(), approver, r.WeightKg);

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
            BatchResult.NoPrice => BadRequest(new { message = "An item has no selling price yet. Check it and type its selling price." }),
            _ => StatusCode(500, new { message = "Something went wrong. Check the API logs." })
        };
    }

}