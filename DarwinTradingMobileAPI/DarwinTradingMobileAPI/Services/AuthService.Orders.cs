using MySqlConnector;

namespace DarwinTradingMobileAPI.Services;

/// <summary>
/// Receiving a delivery against a purchase order from the phone. The orders themselves are made and sent on the
/// desktop; the phone only reads them and checks what arrived. The same rules as the desktop's
/// DeliveryRepository.CreateBatchFromOrder / CheckLine and PurchaseOrderRepository (change both together).
/// </summary>
public partial class AuthService
{
    // Good items received on order line i.id, including separately recorded supplier replacement receipts.
    // Worked out every time (never a stored counter), exactly like the desktop's PurchaseOrderRepository.ReceivedSql.
    private const string ReceivedSql =
        "(COALESCE((SELECT SUM(dx.qty - dx.qty_over - dx.qty_damaged - dx.qty_wrong) FROM delivery_items dx " +
        "INNER JOIN deliveries dd ON dd.id = dx.delivery_id AND dd.status = 'sent' WHERE dx.po_item_id = i.id), 0) + " +
        "COALESCE((SELECT SUM(rx.qty) FROM supplier_returns rx INNER JOIN delivery_items dy ON dy.id = rx.delivery_item_id " +
        "WHERE dy.po_item_id = i.id AND (" +
        "(rx.po_treatment IN ('legacy','checking') AND rx.status = 'cancelled') OR " +
        "(rx.po_treatment = 'legacy' AND rx.status = 'replaced' AND rx.replacement_delivery_id IS NULL))), 0))";

    // Damaged / wrong items on order line i.id that the supplier refunded: no longer owed (PurchaseOrderRepository.WrittenOffSql).
    private const string WrittenOffSql =
        "COALESCE((SELECT SUM(rx.qty) FROM supplier_returns rx LEFT JOIN delivery_items dy ON dy.id = rx.delivery_item_id " +
        "WHERE ((rx.po_treatment = 'checking' AND rx.po_item_id = i.id) OR (rx.po_treatment = 'legacy' AND dy.po_item_id = i.id)) " +
        "AND rx.status = 'refunded' AND rx.reason <> 'over'), 0)";

    /// <summary>An order sent to its supplier that still has items to come. CheckingBatch: a delivery already being checked.</summary>
    public record OrderToReceiveDto(
        int Id, string PoNo, DateTime OrderDate, DateTime? ExpectedDate, decimal TotalCost,
        string CompanyName, string CompanyAddress, int ItemCount, int OwedCount, bool GotAny, string? CheckingBatch);

    public record CheckOutcome(BatchResult Result, string? Problem = null);

    /// <summary>Orders sent to suppliers that are not fully received yet (sent or partly received), newest first.</summary>
    public List<OrderToReceiveDto> GetOrdersToReceive()
    {
        using var c = OpenDb();
        using var cmd = new MySqlCommand($"""
            SELECT po.id, po.po_no, po.order_date, po.expected_date, po.total_cost,
                   s.company_name, s.company_address,
                   COALESCE(x.item_count, 0) AS item_count, COALESCE(x.done_count, 0) AS done_count,
                   COALESCE(x.got_any, 0) AS got_any,
                   (SELECT d.batch_no FROM deliveries d WHERE d.purchase_order_id = po.id AND d.status = 'checking' LIMIT 1) AS checking_batch
            FROM purchase_orders po
            INNER JOIN suppliers s ON s.id = po.supplier_id
            LEFT JOIN (SELECT t.po_id, COUNT(*) AS item_count, SUM(t.qty - t.rec - t.off <= 0) AS done_count, SUM(t.rec > 0) AS got_any
                       FROM (SELECT i.po_id, i.qty, {ReceivedSql} AS rec, {WrittenOffSql} AS off FROM purchase_order_items i) t
                       GROUP BY t.po_id) x ON x.po_id = po.id
            WHERE po.status = 'sent' AND COALESCE(x.done_count, 0) < COALESCE(x.item_count, 0)
            ORDER BY po.id DESC
            LIMIT 300
            """, c);
        using var r = cmd.ExecuteReader();

        var list = new List<OrderToReceiveDto>();
        while (r.Read())
        {
            int items = Convert.ToInt32(r["item_count"]);
            list.Add(new OrderToReceiveDto(
                Convert.ToInt32(r["id"]),
                r["po_no"].ToString()!,
                Convert.ToDateTime(r["order_date"]),
                r["expected_date"] is DBNull ? null : Convert.ToDateTime(r["expected_date"]),
                Convert.ToDecimal(r["total_cost"]),
                r["company_name"].ToString()!,
                r["company_address"].ToString()!,
                items,
                items - Convert.ToInt32(r["done_count"]),
                Convert.ToInt32(r["got_any"]) > 0,
                Str(r, "checking_batch")));
        }
        return list;
    }

    /// <summary>
    /// Starts a batch from a sent purchase order: one line per item still owed, with the quantity owed and the ordered
    /// cost already filled in, so only what is different needs typing. The batch is 'checking' until it is sent.
    /// Only one batch per order can be checked at a time (AlreadyChecking: BatchNo says which one).
    /// </summary>
    public BatchOutcome CreateBatchFromOrder(int poId, DateTime deliveryDate, int userId)
    {
        if (deliveryDate.Date > DateTime.Today) return new BatchOutcome(BatchResult.BadDate);

        using var c = OpenDb();
        using var tx = c.BeginTransaction();
        try
        {
            int supplierId;
            string poNo;
            using (var pcmd = MakeCmd(c, tx, "SELECT supplier_id, status, po_no FROM purchase_orders WHERE id = @p FOR UPDATE",
                       new (string, object?)[] { ("@p", poId) }))
            using (var pr = pcmd.ExecuteReader())
            {
                if (!pr.Read())
                {
                    pr.Close();
                    tx.Rollback();
                    return new BatchOutcome(BatchResult.NotFound);
                }
                if (pr["status"].ToString() != "sent")
                {
                    pr.Close();
                    tx.Rollback();
                    return new BatchOutcome(BatchResult.OrderClosed);
                }
                supplierId = Convert.ToInt32(pr["supplier_id"]);
                poNo = pr["po_no"].ToString()!;
            }

            var busy = Scal(c, tx, "SELECT batch_no FROM deliveries WHERE purchase_order_id = @p AND status = 'checking' LIMIT 1", ("@p", poId));
            if (busy != null)
            {
                tx.Rollback();
                return new BatchOutcome(BatchResult.AlreadyChecking, 0, busy.ToString()!);
            }

            var owedLines = new List<(int Id, int ProductId, decimal Owed, bool ByPack, decimal Pack, decimal Entered, decimal Cost, decimal Price)>();
            using (var lcmd = MakeCmd(c, tx, $"""
                SELECT i.id, i.product_id, i.qty, i.cost_mode, i.pack_size, i.entered_cost, i.cost_price, p.selling_price, p.unit,
                       {ReceivedSql} AS rec, {WrittenOffSql} AS off
                FROM purchase_order_items i INNER JOIN products p ON p.id = i.product_id
                WHERE i.po_id = @p ORDER BY i.id
                """, new (string, object?)[] { ("@p", poId) }))
            using (var lr = lcmd.ExecuteReader())
            {
                while (lr.Read())
                {
                    var unit = Units.Normalize(lr["unit"]);
                    decimal owed = Units.Round(OrderMath.Owed(Convert.ToDecimal(lr["qty"]), Convert.ToDecimal(lr["rec"]), Convert.ToDecimal(lr["off"])), unit);
                    if (owed <= 0m) continue;
                    owedLines.Add((Convert.ToInt32(lr["id"]), Convert.ToInt32(lr["product_id"]), owed,
                                   lr["cost_mode"].ToString() == "pack", Convert.ToDecimal(lr["pack_size"]),
                                   Convert.ToDecimal(lr["entered_cost"]), Convert.ToDecimal(lr["cost_price"]),
                                   Convert.ToDecimal(lr["selling_price"])));
                }
            }
            if (owedLines.Count == 0)
            {
                tx.Rollback();
                return new BatchOutcome(BatchResult.Empty);
            }

            // the next DEL number (a clash with a laptop tries the next one)
            string prefix = "DEL-" + deliveryDate.Year + "-";
            int newId = 0;
            string batchNo = "";
            for (int attempt = 1; attempt <= 5 && newId == 0; attempt++)
            {
                var last = Scal(c, tx,
                    "SELECT COALESCE(MAX(CAST(SUBSTRING(batch_no, 10) AS UNSIGNED)), 0) FROM deliveries WHERE batch_no LIKE @p",
                    ("@p", prefix + "%"));
                batchNo = prefix + (Convert.ToInt32(last) + attempt).ToString("0000");
                try
                {
                    using var icmd = MakeCmd(c, tx,
                        "INSERT INTO deliveries (batch_no, supplier_id, purchase_order_id, status, delivery_date, created_by) " +
                        "VALUES (@n, @s, @po, 'checking', @d, @u)",
                        new (string, object?)[] { ("@n", batchNo), ("@s", supplierId), ("@po", poId), ("@d", deliveryDate.Date),
                                                  ("@u", userId > 0 ? userId : null) });
                    icmd.ExecuteNonQuery();
                    newId = Convert.ToInt32(icmd.LastInsertedId);
                }
                catch (MySqlException ex) when (ex.Number == 1062)
                {
                    // someone took this number a moment ago: try the next one
                }
            }
            if (newId == 0)
            {
                tx.Rollback();
                return new BatchOutcome(BatchResult.Failed);
            }

            foreach (var l in owedLines)
            {
                decimal lineCost = OrderMath.LineCost(l.Owed, l.ByPack, l.Entered, l.Pack);
                Exec(c, tx, """
                    INSERT INTO delivery_items (delivery_id, product_id, po_item_id, qty, qty_remaining, cost_price, cost_mode, pack_size,
                                                entered_cost, selling_price, line_cost, expected_profit)
                    VALUES (@b, @p, @poi, @q, 0, @c, @m, @k, @e, @s, @lc, @ep)
                    """,
                    ("@b", newId), ("@p", l.ProductId), ("@poi", l.Id), ("@q", l.Owed), ("@c", l.Cost),
                    ("@m", l.ByPack ? "pack" : "piece"), ("@k", l.Pack), ("@e", l.Entered), ("@s", l.Price),
                    ("@lc", lineCost), ("@ep", Units.LineTotal(l.Owed, l.Price) - lineCost));
            }
            RecalcTotals(c, tx, newId);
            Exec(c, tx, "INSERT INTO change_log (module) VALUES ('purchase_orders')");
            tx.Commit();

            AuditDelivery(userId, "ADD", "Started delivery batch " + batchNo + " from order " + poNo + " from the mobile app");
            return new BatchOutcome(BatchResult.Ok, newId, batchNo);
        }
        catch (MySqlException)
        {
            tx.Rollback();
            return new BatchOutcome(BatchResult.Failed);
        }
    }

    /// <summary>
    /// Saves what was found when checking one line of a batch made from a purchase order. arrived, over, damaged and wrong
    /// are pieces / kilos. enteredCost is the invoice cost per pack (a pack line) or per piece / kilo, price the selling
    /// price per piece / kilo. A cost different from the order (or, for an item not on the order, from this supplier's
    /// last price) needs the change confirmed and approved by an Admin or the Superadmin (approverName), unless it is
    /// the cost this line already has (approved before).
    /// </summary>
    public CheckOutcome CheckDeliveryLine(int batchId, int itemId, decimal arrived, decimal over, decimal damaged, decimal wrong,
                                          decimal enteredCost, decimal price, bool costChangeConfirmed, int userId, string? approverName)
    {
        if (enteredCost <= 0m || enteredCost > 9999999.99m || enteredCost != Math.Round(enteredCost, 2))
            return new CheckOutcome(BatchResult.Invalid, "Check the cost: more than 0, at most 2 decimals.");
        if (price <= 0m || price > 9999999.99m || price != Math.Round(price, 2))
            return new CheckOutcome(BatchResult.Invalid, "Check the selling price: more than 0, at most 2 decimals.");

        string batchNo, name, unit;
        decimal unitCost, refCost = -1m;
        bool approved = false;

        using (var c = OpenDb())
        using (var tx = c.BeginTransaction())
        {
            try
            {
                var st = Scal(c, tx, "SELECT status FROM deliveries WHERE id = @b FOR UPDATE", ("@b", batchId))?.ToString();
                if (st == null)
                {
                    tx.Rollback();
                    return new CheckOutcome(BatchResult.NotFound);
                }
                if (st != "checking")
                {
                    tx.Rollback();
                    return new CheckOutcome(BatchResult.NotDraft);
                }
                batchNo = Scal(c, tx, "SELECT batch_no FROM deliveries WHERE id = @b", ("@b", batchId))?.ToString() ?? "";

                int productId;
                bool onOrder, byPack;
                decimal pack, keptCost, orderedCost;
                using (var lcmd = MakeCmd(c, tx, """
                    SELECT di.product_id, di.po_item_id, di.cost_mode, di.pack_size, di.cost_price, p.unit, p.name, p.measurement,
                           COALESCE(i.cost_price, -1) AS ordered_cost
                    FROM delivery_items di INNER JOIN products p ON p.id = di.product_id
                    LEFT JOIN purchase_order_items i ON i.id = di.po_item_id
                    WHERE di.id = @i AND di.delivery_id = @b FOR UPDATE
                    """, new (string, object?)[] { ("@i", itemId), ("@b", batchId) }))
                using (var lr = lcmd.ExecuteReader())
                {
                    if (!lr.Read())
                    {
                        lr.Close();
                        tx.Rollback();
                        return new CheckOutcome(BatchResult.NotFound);
                    }
                    productId = Convert.ToInt32(lr["product_id"]);
                    onOrder = lr["po_item_id"] is not DBNull;
                    byPack = lr["cost_mode"].ToString() == "pack";
                    pack = Convert.ToDecimal(lr["pack_size"]);
                    keptCost = Convert.ToDecimal(lr["cost_price"]);
                    orderedCost = Convert.ToDecimal(lr["ordered_cost"]);
                    unit = Units.Normalize(lr["unit"]);
                    var size = lr["measurement"].ToString()!;
                    name = lr["name"] + (size.Length > 0 ? " " + size : "");
                }

                var problem = OrderMath.CheckProblem(arrived, over, damaged, wrong, unit);
                if (problem != null)
                {
                    tx.Rollback();
                    return new CheckOutcome(BatchResult.Invalid, problem);
                }
                unitCost = OrderMath.UnitCost(byPack, enteredCost, pack);
                if (unitCost < 0.0001m)
                {
                    tx.Rollback();
                    return new CheckOutcome(BatchResult.Invalid, "The cost per piece is too small. Check the cost.");
                }

                // the cost is locked to the order's price (or, for an item not on the order, this supplier's last price)
                if (onOrder) refCost = orderedCost;
                else
                {
                    var last = ReadLastPrice(c, tx, batchId, productId);
                    if (last != null) refCost = last.CostPrice;
                }
                if (PriceApproval.NeedsApproval(unitCost, refCost >= 0m ? refCost : null, keptCost))
                {
                    if (!costChangeConfirmed)
                    {
                        tx.Rollback();
                        return new CheckOutcome(BatchResult.PriceLocked);
                    }
                    if (string.IsNullOrEmpty(approverName))
                    {
                        tx.Rollback();
                        return new CheckOutcome(BatchResult.ApprovalNeeded);
                    }
                    approved = true;
                }

                decimal lineCost = OrderMath.LineCost(arrived, byPack, enteredCost, pack);
                Exec(c, tx, """
                    UPDATE delivery_items SET qty = @q, qty_over = @o, qty_damaged = @d, qty_wrong = @w, entered_cost = @e,
                           cost_price = @c, selling_price = @s, line_cost = @lc, expected_profit = @ep
                    WHERE id = @i
                    """,
                    ("@q", arrived), ("@o", over), ("@d", damaged), ("@w", wrong), ("@e", enteredCost), ("@c", unitCost),
                    ("@s", price), ("@lc", lineCost), ("@ep", Units.LineTotal(arrived, price) - lineCost), ("@i", itemId));
                RecalcTotals(c, tx, batchId);
                tx.Commit();
            }
            catch (MySqlException)
            {
                tx.Rollback();
                return new CheckOutcome(BatchResult.Failed);
            }
        }

        AuditDelivery(userId, "EDIT",
            "Checked " + name + ": arrived " + Units.Format(arrived, unit) +
            (over > 0m ? ", over " + Units.Format(over, unit) : "") +
            (damaged > 0m ? ", damaged " + Units.Format(damaged, unit) : "") +
            (wrong > 0m ? ", wrong item " + Units.Format(wrong, unit) : "") +
            " (batch " + batchNo + ", mobile app)");
        if (approved)
        {
            AuditDelivery(userId, "PRICE_CHANGE",
                "Invoice cost for " + name + ": " + unitCost.ToString("0.####") + (Units.IsKilo(unit) ? " per kg" : " per piece") +
                (refCost >= 0m ? " (expected " + refCost.ToString("0.####") + ")" : "") +
                ", approved by " + approverName + " (batch " + batchNo + ", mobile app)");
        }
        return new CheckOutcome(BatchResult.Ok);
    }
}
