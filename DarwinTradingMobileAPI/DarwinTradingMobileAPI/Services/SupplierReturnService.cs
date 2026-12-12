using MySqlConnector;

namespace DarwinTradingMobileAPI.Services;

public enum ReturnResult { Ok, NotFound, Invalid, NotEnoughStock, Failed }

public record ReturnOutcome(ReturnResult Result, int Id = 0, string Message = "");

/// <summary>
/// Damaged or rusted stock taken out to go back to the supplier: the same rules and the same rows as the
/// desktop's SupplierReturnRepository.MarkDamaged. The refund request letter and settling are done on the desktop
/// (Transactions > Supplier Returns).
/// </summary>
public class SupplierReturnService
{
    private readonly string _connectionString;

    public SupplierReturnService(IConfiguration configuration)
    {
        _connectionString =
            configuration.GetConnectionString("Dtsims2")
            ?? throw new InvalidOperationException("Database connection string is missing.");
    }

    public record ReturnBatchDto(
        int ItemId, int DeliveryId, string BatchNo, DateTime DeliveryDate,
        int SupplierId, string CompanyName, string CompanyAddress, decimal QtyRemaining, decimal CostPrice);

    public record ReturnSupplierDto(int Id, string CompanyName, string CompanyAddress);

    public record ReturnSourcesDto(
        int ProductId, string Name, string Measurement, string Unit, decimal QtyOnHand,
        List<ReturnBatchDto> Batches, List<ReturnSupplierDto> Suppliers);

    private MySqlConnection Open()
    {
        var c = new MySqlConnection(_connectionString);
        c.Open();
        return c;
    }

    private static MySqlCommand Cmd(MySqlConnection c, MySqlTransaction? tx, string sql, params (string, object?)[] p)
    {
        var cmd = new MySqlCommand(sql, c, tx);
        foreach (var (n, v) in p) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd;
    }

    // only the suppliers that delivered the product (@p) in a sent delivery can take it back (same as the desktop)
    private const string HistoryWhere =
        "WHERE EXISTS (SELECT 1 FROM deliveries d INNER JOIN delivery_items di ON di.delivery_id = d.id " +
        "WHERE d.supplier_id = s.id AND d.status = 'sent' AND di.product_id = @p) ";

    /// <summary>What the phone needs to mark an item: its stock, the deliveries it can come from, and the suppliers.</summary>
    public ReturnSourcesDto? GetSources(int productId)
    {
        using var c = Open();
        ReturnSourcesDto? dto = null;
        using (var cmd = Cmd(c, null, "SELECT id, name, measurement, unit, qty_on_hand FROM products WHERE id = @p", ("@p", productId)))
        using (var r = cmd.ExecuteReader())
        {
            if (!r.Read()) return null;
            dto = new ReturnSourcesDto(
                Convert.ToInt32(r["id"]), r["name"].ToString()!, r["measurement"].ToString()!,
                Units.Normalize(r["unit"]), Convert.ToDecimal(r["qty_on_hand"]), new(), new());
        }

        using (var cmd = Cmd(c, null, """
            SELECT di.id AS item_id, d.id AS delivery_id, d.batch_no, d.delivery_date, s.id AS supplier_id,
                   s.company_name, s.company_address, di.qty_remaining, di.cost_price
            FROM delivery_items di
            INNER JOIN deliveries d ON d.id = di.delivery_id AND d.status = 'sent'
            INNER JOIN suppliers s ON s.id = d.supplier_id
            WHERE di.product_id = @p AND di.qty_remaining > 0
            ORDER BY d.sent_at, di.id
            """, ("@p", productId)))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                dto.Batches.Add(new ReturnBatchDto(
                    Convert.ToInt32(r["item_id"]), Convert.ToInt32(r["delivery_id"]), r["batch_no"].ToString()!,
                    Convert.ToDateTime(r["delivery_date"]), Convert.ToInt32(r["supplier_id"]),
                    r["company_name"].ToString()!, r["company_address"].ToString()!,
                    Convert.ToDecimal(r["qty_remaining"]), Convert.ToDecimal(r["cost_price"])));
            }
        }

        using (var cmd = Cmd(c, null, "SELECT s.id, s.company_name, s.company_address FROM suppliers s " + HistoryWhere +
                                      "ORDER BY s.company_name, s.company_address", ("@p", productId)))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                dto.Suppliers.Add(new ReturnSupplierDto(
                    Convert.ToInt32(r["id"]), r["company_name"].ToString()!, r["company_address"].ToString()!));
            }
        }
        return dto;
    }

    /// <summary>
    /// Takes qty out of stock as damaged or rusted. deliveryItemId &gt; 0: from that delivery (its supplier and cost);
    /// 0: not traced to a delivery, supplierId is used with the product's current cost.
    /// </summary>
    public ReturnOutcome MarkDamaged(int productId, int deliveryItemId, int supplierId, decimal qty,
                                     string? reason, string? note, int userId)
    {
        reason = (reason ?? "").Trim().ToLowerInvariant();
        if (reason != "damaged" && reason != "rusted")
            return new ReturnOutcome(ReturnResult.Invalid, 0, "Choose Damaged or Rusted.");
        note = (note ?? "").Trim();
        if (note.Length > 255) note = note[..255];

        string label = "";
        string unit;
        int newId;
        string from;

        using (var c = Open())
        using (var tx = c.BeginTransaction())
        {
            try
            {
                decimal onHand, cost;
                using (var cmd = Cmd(c, tx, "SELECT name, measurement, unit, qty_on_hand, cost_price FROM products WHERE id = @p FOR UPDATE", ("@p", productId)))
                using (var r = cmd.ExecuteReader())
                {
                    if (!r.Read())
                    {
                        r.Close();
                        tx.Rollback();
                        return new ReturnOutcome(ReturnResult.NotFound, 0, "This product no longer exists.");
                    }
                    var m = r["measurement"].ToString()!;
                    label = r["name"] + (m.Length > 0 ? " " + m : "");
                    unit = Units.Normalize(r["unit"]);
                    onHand = Convert.ToDecimal(r["qty_on_hand"]);
                    cost = Convert.ToDecimal(r["cost_price"]);
                }

                var problem = Units.Problem(qty, unit);
                if (problem != null)
                {
                    tx.Rollback();
                    return new ReturnOutcome(ReturnResult.Invalid, 0, problem);
                }
                if (qty > onHand)
                {
                    tx.Rollback();
                    return new ReturnOutcome(ReturnResult.NotEnoughStock, 0, "Only " + Units.Format(onHand, unit) + " is in stock.");
                }

                object? deliveryId = null;
                object? itemId = null;
                if (deliveryItemId > 0)
                {
                    decimal left;
                    using (var cmd = Cmd(c, tx, """
                        SELECT di.delivery_id, di.qty_remaining, di.cost_price, d.supplier_id, d.batch_no, s.company_name
                        FROM delivery_items di
                        INNER JOIN deliveries d ON d.id = di.delivery_id AND d.status = 'sent'
                        INNER JOIN suppliers s ON s.id = d.supplier_id
                        WHERE di.id = @i AND di.product_id = @p FOR UPDATE
                        """, ("@i", deliveryItemId), ("@p", productId)))
                    using (var r = cmd.ExecuteReader())
                    {
                        if (!r.Read())
                        {
                            r.Close();
                            tx.Rollback();
                            return new ReturnOutcome(ReturnResult.NotFound, 0, "This delivery no longer has this item.");
                        }
                        deliveryId = Convert.ToInt32(r["delivery_id"]);
                        left = Convert.ToDecimal(r["qty_remaining"]);
                        cost = Convert.ToDecimal(r["cost_price"]);
                        supplierId = Convert.ToInt32(r["supplier_id"]);
                        from = "from " + r["batch_no"] + " (" + r["company_name"] + ")";
                    }
                    if (qty > left)
                    {
                        tx.Rollback();
                        return new ReturnOutcome(ReturnResult.NotEnoughStock, 0, "Only " + Units.Format(left, unit) + " is left from this delivery.");
                    }
                    itemId = deliveryItemId;
                    using var up = Cmd(c, tx, "UPDATE delivery_items SET qty_remaining = qty_remaining - @q WHERE id = @i", ("@q", qty), ("@i", deliveryItemId));
                    up.ExecuteNonQuery();
                }
                else
                {
                    using var cmd = Cmd(c, tx, "SELECT s.company_name FROM suppliers s " + HistoryWhere + "AND s.id = @s",
                                        ("@p", productId), ("@s", supplierId));
                    var company = cmd.ExecuteScalar();
                    if (company == null || company is DBNull)
                    {
                        tx.Rollback();
                        return new ReturnOutcome(ReturnResult.Invalid, 0, "Choose a supplier that delivered this item before.");
                    }
                    from = "supplier: " + company;
                }

                using (var take = Cmd(c, tx, "UPDATE products SET qty_on_hand = qty_on_hand - @q WHERE id = @p AND qty_on_hand >= @q", ("@q", qty), ("@p", productId)))
                {
                    if (take.ExecuteNonQuery() != 1)
                    {
                        tx.Rollback();
                        return new ReturnOutcome(ReturnResult.NotEnoughStock, 0, "The stock just changed. Try again.");
                    }
                }

                using (var ins = Cmd(c, tx, """
                    INSERT INTO supplier_returns (product_id, supplier_id, delivery_id, delivery_item_id, po_treatment, qty, unit_cost, reason, note, status, created_by)
                    VALUES (@p, @s, @d, @i, 'stock', @q, @c, @r, @n, 'pending', @u)
                    """,
                    ("@p", productId), ("@s", supplierId), ("@d", deliveryId), ("@i", itemId), ("@q", qty), ("@c", cost),
                    ("@r", reason), ("@n", note.Length == 0 ? null : note), ("@u", userId > 0 ? userId : null)))
                {
                    ins.ExecuteNonQuery();
                    newId = Convert.ToInt32(ins.LastInsertedId);
                }

                decimal balance;
                using (var b = Cmd(c, tx, "SELECT qty_on_hand FROM products WHERE id = @p", ("@p", productId)))
                    balance = Convert.ToDecimal(b.ExecuteScalar());

                using (var mv = Cmd(c, tx, """
                    INSERT INTO inventory_movements (product_id, movement_type, qty_change, balance_after, reference_type, reference_id, user_id)
                    VALUES (@p, 'damaged_out', @q, @b, 'supplier_return', @r, @u)
                    """, ("@p", productId), ("@q", -qty), ("@b", balance), ("@r", newId), ("@u", userId > 0 ? userId : null)))
                    mv.ExecuteNonQuery();

                // supplier_returns has no trigger: tell the desktops ourselves
                using (var sig = Cmd(c, tx, "INSERT INTO change_log (module) VALUES ('supplier_returns')"))
                    sig.ExecuteNonQuery();

                tx.Commit();
            }
            catch (MySqlException)
            {
                tx.Rollback();
                return new ReturnOutcome(ReturnResult.Failed, 0, "Could not save. Try again.");
            }
        }

        Audit(userId, "Marked " + Units.Format(qty, unit) + " of " + label + " as " + reason + " (" + from + ") from the mobile app");
        return new ReturnOutcome(ReturnResult.Ok, newId);
    }

    private void Audit(int userId, string description)
    {
        try
        {
            using var c = Open();
            using var u = Cmd(c, null, "SELECT username FROM users WHERE id = @id", ("@id", userId));
            var username = u.ExecuteScalar() as string;
            using var cmd = Cmd(c, null, """
                INSERT INTO audit_trail (user_id, username, action, module, description, device_name)
                VALUES (@uid, @un, 'UPDATE', 'Supplier Returns', @d, 'Mobile API')
                """, ("@uid", userId > 0 ? userId : null), ("@un", username), ("@d", description));
            cmd.ExecuteNonQuery();
            ChangeSignal.Send(c, "audit_trail");
        }
        catch
        {
            // Audit logging must not break the request.
        }
    }
}
