using System.Globalization;
using System.Text.RegularExpressions;
using MySqlConnector;

namespace DarwinTradingMobileAPI.Services;

public enum ProductResult
{
    Ok,
    NotFound,
    Invalid,
    DuplicateBarcode,
    DuplicateProduct,
    DuplicateCategory,
    BadCategory,
    UnitLocked,
    Failed
}

public record ProductOutcome(ProductResult Result, int Id = 0, string Message = "");

public enum BoxPriceResult
{
    Ok,
    NotFound,
    /// <summary>The box size or box price changed on another phone or laptop meanwhile.</summary>
    Changed,
    Invalid,
    /// <summary>Not higher than the cost of the pieces in the box: the user must say so first.</summary>
    AtOrBelowCost
}

public record BoxPriceOutcome(BoxPriceResult Result, string Message = "");

public record CategoryOutcome(ProductResult Result, int Id = 0, string Name = "", string Message = "");

/// <summary>
/// Creates and edits products in the same dtsims2_db database the desktop
/// system uses, so a product made on the phone shows up on the desktop and
/// the other way round.
/// </summary>
public class ProductService
{
    private readonly string _connectionString;

    private static readonly Regex BarcodeRx = new("^[A-Za-z0-9-]{1,20}$");
    private static readonly Regex SpacesRx = new(@"\s+");

    public ProductService(IConfiguration configuration)
    {
        _connectionString =
            configuration.GetConnectionString("Dtsims2")
            ?? throw new InvalidOperationException(
                "Database connection string is missing.");
    }

    // ---------------------------------------------------------------
    // Create
    // ---------------------------------------------------------------
    public ProductOutcome CreateProduct(
        string? name, int categoryId, string? measurement,
        string? barcode, decimal lowStockThreshold, int userId, string? unit = null, decimal? boxSize = null)
    {
        string u = Units.Normalize(unit);
        var problem = Check(name, measurement, barcode, lowStockThreshold, u,
            out var n, out var m, out var b);
        if (problem != null) return new ProductOutcome(ProductResult.Invalid, 0, problem);

        // null or 0 = not sold by the box; items sold per kilo never are
        decimal? box = BoxRules.SizeToSave(boxSize ?? 0m, null, u);
        var boxProblem = BoxRules.SizeProblem(box, u);
        if (boxProblem.Length > 0) return new ProductOutcome(ProductResult.Invalid, 0, boxProblem);

        using var c = new MySqlConnection(_connectionString);
        c.Open();

        if (!Exists(c, "SELECT 1 FROM categories WHERE id = @c LIMIT 1", ("@c", categoryId)))
            return new ProductOutcome(ProductResult.BadCategory, 0, "Choose a category.");

        if (Exists(c,
                "SELECT 1 FROM products WHERE category_id = @c AND name = @n AND measurement = @m LIMIT 1",
                ("@c", categoryId), ("@n", n), ("@m", m)))
            return new ProductOutcome(ProductResult.DuplicateProduct, 0,
                "This product with the same category and measurement already exists.");

        if (b != null && Exists(c, "SELECT 1 FROM products WHERE barcode = @b LIMIT 1", ("@b", b)))
            return new ProductOutcome(ProductResult.DuplicateBarcode, 0,
                "Another product already uses this barcode.");

        for (int attempt = 1; attempt <= 8; attempt++)
        {
            string code = b ?? NewBarcode(c);

            try
            {
                using var cmd = new MySqlCommand("""
                    INSERT INTO products
                        (category_id, name, measurement, unit, barcode, low_stock_threshold, box_size)
                    VALUES (@c, @n, @m, @u, @b, @t, @bs)
                    """, c);
                cmd.Parameters.AddWithValue("@c", categoryId);
                cmd.Parameters.AddWithValue("@n", n);
                cmd.Parameters.AddWithValue("@m", m);
                cmd.Parameters.AddWithValue("@u", u);
                cmd.Parameters.AddWithValue("@b", code);
                cmd.Parameters.AddWithValue("@t", lowStockThreshold);
                cmd.Parameters.AddWithValue("@bs", box.HasValue ? (object)box.Value : DBNull.Value);
                cmd.ExecuteNonQuery();
                int id = Convert.ToInt32(cmd.LastInsertedId);

                Audit(userId, "ADD",
                    "Added product " + Label(n, m) + (Units.IsKilo(u) ? " (sold per kilo)" : "") +
                    (box.HasValue ? ", " + PiecesInABox(box.Value) : "") +
                    " (barcode " + code + ", id " + id + ") from the mobile app");
                return new ProductOutcome(ProductResult.Ok, id);
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                if (ex.Message.Contains("uq_products_barcode", StringComparison.OrdinalIgnoreCase))
                {
                    if (b != null)
                        return new ProductOutcome(ProductResult.DuplicateBarcode, 0,
                            "Another product already uses this barcode.");
                    continue; // generated barcode collided: try another one
                }
                return new ProductOutcome(ProductResult.DuplicateProduct, 0,
                    "This product with the same category and measurement already exists.");
            }
            catch (MySqlException ex) when (ex.Number == 1452)
            {
                return new ProductOutcome(ProductResult.BadCategory, 0, "Choose a category.");
            }
        }

        return new ProductOutcome(ProductResult.Failed);
    }

    // ---------------------------------------------------------------
    // Edit (name, category, measurement, barcode, low-stock threshold)
    // ---------------------------------------------------------------
    /// <summary>
    /// unit = null keeps the current one (an older phone app sends none). boxSize: pieces in a box; 0 = not sold by the
    /// box; null keeps the current one (an older phone app sends none). Changing or removing the box size clears the box
    /// price, so an Admin must set a new one (the same as the desktop ProductRepository.UpdateProduct).
    /// </summary>
    public ProductOutcome UpdateProduct(
        int id, string? name, int categoryId, string? measurement,
        string? barcode, decimal lowStockThreshold, int userId, string? unit = null, decimal? boxSize = null)
    {
        using var c = new MySqlConnection(_connectionString);
        c.Open();

        string oldName, oldMeasurement, oldBarcode, oldUnit;
        using (var cmd = new MySqlCommand(
            "SELECT name, measurement, barcode, unit FROM products WHERE id = @id", c))
        {
            cmd.Parameters.AddWithValue("@id", id);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return new ProductOutcome(ProductResult.NotFound, 0, "Product not found.");
            oldName = r["name"].ToString()!;
            oldMeasurement = r["measurement"].ToString()!;
            oldBarcode = r["barcode"].ToString()!;
            oldUnit = Units.Normalize(r["unit"]);
        }

        string u = string.IsNullOrWhiteSpace(unit) ? oldUnit : Units.Normalize(unit);
        var problem = Check(name, measurement, barcode, lowStockThreshold, u,
            out var n, out var m, out var b);
        if (problem != null) return new ProductOutcome(ProductResult.Invalid, 0, problem);

        // 10 pieces must never become 10 kg: the unit only changes while nothing was recorded for the item
        if (u != oldUnit && Exists(c, """
                SELECT 1 FROM products WHERE id = @id AND (qty_on_hand <> 0
                    OR EXISTS (SELECT 1 FROM delivery_items WHERE product_id = @id)
                    OR EXISTS (SELECT 1 FROM sale_items WHERE product_id = @id))
                """, ("@id", id)))
            return new ProductOutcome(ProductResult.UnitLocked, 0,
                "This item already has stock, deliveries or sales, so it cannot change between per piece and per kilo.");

        // no barcode sent = keep the one it has
        string code = b ?? oldBarcode;

        if (!Exists(c, "SELECT 1 FROM categories WHERE id = @c LIMIT 1", ("@c", categoryId)))
            return new ProductOutcome(ProductResult.BadCategory, 0, "Choose a category.");

        if (Exists(c,
                "SELECT 1 FROM products WHERE category_id = @c AND name = @n AND measurement = @m AND id <> @id LIMIT 1",
                ("@c", categoryId), ("@n", n), ("@m", m), ("@id", id)))
            return new ProductOutcome(ProductResult.DuplicateProduct, 0,
                "Another product with the same category and measurement already exists.");

        if (Exists(c, "SELECT 1 FROM products WHERE barcode = @b AND id <> @id LIMIT 1",
                ("@b", code), ("@id", id)))
            return new ProductOutcome(ProductResult.DuplicateBarcode, 0,
                "Another product already uses this barcode.");

        // the box size and its price are read and written under a row lock, so a box price saved meanwhile on
        // another phone or laptop is cleared too when the size changes (the same as the desktop)
        decimal? storedBox, storedBoxPrice, box;
        using var tx = c.BeginTransaction();
        try
        {
            using (var cmd = new MySqlCommand(
                "SELECT box_size, box_price FROM products WHERE id = @id FOR UPDATE", c, tx))
            {
                cmd.Parameters.AddWithValue("@id", id);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) return new ProductOutcome(ProductResult.NotFound, 0, "Product not found.");
                storedBox = r["box_size"] is DBNull ? null : Convert.ToDecimal(r["box_size"]);
                storedBoxPrice = r["box_price"] is DBNull ? null : Convert.ToDecimal(r["box_price"]);
            }

            box = BoxRules.SizeToSave(boxSize, storedBox, u);
            var boxProblem = BoxRules.SizeProblem(box, u);
            if (boxProblem.Length > 0) return new ProductOutcome(ProductResult.Invalid, 0, boxProblem);

            // a new box size means the old box price no longer fits: clear it
            bool clearPrice = BoxRules.SizeChanged(storedBox, box) && storedBoxPrice.HasValue;

            using (var cmd = new MySqlCommand("""
                UPDATE products
                SET category_id = @c, name = @n, measurement = @m, unit = @u,
                    barcode = @b, low_stock_threshold = @t, box_size = @bs
                """ + (clearPrice ? ", box_price = NULL" : "") + " WHERE id = @id", c, tx))
            {
                cmd.Parameters.AddWithValue("@c", categoryId);
                cmd.Parameters.AddWithValue("@n", n);
                cmd.Parameters.AddWithValue("@m", m);
                cmd.Parameters.AddWithValue("@u", u);
                cmd.Parameters.AddWithValue("@b", code);
                cmd.Parameters.AddWithValue("@t", lowStockThreshold);
                cmd.Parameters.AddWithValue("@bs", box.HasValue ? (object)box.Value : DBNull.Value);
                cmd.Parameters.AddWithValue("@id", id);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            if (!clearPrice) storedBoxPrice = null;
        }
        catch (MySqlException ex) when (ex.Number == 1062)
        {
            return ex.Message.Contains("uq_products_barcode", StringComparison.OrdinalIgnoreCase)
                ? new ProductOutcome(ProductResult.DuplicateBarcode, 0, "Another product already uses this barcode.")
                : new ProductOutcome(ProductResult.DuplicateProduct, 0,
                    "Another product with the same category and measurement already exists.");
        }
        catch (MySqlException ex) when (ex.Number == 1452)
        {
            return new ProductOutcome(ProductResult.BadCategory, 0, "Choose a category.");
        }

        Audit(userId, "EDIT",
            "Edited product " + Label(oldName, oldMeasurement) + " (id " + id + ")" +
            (Label(oldName, oldMeasurement) != Label(n, m) ? " → " + Label(n, m) : "") +
            (oldBarcode != code ? ", barcode " + oldBarcode + " → " + code : "") +
            (oldUnit != u ? ", now sold " + (Units.IsKilo(u) ? "per kilo" : "per piece") : "") +
            (BoxRules.SizeChanged(storedBox, box)
                ? (box.HasValue ? ", " + PiecesInABox(box.Value) : ", box size removed") : "") +
            (storedBoxPrice.HasValue ? ", box price " + Peso(storedBoxPrice.Value) + " cleared" : "") +
            " from the mobile app");

        return new ProductOutcome(ProductResult.Ok, id);
    }

    // ---------------------------------------------------------------
    // Box price (already approved by an Admin; the same as the desktop ProductRepository.ChangeBoxPrice)
    // ---------------------------------------------------------------
    /// <summary>
    /// Sets the box price of one item. expectedBoxSize and expectedOld: the box size and box price the phone showed
    /// (price NULL-safe); if either moved meanwhile nothing is saved (Changed). The new price is checked again against the
    /// current box size and piece price. When it is not higher than the cost of the pieces in the box, nothing is saved
    /// until the user says so (confirmedAtOrBelowCost). The products table's own trigger tells the laptops and phones.
    /// </summary>
    public BoxPriceOutcome ChangeBoxPrice(
        int productId, decimal expectedBoxSize, decimal? expectedOld, decimal newPrice,
        bool confirmedAtOrBelowCost, int userId, string approverName)
    {
        string label;
        decimal? oldPrice;
        decimal size;
        using (var c = new MySqlConnection(_connectionString))
        {
            c.Open();
            using var tx = c.BeginTransaction();
            decimal? storedSize, piecePrice, costPerPiece;
            string unit;
            using (var cmd = new MySqlCommand("""
                SELECT name, measurement, unit, box_size, box_price, selling_price, cost_price
                FROM products WHERE id = @p FOR UPDATE
                """, c, tx))
            {
                cmd.Parameters.AddWithValue("@p", productId);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) return new BoxPriceOutcome(BoxPriceResult.NotFound, "This item no longer exists.");
                label = Label(r["name"].ToString()!, r["measurement"].ToString()!);
                unit = Units.Normalize(r["unit"]);
                storedSize = r["box_size"] is DBNull ? null : Convert.ToDecimal(r["box_size"]);
                oldPrice = r["box_price"] is DBNull ? null : Convert.ToDecimal(r["box_price"]);
                piecePrice = r["selling_price"] is DBNull ? 0m : Convert.ToDecimal(r["selling_price"]);
                costPerPiece = r["cost_price"] is DBNull ? 0m : Convert.ToDecimal(r["cost_price"]);
            }

            if (Units.IsKilo(unit) || BoxRules.MovedMeanwhile(storedSize, oldPrice, expectedBoxSize, expectedOld))
                return new BoxPriceOutcome(BoxPriceResult.Changed,
                    "Someone changed this item meanwhile. Close this and look at the latest before trying again.");
            size = storedSize!.Value;

            // the piece price may have moved too: the price must still be allowed
            var problem = BoxRules.PriceProblem(newPrice, size, piecePrice!.Value);
            if (problem.Length == 0 && oldPrice.HasValue && newPrice == oldPrice.Value)
                problem = "That is already the box price.";
            if (problem.Length > 0) return new BoxPriceOutcome(BoxPriceResult.Invalid, problem);

            if (!confirmedAtOrBelowCost && BoxRules.AtOrBelowCost(newPrice, size, costPerPiece!.Value))
                return new BoxPriceOutcome(BoxPriceResult.AtOrBelowCost,
                    "The box price (" + Peso(newPrice) + ") is not higher than the cost of the pieces in it (" +
                    Peso(Math.Round(size * costPerPiece.Value, 2, MidpointRounding.AwayFromZero)) + "). Save anyway?");

            using (var cmd = new MySqlCommand("UPDATE products SET box_price = @b WHERE id = @p", c, tx))
            {
                cmd.Parameters.AddWithValue("@b", newPrice);
                cmd.Parameters.AddWithValue("@p", productId);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        Audit(userId, "PRICE_CHANGE",
            BoxRules.AuditText(label, size, oldPrice, newPrice, approverName) + " (mobile app)", "Inventory");
        return new BoxPriceOutcome(BoxPriceResult.Ok);
    }


    // ---------------------------------------------------------------
    // Create a category (shared with the desktop system)
    // ---------------------------------------------------------------
    public CategoryOutcome CreateCategory(string? name, string? description, int userId)
    {
        var n = SpacesRx.Replace((name ?? "").Trim(), " ");
        var d = SpacesRx.Replace((description ?? "").Trim(), " ");

        if (n.Length == 0)
            return new CategoryOutcome(ProductResult.Invalid, 0, "", "Enter the category name.");

        using var c = new MySqlConnection(_connectionString);
        c.Open();

        // Look at the real table so this keeps working whatever columns the
        // desktop schema has (a description column, length limits, ...).
        var cols = new Dictionary<string, (bool Nullable, bool HasDefault, bool Auto, long? MaxLen)>(
            StringComparer.OrdinalIgnoreCase);

        using (var cmd = new MySqlCommand("""
            SELECT column_name, is_nullable, column_default, extra, character_maximum_length
            FROM information_schema.columns
            WHERE table_schema = DATABASE() AND table_name = 'categories'
            """, c))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                cols[r.GetString(0)] = (
                    r.GetString(1) == "YES",
                    !r.IsDBNull(2),
                    r.GetString(3).Contains("auto_increment", StringComparison.OrdinalIgnoreCase),
                    r.IsDBNull(4) ? null : Convert.ToInt64(r.GetValue(4)));
            }
        }

        if (!cols.ContainsKey("name"))
            return new CategoryOutcome(ProductResult.Failed, 0, "", "The categories table has no name column.");

        long nameMax = Math.Min(cols["name"].MaxLen ?? TextLimits.CategoryName, TextLimits.CategoryName);
        if (n.Length > nameMax)
            return new CategoryOutcome(ProductResult.Invalid, 0, "",
                "The category name is too long (" + nameMax + " characters at most).");

        bool hasDesc = cols.TryGetValue("description", out var descCol);
        long descMax = Math.Min(descCol.MaxLen ?? TextLimits.CategoryDescription, TextLimits.CategoryDescription);
        if (hasDesc && d.Length > descMax)
            return new CategoryOutcome(ProductResult.Invalid, 0, "",
                "The description is too long (" + descMax + " characters at most).");

        foreach (var (col, info) in cols)
        {
            if (col.Equals("name", StringComparison.OrdinalIgnoreCase) ||
                col.Equals("description", StringComparison.OrdinalIgnoreCase)) continue;
            if (!info.Nullable && !info.HasDefault && !info.Auto)
                return new CategoryOutcome(ProductResult.Failed, 0, "",
                    "The categories table has a required column (" + col + ") this app does not fill in.");
        }

        if (Exists(c, "SELECT 1 FROM categories WHERE name = @n LIMIT 1", ("@n", n)))
            return new CategoryOutcome(ProductResult.DuplicateCategory, 0, "",
                "A category with this name already exists.");

        try
        {
            using var cmd = new MySqlCommand(
                hasDesc
                    ? "INSERT INTO categories (name, description) VALUES (@n, @d)"
                    : "INSERT INTO categories (name) VALUES (@n)", c);
            cmd.Parameters.AddWithValue("@n", n);
            if (hasDesc)
                cmd.Parameters.AddWithValue("@d",
                    d.Length == 0 && descCol.Nullable ? DBNull.Value : d);
            cmd.ExecuteNonQuery();
            int id = Convert.ToInt32(cmd.LastInsertedId);

            Audit(userId, "ADD", "Added category " + n + " (id " + id + ") from the mobile app", "Categories");
            return new CategoryOutcome(ProductResult.Ok, id, n);
        }
        catch (MySqlException ex) when (ex.Number == 1062)
        {
            return new CategoryOutcome(ProductResult.DuplicateCategory, 0, "",
                "A category with this name already exists.");
        }
    }

    // ---------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------
    private static string Label(string name, string measurement) =>
        measurement.Length == 0 ? name : name + " " + measurement;

    private static string PiecesInABox(decimal boxSize) =>
        boxSize.ToString("0", CultureInfo.InvariantCulture) + " pieces in a box";

    private static string Peso(decimal value) =>
        "₱" + value.ToString("#,##0.00", CultureInfo.InvariantCulture);

    private static string? Check(
        string? name, string? measurement, string? barcode, decimal threshold, string unit,
        out string n, out string m, out string? b)
    {
        n = SpacesRx.Replace((name ?? "").Trim(), " ");
        m = SpacesRx.Replace((measurement ?? "").Trim(), " ");
        b = string.IsNullOrWhiteSpace(barcode) ? null : barcode.Trim();

        if (n.Length == 0) return "Enter the product name.";
        var longText = TextLimits.Problem("product name", n, TextLimits.ProductName);
        if (longText.Length == 0) longText = TextLimits.Problem("measurement", m, TextLimits.Measurement);
        if (longText.Length > 0) return longText;
        if (b != null && !BarcodeRx.IsMatch(b))
            return "The barcode may only contain letters, numbers and dashes (" + TextLimits.Barcode + " characters at most).";
        return Units.ThresholdProblem(threshold, unit);
    }

    // Same numbering as the desktop system: "2" + an 11-digit running number
    // + the EAN-13 check digit (2000000000015, 2000000000022, ...). The next
    // number is the highest existing in-store barcode + 1. Barcodes scanned
    // from manufacturers' labels are ignored when counting.
    private static string NewBarcode(MySqlConnection c)
    {
        long last = 0;
        using (var cmd = new MySqlCommand("""
            SELECT MAX(CAST(SUBSTRING(barcode, 2, 11) AS UNSIGNED))
            FROM products
            WHERE barcode REGEXP '^2000[0-9]{9}$'
            """, c))
        {
            var v = cmd.ExecuteScalar();
            if (v != null && v != DBNull.Value) last = Convert.ToInt64(v);
        }

        while (true)
        {
            last++;
            string body = "2" + last.ToString("D11");

            int sum = 0;
            for (int i = 0; i < 12; i++)
                sum += (body[i] - '0') * (i % 2 == 0 ? 1 : 3);
            string code = body + ((10 - sum % 10) % 10);

            if (!Exists(c, "SELECT 1 FROM products WHERE barcode = @b LIMIT 1", ("@b", code)))
                return code;
        }
    }

    private static bool Exists(MySqlConnection c, string sql, params (string, object)[] p)
    {
        using var cmd = new MySqlCommand(sql, c);
        foreach (var (name, value) in p) cmd.Parameters.AddWithValue(name, value);
        return cmd.ExecuteScalar() != null;
    }

    // Same audit_trail entry the desktop writes, marked as coming from mobile.
    private void Audit(int userId, string action, string description, string module = "Products")
    {
        try
        {
            using var c = new MySqlConnection(_connectionString);
            c.Open();

            string? username = null;
            using (var u = new MySqlCommand("SELECT username FROM users WHERE id = @id", c))
            {
                u.Parameters.AddWithValue("@id", userId);
                username = u.ExecuteScalar() as string;
            }

            using var cmd = new MySqlCommand("""
                INSERT INTO audit_trail
                    (user_id, username, action, module, description, device_name)
                VALUES (@uid, @un, @a, @m, @d, 'Mobile API')
                """, c);
            cmd.Parameters.AddWithValue("@uid", userId > 0 ? (object)userId : DBNull.Value);
            cmd.Parameters.AddWithValue("@un", (object?)username ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@a", action);
            cmd.Parameters.AddWithValue("@m", module);
            cmd.Parameters.AddWithValue("@d", description);
            cmd.ExecuteNonQuery();
            ChangeSignal.Send(c, "audit_trail");
        }
        catch
        {
            // Audit logging must not break the request.
        }
    }
}