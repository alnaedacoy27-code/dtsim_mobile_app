
using MySqlConnector;
using System.Data;

namespace DarwinTradingMobileAPI.Services;

public enum BatchResult
{
    Ok,
    NotFound,
    /// <summary>The batch was already sent (or changed by someone else).</summary>
    NotDraft,
    /// <summary>Nothing in the batch yet.</summary>
    Empty,
    Failed,
    /// <summary>Delivery date in the future.</summary>
    BadDate,
    /// <summary>Quantity or price missing / zero.</summary>
    Invalid,
    /// <summary>The supplier's cost price for the item is locked.</summary>
    PriceLocked,
    /// <summary>A supplier price change needs an Admin's or the Superadmin's approval.</summary>
    ApprovalNeeded,
    /// <summary>A line has no selling price yet.</summary>
    NoPrice
}

public partial class AuthService
{
    private readonly string _connectionString;
    private readonly ILogger<AuthService> _logger;

    public AuthService(IConfiguration configuration, ILogger<AuthService> logger)
    {
        _logger = logger;
        _connectionString =
            configuration.GetConnectionString("Dtsims2")
            ?? throw new InvalidOperationException(
                "Database connection string is missing.");
    }

    public class LoginResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = "";
        public int UserId { get; set; }
        public string Username { get; set; } = "";
        public string FullName { get; set; } = "";
        public string Role { get; set; } = "";
    }

    public LoginResult Login(string username, string password)
    {
        username = (username ?? "").Trim();

        if (string.IsNullOrWhiteSpace(username) ||
            string.IsNullOrEmpty(password))
        {
            return new LoginResult
            {
                Message = "Enter your username and password."
            };
        }

        try
        {
            using var connection = new MySqlConnection(_connectionString);
            connection.Open();

            using var command = new MySqlCommand("""
                SELECT id, username, password_hash, full_name, role,
                       is_active, is_locked, failed_attempts,
                       COALESCE(locked_until > NOW(), 0) AS temp_locked,
                       COALESCE(CEIL(TIMESTAMPDIFF(SECOND, NOW(), locked_until) / 60), 0) AS mins_left
                FROM users
                WHERE username = @username
                """, connection);

            command.Parameters.AddWithValue("@username", username);

            using var reader = command.ExecuteReader();

            if (!reader.Read())
            {
                reader.Close();
                WriteAudit(connection, null, username,
                    "LOGIN_FAILED", "Unknown username: " + username);

                return new LoginResult
                {
                    Message = "Invalid username or password."
                };
            }

            int userId = Convert.ToInt32(reader["id"]);
            string realUsername = reader["username"].ToString()!;
            string passwordHash = reader["password_hash"].ToString()!;
            string fullName = reader["full_name"].ToString()!;
            string role = reader["role"].ToString()!;

            bool isSuperadmin =
                role.Trim().Equals("superadmin",
                    StringComparison.OrdinalIgnoreCase);

            bool isActive = Convert.ToInt32(reader["is_active"]) != 0;
            bool isLocked = Convert.ToInt32(reader["is_locked"]) != 0;
            bool tempLocked = Convert.ToInt32(reader["temp_locked"]) != 0;
            int minutesLeft = Convert.ToInt32(reader["mins_left"]);

            reader.Close();

            // Nothing about the account (waiting, locked, disabled) is said before the password is right,
            // so nobody can find out which usernames exist or what state they are in.
            if (tempLocked)
            {
                WriteAudit(connection, userId, realUsername,
                    "LOGIN_FAILED", "Sign-in tried during the wait after wrong passwords");
                return new LoginResult
                {
                    Message = "Invalid username or password."
                };
            }

            if (!PasswordHasher.Verify(password, passwordHash))
            {
                // Every 3 wrong passwords in a row start a wait that grows each round: 1, 5, 10, 30 minutes,
                // then 1 hour (UnlockRules.WaitSecondsAfter, the same as the desktop's AuthService.RecordWrongPassword).
                // The same for every account; the Superadmin is never locked, only made to wait.
                // MySQL runs SET left to right, so in locked_until failed_attempts already holds the new count.
                string wait = UnlockRules.WaitSecondsSql("failed_attempts");
                using (var update = new MySqlCommand($"""
                    UPDATE users SET
                        failed_attempts = failed_attempts + 1,
                        locked_until = IF({wait} > 0, DATE_ADD(NOW(), INTERVAL {wait} SECOND), locked_until)
                    WHERE id = @id
                    """, connection))
                {
                    update.Parameters.AddWithValue("@id", userId);
                    update.ExecuteNonQuery();
                }

                WriteAudit(connection, userId, realUsername,
                    "LOGIN_FAILED", "Wrong password");

                // The phone never says whether an account exists or is waiting before the password is right:
                // the same words as for an unknown username. The app then offers Text me / Email me.
                return new LoginResult
                {
                    Message = "Invalid username or password."
                };
            }

            // The password is right: now the account's state may be told to its owner.
            if (!isActive)
            {
                return new LoginResult
                {
                    Message = "This account is disabled."
                };
            }

            if (!isSuperadmin && isLocked)
            {
                return new LoginResult
                {
                    Message = "This account is locked. Ask an administrator to unlock it."
                };
            }

            using (var update = new MySqlCommand("""
                UPDATE users
                SET failed_attempts = 0,
                    locked_until = NULL,
                    last_login = NOW()
                WHERE id = @id
                """, connection))
            {
                update.Parameters.AddWithValue("@id", userId);
                update.ExecuteNonQuery();
            }

            WriteAudit(connection, userId, realUsername,
                "LOGIN", $"'{realUsername}' logged in");

            return new LoginResult
            {
                Success = true,
                Message = "Login successful.",
                UserId = userId,
                Username = realUsername,
                FullName = fullName,
                Role = role
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Login failed");
            return new LoginResult
            {
                Message = "Unable to connect to the database."
            };
        }
    }

    public record ApprovalResult(bool Approved, string Message, string ApproverName = "");

    /// <summary>The user's full name, for the audit trail ("" when not found).</summary>
    public string GetFullName(int userId)
    {
        using var c = OpenDb();
        return Scal(c, null, "SELECT full_name FROM users WHERE id = @id", ("@id", userId)) as string ?? "";
    }

    /// <summary>
    /// Checks an Admin's or the Superadmin's login to approve a price change (it does NOT sign them in). what names the
    /// change in the messages ("a supplier price change", "a box price change"); module is the audit trail module.
    /// The same as the desktop's SupervisorAuth.Verify: a wrong password counts toward the same growing wait
    /// as signing in, and the answer never tells whether a username exists.
    /// </summary>
    public ApprovalResult VerifySupervisor(string? username, string? password, int requestedBy,
        string what = "a supplier price change", string module = "Delivery")
    {
        username = (username ?? "").Trim();
        if (username.Length == 0 || string.IsNullOrEmpty(password))
            return new ApprovalResult(false, "Enter the Admin's username and password.");

        using var c = OpenDb();
        using var cmd = MakeCmd(c, null, """
            SELECT id, username, password_hash, full_name, role, is_active, is_locked,
                   COALESCE(locked_until > NOW(), 0) AS temp_locked
            FROM users WHERE username = @u
            """, new (string, object?)[] { ("@u", username) });
        using var r = cmd.ExecuteReader();
        if (!r.Read())
        {
            r.Close();
            AuditApproval(c, requestedBy, "OVERRIDE_FAILED", "Unknown approver username: " + username, module);
            return new ApprovalResult(false, "Invalid username or password.");
        }

        int id = Convert.ToInt32(r["id"]);
        string realUsername = r["username"].ToString()!;
        string hash = r["password_hash"].ToString()!;
        string fullName = r["full_name"].ToString()!;
        string role = r["role"].ToString()!;
        bool isSuper = MobileAccess.IsSuperadmin(role);
        bool isActive = Convert.ToInt32(r["is_active"]) != 0;
        bool isLocked = Convert.ToInt32(r["is_locked"]) != 0;
        bool tempLocked = Convert.ToInt32(r["temp_locked"]) != 0;
        r.Close();

        // nothing about the account is said before the password is right (the same as signing in)
        if (tempLocked)
        {
            AuditApproval(c, requestedBy, "OVERRIDE_FAILED", "Approval tried during the wait after wrong passwords for '" + realUsername + "'", module);
            return new ApprovalResult(false, "Invalid username or password.");
        }

        if (!PasswordHasher.Verify(password, hash))
        {
            // the same count and growing wait as signing in (1, 5, 10, 30 minutes, then 1 hour)
            string wait = UnlockRules.WaitSecondsSql("failed_attempts");
            Exec(c, null, $"""
                UPDATE users SET
                    failed_attempts = failed_attempts + 1,
                    locked_until = IF({wait} > 0, DATE_ADD(NOW(), INTERVAL {wait} SECOND), locked_until)
                WHERE id = @id
                """, ("@id", id));
            AuditApproval(c, requestedBy, "OVERRIDE_FAILED", "Wrong password while approving " + what + " for '" + realUsername + "'", module);
            return new ApprovalResult(false, "Invalid username or password.");
        }

        if (!isActive) return new ApprovalResult(false, "This account is disabled.");
        if (!isSuper && isLocked) return new ApprovalResult(false, "This account is locked.");
        if (!PriceApproval.IsApproverRole(role))
            return new ApprovalResult(false, "Only an Admin or the Superadmin can approve " + what + ".");

        Exec(c, null, "UPDATE users SET failed_attempts = 0, locked_until = NULL WHERE id = @id", ("@id", id));
        return new ApprovalResult(true, "", fullName);
    }

    private static void AuditApproval(MySqlConnection c, int requestedBy, string action, string description, string module)
    {
        try
        {
            var who = Scal(c, null, "SELECT username FROM users WHERE id = @id", ("@id", requestedBy)) as string;
            Exec(c, null, """
                INSERT INTO audit_trail (user_id, username, action, module, description, device_name)
                VALUES (@uid, @un, @a, @m, @d, 'Mobile API')
                """,
                ("@uid", requestedBy > 0 ? (object)requestedBy : null), ("@un", who), ("@a", action), ("@m", module), ("@d", description));
            ChangeSignal.Send(c, "audit_trail");
        }
        catch
        {
            // Audit logging must not break the request.
        }
    }


    public Dictionary<string, bool> GetPermissions(int userId, string role)
    {
        var permissions = new Dictionary<string, bool>(
            StringComparer.OrdinalIgnoreCase);

        using var connection = new MySqlConnection(_connectionString);
        connection.Open();

        using var command = new MySqlCommand("""
        SELECT
            modules.module_key,
            CASE
                WHEN @isSuperadmin = 1 THEN 1
                ELSE COALESCE(up.is_allowed, rp.is_allowed, 0)
            END AS effective_permission
        FROM (
            SELECT module_key
            FROM role_permissions
            WHERE role = @role

            UNION

            SELECT module_key
            FROM user_permissions
            WHERE user_id = @userId
        ) AS modules
        LEFT JOIN role_permissions rp
            ON rp.module_key = modules.module_key
            AND rp.role = @role
        LEFT JOIN user_permissions up
            ON up.module_key = modules.module_key
            AND up.user_id = @userId
        """, connection);

        command.Parameters.AddWithValue("@userId", userId);
        command.Parameters.AddWithValue("@role", role);
        command.Parameters.AddWithValue(
            "@isSuperadmin",
            role.Equals("superadmin",
                StringComparison.OrdinalIgnoreCase) ? 1 : 0);

        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            string module = reader["module_key"].ToString()!;
            bool allowed =
                Convert.ToInt32(reader["effective_permission"]) != 0;

            permissions[module] = allowed;
        }

        return permissions;
    }

    public void LogAccessDenied(int userId, string username)
    {
        try
        {
            using var connection = new MySqlConnection(_connectionString);
            connection.Open();
            WriteAudit(connection, userId, username,
                "LOGIN_DENIED", "No mobile app permission");
        }
        catch
        {
            // Audit logging must not interrupt login.
        }
    }

    private static void WriteAudit(
        MySqlConnection connection,
        int? userId,
        string username,
        string action,
        string description)
    {
        try
        {
            using var command = new MySqlCommand("""
                INSERT INTO audit_trail
                    (user_id, username, action, module, description, device_name)
                VALUES
                    (@uid, @username, @action, 'Login', @description, 'Mobile API')
                """, connection);

            command.Parameters.AddWithValue("@uid",
                userId.HasValue ? userId.Value : DBNull.Value);
            command.Parameters.AddWithValue("@username", username);
            command.Parameters.AddWithValue("@action", action);
            command.Parameters.AddWithValue("@description", description);

            command.ExecuteNonQuery();
            ChangeSignal.Send(connection, "audit_trail");
        }
        catch
        {
            // Audit logging must not interrupt login.
        }
    }

    // ---------------------------------------------------------------
    // Inventory (products, categories, stock movements)
    // ---------------------------------------------------------------
    public record ProductDto(
        int Id,
        int CategoryId,
        string CategoryName,
        string Name,
        string Measurement,
        string Barcode,
        decimal SellingPrice,
        decimal QtyOnHand,
        decimal LowStockThreshold,
        string Status,
        string Unit,
        decimal? BoxSize = null,
        decimal? BoxPrice = null);

    public record StockSummary(int Total, int Low, int Out);

    public record ProductPage(
        int Total,
        StockSummary Summary,
        List<ProductDto> Items);

    public record MovementDto(
        long Id,
        string Type,
        decimal QtyChange,
        decimal BalanceAfter,
        string? ReferenceType,
        int? ReferenceId,
        string? User,
        DateTime CreatedAt);

    public record ProductDetailDto(
        ProductDto Product,
        List<MovementDto> Movements);

    public record CategoryDto(int Id, string Name, int ProductCount);

    private const string ProductSelect = """
        SELECT p.id, p.category_id, c.name AS category_name, p.name,
               p.measurement, p.barcode, p.selling_price,
               p.qty_on_hand, p.low_stock_threshold, p.unit, p.box_size, p.box_price
        FROM products p
        JOIN categories c ON c.id = p.category_id
        """;

    // ---------------------------------------------------------------
    // Product list
    // ---------------------------------------------------------------
    public ProductPage GetProducts(
        string? search, int? categoryId, string stock, int page, int pageSize)
    {
        using var connection = new MySqlConnection(_connectionString);
        connection.Open();

        var where = BuildWhere(search, categoryId, stock);

        int total;
        using (var countCmd = new MySqlCommand(
            "SELECT COUNT(*) FROM products p " + where, connection))
        {
            AddFilterParams(countCmd, search, categoryId);
            total = Convert.ToInt32(countCmd.ExecuteScalar());
        }

        var items = new List<ProductDto>();
        using (var listCmd = new MySqlCommand(
            ProductSelect + "\n" + where +
            "\nORDER BY p.name, p.measurement LIMIT @limit OFFSET @offset",
            connection))
        {
            AddFilterParams(listCmd, search, categoryId);
            listCmd.Parameters.AddWithValue("@limit", pageSize);
            listCmd.Parameters.AddWithValue("@offset", (page - 1) * pageSize);

            using var reader = listCmd.ExecuteReader();
            while (reader.Read())
            {
                items.Add(ReadProduct(reader));
            }
        }

        return new ProductPage(total, GetSummary(connection), items);
    }

    private static StockSummary GetSummary(MySqlConnection connection)
    {
        using var cmd = new MySqlCommand("""
            SELECT COUNT(*),
                   COALESCE(SUM(qty_on_hand > 0
                                AND qty_on_hand <= low_stock_threshold), 0),
                   COALESCE(SUM(qty_on_hand <= 0), 0)
            FROM products
            """, connection);

        using var reader = cmd.ExecuteReader();
        reader.Read();

        return new StockSummary(
            Convert.ToInt32(reader[0]),
            Convert.ToInt32(reader[1]),
            Convert.ToInt32(reader[2]));
    }

    private static string BuildWhere(
        string? search, int? categoryId, string stock)
    {
        var clauses = new List<string>();

        if (!string.IsNullOrWhiteSpace(search))
        {
            clauses.Add("(p.name LIKE @search OR p.barcode LIKE @search " +
                        "OR p.measurement LIKE @search)");
        }

        if (categoryId.HasValue)
        {
            clauses.Add("p.category_id = @categoryId");
        }

        if (stock == "out")
        {
            clauses.Add("(p.qty_on_hand <= 0)");
        }
        else if (stock == "low")
        {
            clauses.Add("(p.qty_on_hand > 0 " +
                        "AND p.qty_on_hand <= p.low_stock_threshold)");
        }

        return clauses.Count == 0
            ? ""
            : "WHERE " + string.Join(" AND ", clauses);
    }

    private static void AddFilterParams(
        MySqlCommand command, string? search, int? categoryId)
    {
        if (!string.IsNullOrWhiteSpace(search))
        {
            command.Parameters.AddWithValue(
                "@search", "%" + search.Trim() + "%");
        }

        if (categoryId.HasValue)
        {
            command.Parameters.AddWithValue("@categoryId", categoryId.Value);
        }
    }

    // ---------------------------------------------------------------
    // One product with its recent stock movements
    // ---------------------------------------------------------------
    public ProductDetailDto? GetProduct(int id)
    {
        using var connection = new MySqlConnection(_connectionString);
        connection.Open();

        ProductDto? product = null;

        using (var cmd = new MySqlCommand(
            ProductSelect + "\nWHERE p.id = @id", connection))
        {
            cmd.Parameters.AddWithValue("@id", id);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                product = ReadProduct(reader);
            }
        }

        if (product == null)
        {
            return null;
        }

        var movements = new List<MovementDto>();

        using (var cmd = new MySqlCommand("""
            SELECT m.id, m.movement_type, m.qty_change, m.balance_after,
                   m.reference_type, m.reference_id, u.username, m.created_at
            FROM inventory_movements m
            LEFT JOIN users u ON u.id = m.user_id
            WHERE m.product_id = @id
            ORDER BY m.created_at DESC, m.id DESC
            LIMIT 30
            """, connection))
        {
            cmd.Parameters.AddWithValue("@id", id);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                movements.Add(new MovementDto(
                    Convert.ToInt64(reader["id"]),
                    reader["movement_type"].ToString()!,
                    Convert.ToDecimal(reader["qty_change"]),
                    Convert.ToDecimal(reader["balance_after"]),
                    NullableString(reader, "reference_type"),
                    NullableInt(reader, "reference_id"),
                    NullableString(reader, "username"),
                    Convert.ToDateTime(reader["created_at"])));
            }
        }

        return new ProductDetailDto(product, movements);
    }

    // ---------------------------------------------------------------
    // Categories
    // ---------------------------------------------------------------
    public List<CategoryDto> GetCategories()
    {
        using var connection = new MySqlConnection(_connectionString);
        connection.Open();

        using var cmd = new MySqlCommand("""
            SELECT c.id, c.name, COUNT(p.id) AS product_count
            FROM categories c
            LEFT JOIN products p ON p.category_id = c.id
            GROUP BY c.id, c.name
            ORDER BY c.name
            """, connection);

        var list = new List<CategoryDto>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new CategoryDto(
                Convert.ToInt32(reader["id"]),
                reader["name"].ToString()!,
                Convert.ToInt32(reader["product_count"])));
        }

        return list;
    }

    // ---------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------
    private static ProductDto ReadProduct(MySqlDataReader reader)
    {
        decimal qty = Convert.ToDecimal(reader["qty_on_hand"]);
        decimal threshold = Convert.ToDecimal(reader["low_stock_threshold"]);

        return new ProductDto(
            Convert.ToInt32(reader["id"]),
            Convert.ToInt32(reader["category_id"]),
            reader["category_name"].ToString()!,
            reader["name"].ToString()!,
            reader["measurement"].ToString()!,
            reader["barcode"].ToString()!,
            Convert.ToDecimal(reader["selling_price"]),
            qty,
            threshold,
            StatusOf(qty, threshold),
            Units.Normalize(reader["unit"]),
            reader["box_size"] is DBNull ? null : Convert.ToDecimal(reader["box_size"]),
            reader["box_price"] is DBNull ? null : Convert.ToDecimal(reader["box_price"]));
    }

    private static string StatusOf(decimal qty, decimal threshold) =>
        qty <= 0 ? "out" : qty <= threshold ? "low" : "in";

    private static string? NullableString(MySqlDataReader reader, string column)
    {
        var value = reader[column];
        return value is DBNull ? null : value.ToString();
    }

    private static int? NullableInt(MySqlDataReader reader, string column)
    {
        var value = reader[column];
        return value is DBNull ? null : Convert.ToInt32(value);
    }

    // ---------------------------------------------------------------
    // Dashboard
    // ---------------------------------------------------------------
    // A figure is null when the user may not see it: stock figures need Products, delivery figures need
    // Delivery (the Dashboard permission gives both). The phone then leaves that tile out.
    public record DashboardSummary(
        int? Products, int? LowStock, int? OutOfStock,
        int? DeliveriesToday, int? Drafts);

    public DashboardSummary GetDashboardSummary(bool stock, bool deliveries)
    {
        using var connection = new MySqlConnection(_connectionString);
        connection.Open();

        using var cmd = new MySqlCommand("""
            SELECT
                (SELECT COUNT(*) FROM products),
                (SELECT COUNT(*) FROM products
                    WHERE qty_on_hand > 0
                      AND qty_on_hand <= low_stock_threshold),
                (SELECT COUNT(*) FROM products WHERE qty_on_hand <= 0),
                (SELECT COUNT(*) FROM deliveries
                    WHERE status = 'sent' AND delivery_date = CURDATE()),
                (SELECT COUNT(*) FROM deliveries WHERE status = 'draft')
            """, connection);

        using var reader = cmd.ExecuteReader();
        reader.Read();

        return new DashboardSummary(
            stock ? Convert.ToInt32(reader[0]) : null,
            stock ? Convert.ToInt32(reader[1]) : null,
            stock ? Convert.ToInt32(reader[2]) : null,
            deliveries ? Convert.ToInt32(reader[3]) : null,
            deliveries ? Convert.ToInt32(reader[4]) : null);
    }

    // ===============================================================
    // Deliveries (same rules as the desktop DeliveryRepository)
    // ===============================================================
    public record SupplierDto(int Id, string CompanyName, string CompanyAddress, string Name);

    // Status: 'draft' (being typed) or 'sent' (in inventory). Older 'checking' batches from before ordering was removed can still exist.
    public record BatchDto(
        int Id, string BatchNo, string Status, DateTime DeliveryDate,
        decimal TotalCost, decimal ExpectedProfit,
        string CompanyName, string CompanyAddress, string Contact, int ItemCount);

    // What was found over, damaged or wrong is kept on each line of every delivery.
    // CostMode "kilo" (bought by weight): WeightKg is the total kilos on the supplier's receipt and
    // EnteredCost the price of one kilo; null for every other line.
    public record DeliveryItemDto(
        int Id, int ProductId, string Name, string Measurement, string Barcode,
        string Category, decimal Qty, decimal QtyRemaining, decimal CostPrice,
        string CostMode, decimal PackSize, decimal EnteredCost, decimal SellingPrice,
        decimal LineCost, decimal ExpectedProfit, string Unit,
        decimal QtyOver = 0m, decimal QtyDamaged = 0m, decimal QtyWrong = 0m,
        decimal? WeightKg = null, decimal? BoxSize = null);

    public record BatchDetailDto(
        int Id, string BatchNo, string Status, DateTime DeliveryDate, int SupplierId,
        decimal TotalCost, decimal ExpectedProfit, DateTime? SentAt,
        string CompanyName, string CompanyAddress, string Contact,
        string? CreatedBy, string? SentBy, List<DeliveryItemDto> Items);

    public record LastPriceDto(
        decimal CostPrice, string CostMode, decimal PackSize, decimal EnteredCost,
        decimal SellingPrice, string BatchNo, DateTime DeliveryDate, string CompanyName,
        decimal? WeightKg = null);

    public record BatchOutcome(BatchResult Result, int Id = 0, string BatchNo = "");

    private MySqlConnection OpenDb()
    {
        var connection = new MySqlConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static MySqlCommand MakeCmd(
        MySqlConnection c, MySqlTransaction? tx, string sql, (string, object?)[] p)
    {
        var cmd = new MySqlCommand(sql, c, tx);
        foreach (var (name, value) in p)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }
        return cmd;
    }

    private static int Exec(
        MySqlConnection c, MySqlTransaction? tx, string sql, params (string, object?)[] p)
    {
        using var cmd = MakeCmd(c, tx, sql, p);
        return cmd.ExecuteNonQuery();
    }

    private static object? Scal(
        MySqlConnection c, MySqlTransaction? tx, string sql, params (string, object?)[] p)
    {
        using var cmd = MakeCmd(c, tx, sql, p);
        var o = cmd.ExecuteScalar();
        return o is DBNull ? null : o;
    }

    private static string? Str(MySqlDataReader r, string col)
    {
        var o = r[col];
        return o is DBNull ? null : o.ToString();
    }

    private static void RecalcTotals(MySqlConnection c, MySqlTransaction tx, int batchId)
    {
        Exec(c, tx, """
            UPDATE deliveries SET
              total_cost = (SELECT COALESCE(SUM(line_cost), 0)
                            FROM delivery_items WHERE delivery_id = @b),
              expected_profit = (SELECT COALESCE(SUM(expected_profit), 0)
                                 FROM delivery_items WHERE delivery_id = @b)
            WHERE id = @b
            """, ("@b", batchId));
    }

    // A batch can still be changed only while it is a 'draft' (not yet sent to inventory).
    private static bool IsDraft(MySqlConnection c, MySqlTransaction tx, int batchId)
    {
        var o = Scal(c, tx, "SELECT status FROM deliveries WHERE id = @b FOR UPDATE", ("@b", batchId));
        return o?.ToString() == "draft";
    }

    private bool BatchExists(MySqlConnection c, int batchId) =>
        Scal(c, null, "SELECT id FROM deliveries WHERE id = @b", ("@b", batchId)) != null;

    // The same entry the desktop writes, marked as coming from the mobile app.
    private void AuditDelivery(int userId, string action, string description)
    {
        try
        {
            using var c = OpenDb();
            var username = Scal(c, null, "SELECT username FROM users WHERE id = @id", ("@id", userId)) as string;

            Exec(c, null, """
                INSERT INTO audit_trail
                    (user_id, username, action, module, description, device_name)
                VALUES (@uid, @un, @a, 'Delivery', @d, 'Mobile API')
                """,
                ("@uid", userId > 0 ? (object)userId : null),
                ("@un", username),
                ("@a", action),
                ("@d", description));
            ChangeSignal.Send(c, "audit_trail");
        }
        catch
        {
            // Audit logging must not break the request.
        }
    }

    // ---------------- reading ----------------
    public List<SupplierDto> GetSuppliers()
    {
        using var c = OpenDb();
        using var cmd = new MySqlCommand(
            "SELECT id, company_name, company_address, name FROM suppliers " +
            "ORDER BY company_name, company_address", c);
        using var r = cmd.ExecuteReader();

        var list = new List<SupplierDto>();
        while (r.Read())
        {
            list.Add(new SupplierDto(
                Convert.ToInt32(r["id"]),
                r["company_name"].ToString()!,
                r["company_address"].ToString()!,
                r["name"].ToString()!));
        }
        return list;
    }

    // filter: "all", "draft" or "sent". Drafts first.
    public List<BatchDto> GetBatches(string filter)
    {
        var sql = """
            SELECT d.id, d.batch_no, d.status, d.delivery_date, d.total_cost, d.expected_profit,
                   s.company_name, s.company_address, s.name AS contact,
                   (SELECT COUNT(*) FROM delivery_items i WHERE i.delivery_id = d.id) AS item_count
            FROM deliveries d
            INNER JOIN suppliers s ON s.id = d.supplier_id
            WHERE 1 = 1
            """;
        if (filter == "draft") sql += "\nAND d.status IN ('draft', 'checking')";
        if (filter == "sent") sql += "\nAND d.status = 'sent'";
        sql += "\nORDER BY (d.status <> 'sent') DESC, d.id DESC LIMIT 300";

        using var c = OpenDb();
        using var cmd = new MySqlCommand(sql, c);
        using var r = cmd.ExecuteReader();

        var list = new List<BatchDto>();
        while (r.Read())
        {
            list.Add(new BatchDto(
                Convert.ToInt32(r["id"]),
                r["batch_no"].ToString()!,
                r["status"].ToString()!,
                Convert.ToDateTime(r["delivery_date"]),
                Convert.ToDecimal(r["total_cost"]),
                Convert.ToDecimal(r["expected_profit"]),
                r["company_name"].ToString()!,
                r["company_address"].ToString()!,
                r["contact"].ToString()!,
                Convert.ToInt32(r["item_count"])));
        }
        return list;
    }

    public BatchDetailDto? GetBatchDetail(int batchId)
    {
        using var c = OpenDb();

        int id, supplierId;
        string batchNo, status, company, address, contact;
        DateTime deliveryDate;
        DateTime? sentAt;
        decimal totalCost, expectedProfit;
        string? createdBy, sentBy;

        using (var cmd = new MySqlCommand("""
            SELECT d.id, d.batch_no, d.status, d.delivery_date, d.supplier_id,
                   d.total_cost, d.expected_profit, d.sent_at,
                   s.company_name, s.company_address, s.name AS contact,
                   (SELECT u.full_name FROM users u WHERE u.id = d.created_by) AS created_by_name,
                   (SELECT u.full_name FROM users u WHERE u.id = d.sent_by) AS sent_by_name
            FROM deliveries d
            INNER JOIN suppliers s ON s.id = d.supplier_id
            WHERE d.id = @id
            """, c))
        {
            cmd.Parameters.AddWithValue("@id", batchId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;

            id = Convert.ToInt32(r["id"]);
            batchNo = r["batch_no"].ToString()!;
            status = r["status"].ToString()!;
            deliveryDate = Convert.ToDateTime(r["delivery_date"]);
            supplierId = Convert.ToInt32(r["supplier_id"]);
            totalCost = Convert.ToDecimal(r["total_cost"]);
            expectedProfit = Convert.ToDecimal(r["expected_profit"]);
            sentAt = r["sent_at"] is DBNull ? null : Convert.ToDateTime(r["sent_at"]);
            company = r["company_name"].ToString()!;
            address = r["company_address"].ToString()!;
            contact = r["contact"].ToString()!;
            createdBy = Str(r, "created_by_name");
            sentBy = Str(r, "sent_by_name");
        }

        // the same columns as the desktop's DeliveryRepository.GetItems
        var items = new List<DeliveryItemDto>();
        using (var cmd = new MySqlCommand("""
            SELECT di.id, di.product_id, p.name, p.measurement, p.barcode, p.unit, c.name AS category,
                   di.qty, di.qty_remaining, di.cost_price, di.cost_mode, di.pack_size,
                   di.entered_cost, di.selling_price, di.line_cost, di.expected_profit,
                   di.qty_over, di.qty_damaged, di.qty_wrong, di.weight_kg, p.box_size
            FROM delivery_items di
            INNER JOIN products p ON p.id = di.product_id
            INNER JOIN categories c ON c.id = p.category_id
            WHERE di.delivery_id = @b
            ORDER BY di.id
            """, c))
        {
            cmd.Parameters.AddWithValue("@b", batchId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                items.Add(new DeliveryItemDto(
                    Convert.ToInt32(r["id"]),
                    Convert.ToInt32(r["product_id"]),
                    r["name"].ToString()!,
                    r["measurement"].ToString()!,
                    r["barcode"].ToString()!,
                    r["category"].ToString()!,
                    Convert.ToDecimal(r["qty"]),
                    Convert.ToDecimal(r["qty_remaining"]),
                    Convert.ToDecimal(r["cost_price"]),
                    r["cost_mode"].ToString()!,
                    Convert.ToDecimal(r["pack_size"]),
                    Convert.ToDecimal(r["entered_cost"]),
                    Convert.ToDecimal(r["selling_price"]),
                    Convert.ToDecimal(r["line_cost"]),
                    Convert.ToDecimal(r["expected_profit"]),
                    Units.Normalize(r["unit"]),
                    Convert.ToDecimal(r["qty_over"]),
                    Convert.ToDecimal(r["qty_damaged"]),
                    Convert.ToDecimal(r["qty_wrong"]),
                    r["weight_kg"] is DBNull ? null : Convert.ToDecimal(r["weight_kg"]),
                    r["box_size"] is DBNull ? null : Convert.ToDecimal(r["box_size"])));
            }
        }

        return new BatchDetailDto(
            id, batchNo, status, deliveryDate, supplierId, totalCost, expectedProfit, sentAt,
            company, address, contact, createdBy, sentBy, items);
    }

    // What this supplier company charged the last time it delivered this item (a batch that was sent).
    // Only a line of the same kind counts (@k): a by-weight line ("kilo") is compared with a by-weight line
    // (price per kilo), a piece or pack line ("each") with a piece or pack line (cost per piece).
    // The same query as the desktop's DeliveryRepository.LastPriceSql.
    private const string LastPriceSql = """
        SELECT di.cost_price, di.cost_mode, di.pack_size, di.entered_cost, di.weight_kg,
               di.selling_price, d.batch_no, d.delivery_date, s.company_name
        FROM delivery_items di
        INNER JOIN deliveries d ON d.id = di.delivery_id AND d.status = 'sent'
        INNER JOIN suppliers s ON s.id = d.supplier_id
        WHERE di.product_id = @p
          AND (CASE WHEN di.cost_mode = 'kilo' THEN 'kilo' ELSE 'each' END) = @k
          AND s.company_name =
              (SELECT s2.company_name FROM deliveries d2
               INNER JOIN suppliers s2 ON s2.id = d2.supplier_id WHERE d2.id = @b)
        ORDER BY d.sent_at DESC, d.id DESC
        LIMIT 1
        """;

    // costMode: "kilo" reads the last by-weight line, anything else the last piece or pack line.
    private static LastPriceDto? ReadLastPrice(
        MySqlConnection c, MySqlTransaction? tx, int batchId, int productId, string? costMode)
    {
        using var cmd = MakeCmd(c, tx, LastPriceSql, new (string, object?)[]
        {
            ("@p", productId), ("@b", batchId), ("@k", PriceLockRules.Kind(costMode)),
        });
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;

        return new LastPriceDto(
            Convert.ToDecimal(r["cost_price"]),
            r["cost_mode"].ToString()!,
            Convert.ToDecimal(r["pack_size"]),
            Convert.ToDecimal(r["entered_cost"]),
            Convert.ToDecimal(r["selling_price"]),
            r["batch_no"].ToString()!,
            Convert.ToDateTime(r["delivery_date"]),
            r["company_name"].ToString()!,
            r["weight_kg"] is DBNull ? null : Convert.ToDecimal(r["weight_kg"]));
    }

    public LastPriceDto? GetLastSupplierPrice(int batchId, int productId, string? costMode = null)
    {
        using var c = OpenDb();
        return ReadLastPrice(c, null, batchId, productId, costMode);
    }

    // ---------------- batches ----------------
    public BatchOutcome CreateDeliveryBatch(int supplierId, DateTime deliveryDate, int userId)
    {
        if (deliveryDate.Date > DateTime.Today) return new BatchOutcome(BatchResult.BadDate);

        for (int attempt = 1; attempt <= 5; attempt++)
        {
            using var c = OpenDb();

            string prefix = "DEL-" + deliveryDate.Year + "-";
            var last = Scal(c, null,
                "SELECT COALESCE(MAX(CAST(SUBSTRING(batch_no, 10) AS UNSIGNED)), 0) " +
                "FROM deliveries WHERE batch_no LIKE @p",
                ("@p", prefix + "%"));
            string batchNo = prefix + (Convert.ToInt32(last) + 1).ToString("0000");

            try
            {
                using var cmd = new MySqlCommand(
                    "INSERT INTO deliveries (batch_no, supplier_id, status, delivery_date, created_by) " +
                    "VALUES (@n, @s, 'draft', @d, @u)", c);
                cmd.Parameters.AddWithValue("@n", batchNo);
                cmd.Parameters.AddWithValue("@s", supplierId);
                cmd.Parameters.AddWithValue("@d", deliveryDate.Date);
                cmd.Parameters.AddWithValue("@u", userId > 0 ? (object)userId : DBNull.Value);
                cmd.ExecuteNonQuery();
                int newId = Convert.ToInt32(cmd.LastInsertedId);

                AuditDelivery(userId, "ADD",
                    "Started delivery batch " + batchNo + " (id " + newId + ") from the mobile app");
                return new BatchOutcome(BatchResult.Ok, newId, batchNo);
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                // someone took this number a moment ago: try the next one
            }
            catch (MySqlException ex) when (ex.Number == 1452)
            {
                return new BatchOutcome(BatchResult.NotFound);
            }
        }
        return new BatchOutcome(BatchResult.Failed);
    }

    public BatchResult UpdateDeliveryBatch(int batchId, int supplierId, DateTime deliveryDate, int userId)
    {
        if (deliveryDate.Date > DateTime.Today) return BatchResult.BadDate;

        try
        {
            using var c = OpenDb();
            int rows = Exec(c, null,
                "UPDATE deliveries SET supplier_id = @s, delivery_date = @d WHERE id = @id AND status = 'draft'",
                ("@s", supplierId), ("@d", deliveryDate.Date), ("@id", batchId));

            var status = Scal(c, null, "SELECT status FROM deliveries WHERE id = @id", ("@id", batchId))?.ToString();
            if (status == null) return BatchResult.NotFound;
            if (rows == 0 && status != "draft") return BatchResult.NotDraft;

            var no = Scal(c, null, "SELECT batch_no FROM deliveries WHERE id = @id", ("@id", batchId));
            AuditDelivery(userId, "EDIT", "Changed details of batch " + no + " from the mobile app");
            return BatchResult.Ok;
        }
        catch (MySqlException ex) when (ex.Number == 1452)
        {
            return BatchResult.NotFound;
        }
    }

    public BatchResult DeleteDeliveryBatch(int batchId, int userId)
    {
        using var c = OpenDb();
        var no = Scal(c, null, "SELECT batch_no FROM deliveries WHERE id = @id", ("@id", batchId));
        int rows = Exec(c, null,
            "DELETE FROM deliveries WHERE id = @id AND status IN ('draft', 'checking')", ("@id", batchId));

        if (rows == 1)
        {
            AuditDelivery(userId, "DELETE", "Deleted draft batch " + no + " from the mobile app");
            return BatchResult.Ok;
        }
        return BatchExists(c, batchId) ? BatchResult.NotDraft : BatchResult.NotFound;
    }

    // ---------------- lines ----------------
    // costMode "kilo":  (an item sold per piece, bought by weight) quantity is the pieces received, weightKg the total kilos
    //                   on the supplier's receipt and enteredCost the price of ONE kilo. The whole weight is paid for.
    // costMode "piece": quantity is pieces (or kilos, for an item sold per kilo), enteredCost is the cost of ONE piece / kilo.
    // costMode "pack":  quantity is whole packs, packSize is the pieces (or kilos) in one pack, enteredCost is the cost of ONE pack.
    // Same rules as the desktop DeliveryRepository.SaveItem.
    public BatchResult SaveDeliveryItem(
        int batchId, int productId, decimal quantity, string costMode, decimal packSize,
        decimal enteredCost, decimal price, bool costChangeConfirmed, int userId, string? approverName = null,
        decimal weightKg = 0m)
    {
        // approverName: the Admin or Superadmin who approved a supplier price change (null when nobody did)
        bool byPack = costMode == "pack";
        bool byKilo = costMode == "kilo";
        if (!byPack) packSize = 1m;

        string unit;
        using (var uc = OpenDb())
        {
            var u = Scal(uc, null, "SELECT unit FROM products WHERE id = @p", ("@p", productId));
            if (u == null) return BatchResult.Invalid;
            unit = Units.Normalize(u);
        }
        bool kilo = Units.IsKilo(unit);

        if (enteredCost <= 0m || price <= 0m) return BatchResult.Invalid;
        if (byKilo)
        {
            // only an item sold per piece can be bought by weight, and the numbers must make sense
            if (kilo) return BatchResult.Invalid;
            if (WeightCost.Problem(quantity, weightKg, enteredCost).Length > 0) return BatchResult.Invalid;
            if (Units.Problem(quantity, unit) != null) return BatchResult.Invalid;
        }
        else if (byPack)
        {
            // whole packs; a pack holds at least 2 pieces, or any weight for kilos (a 25 kg sack)
            if (quantity <= 0m || quantity != Math.Truncate(quantity)) return BatchResult.Invalid;
            if (Units.Problem(packSize, unit) != null || (!kilo && packSize < 2m)) return BatchResult.Invalid;
        }
        else if (Units.Problem(quantity, unit) != null)
        {
            return BatchResult.Invalid;
        }

        decimal pieces = quantity * packSize;
        if (pieces != Units.Round(pieces, unit) || Units.Problem(pieces, unit) != null) return BatchResult.Invalid;
        decimal unitCost = byKilo
            ? WeightCost.UnitCost(quantity, weightKg, enteredCost)
            : byPack
                ? Math.Round(enteredCost / packSize, 4, MidpointRounding.AwayFromZero)
                : enteredCost;
        if (unitCost < 0.0001m) return BatchResult.Invalid;

        decimal lineCost = byKilo
            ? WeightCost.LineCost(weightKg, enteredCost)
            : Math.Round(byPack ? quantity * enteredCost : pieces * enteredCost, 2, MidpointRounding.AwayFromZero);
        decimal profit = Units.LineTotal(pieces, price) - lineCost;
        string modeText = byKilo ? "kilo" : byPack ? "pack" : "piece";
        object? weightValue = byKilo ? weightKg : null;
        // like with like: the price per kilo for a by-weight line, the cost per piece for the others
        decimal nowValue = PriceLockRules.ComparedValue(modeText, unitCost, enteredCost);

        LastPriceDto? last;
        string batchNo;
        bool approved = false;

        using (var c = OpenDb())
        using (var tx = c.BeginTransaction())
        {
            try
            {
                if (!IsDraft(c, tx, batchId))
                {
                    tx.Rollback();
                    return BatchExists(c, batchId) ? BatchResult.NotDraft : BatchResult.NotFound;
                }

                // Only a 'draft' changes here (IsDraft), so a batch being checked against an order, which re-costs
                // its lines per piece, never gets a by-weight line: the desktop refuses that the same way.

                // the cost is locked to what this supplier charged last time for a line of the same kind (per
                // piece, or per kilo when bought by weight). A different cost needs the change confirmed AND
                // approved by an Admin or the Superadmin, unless it is the cost this line already has (approved
                // when it was saved).
                last = ReadLastPrice(c, tx, batchId, productId, modeText);
                decimal? lastValue = last == null
                    ? null
                    : PriceLockRules.ComparedValue(last.CostMode, last.CostPrice, last.EnteredCost);

                object? existing = null;
                decimal? keptValue = null;
                using (var ecmd = MakeCmd(c, tx,
                    "SELECT id, cost_price, cost_mode, entered_cost FROM delivery_items WHERE delivery_id = @b AND product_id = @p LIMIT 1",
                    new (string, object?)[] { ("@b", batchId), ("@p", productId) }))
                using (var er = ecmd.ExecuteReader())
                {
                    if (er.Read())
                    {
                        existing = er["id"];
                        keptValue = PriceApproval.KeptValue(modeText, er["cost_mode"].ToString(),
                            Convert.ToDecimal(er["cost_price"]), Convert.ToDecimal(er["entered_cost"]));
                    }
                }

                if (PriceApproval.NeedsApproval(nowValue, lastValue, keptValue))
                {
                    if (!costChangeConfirmed)
                    {
                        tx.Rollback();
                        return BatchResult.PriceLocked;
                    }
                    if (string.IsNullOrEmpty(approverName))
                    {
                        tx.Rollback();
                        return BatchResult.ApprovalNeeded;
                    }
                    approved = true;
                }

                if (existing != null)
                {
                    Exec(c, tx, """
                        UPDATE delivery_items SET qty = @q, cost_price = @c, cost_mode = @m,
                               pack_size = @k, entered_cost = @e, selling_price = @s,
                               line_cost = @lc, expected_profit = @ep, weight_kg = @w
                        WHERE id = @id
                        """,
                        ("@q", pieces), ("@c", unitCost), ("@m", modeText), ("@k", packSize),
                        ("@e", enteredCost), ("@s", price), ("@lc", lineCost), ("@ep", profit),
                        ("@w", weightValue), ("@id", Convert.ToInt32(existing)));
                }
                else
                {
                    Exec(c, tx, """
                        INSERT INTO delivery_items
                            (delivery_id, product_id, qty, qty_remaining, cost_price, cost_mode,
                             pack_size, entered_cost, selling_price, line_cost, expected_profit, weight_kg)
                        VALUES (@b, @p, @q, 0, @c, @m, @k, @e, @s, @lc, @ep, @w)
                        """,
                        ("@b", batchId), ("@p", productId), ("@q", pieces), ("@c", unitCost),
                        ("@m", modeText), ("@k", packSize), ("@e", enteredCost), ("@s", price),
                        ("@lc", lineCost), ("@ep", profit), ("@w", weightValue));
                }

                RecalcTotals(c, tx, batchId);
                batchNo = Scal(c, tx, "SELECT batch_no FROM deliveries WHERE id = @b", ("@b", batchId))?.ToString() ?? "";
                tx.Commit();
            }
            catch (MySqlException)
            {
                tx.Rollback();
                return BatchResult.Failed;
            }
        }

        // an approved supplier price change is recorded in the audit trail
        // (a by-weight line by its price per kilo, the others by the cost per piece / kg)
        if (approved && last != null)
        {
            AuditDelivery(userId, "PRICE_CHANGE",
                "Supplier price changed from " + last.CompanyName + " for product id " + productId +
                ": " + PriceLockRules.ComparedValue(last.CostMode, last.CostPrice, last.EnteredCost).ToString("0.####") +
                " to " + nowValue.ToString("0.####") +
                (byKilo ? " per kg (bought by weight)" : kilo ? " per kg" : " per piece") +
                ", approved by " + approverName + " (batch " + batchNo + ", mobile app)");
        }

        return BatchResult.Ok;
    }

    public BatchResult RemoveDeliveryItem(int batchId, int itemId)
    {
        using var c = OpenDb();
        using var tx = c.BeginTransaction();
        try
        {
            if (!IsDraft(c, tx, batchId))
            {
                tx.Rollback();
                return BatchExists(c, batchId) ? BatchResult.NotDraft : BatchResult.NotFound;
            }

            Exec(c, tx, "DELETE FROM delivery_items WHERE id = @i AND delivery_id = @b",
                ("@i", itemId), ("@b", batchId));
            RecalcTotals(c, tx, batchId);
            tx.Commit();
            return BatchResult.Ok;
        }
        catch (MySqlException)
        {
            tx.Rollback();
            return BatchResult.Failed;
        }
    }

    // Puts the batch into inventory: stock goes up, the latest cost and selling price are saved
    // on each product, every item gets a stock-in movement, and the batch is locked. All or nothing.
    // What was found over, damaged or wrong leaves the shelf at once (it goes back to the supplier),
    // so the stock and its history always add up. The same as the desktop's DeliveryRepository.SendToInventory.
    public BatchResult SendDeliveryBatch(int batchId, int userId)
    {
        string batchNo = "";
        int lines = 0;
        decimal pieces = 0m, kilos = 0m;
        decimal totalCost = 0m, totalProfit = 0m;
        object? user = userId > 0 ? userId : null;

        using (var c = OpenDb())
        using (var tx = c.BeginTransaction())
        {
            try
            {
                if (!IsDraft(c, tx, batchId))
                {
                    tx.Rollback();
                    return BatchExists(c, batchId) ? BatchResult.NotDraft : BatchResult.NotFound;
                }

                using (var hcmd = MakeCmd(c, tx,
                    "SELECT batch_no FROM deliveries WHERE id = @b",
                    new (string, object?)[] { ("@b", batchId) }))
                using (var hr = hcmd.ExecuteReader())
                {
                    hr.Read();
                    batchNo = hr["batch_no"].ToString()!;
                }

                var items = new List<(int Id, int ProductId, decimal Qty, decimal Cost, decimal Price, decimal LineCost, decimal Profit, string Unit,
                                      decimal Over, decimal Damaged, decimal Wrong, bool NoWeight)>();
                using (var cmd = MakeCmd(c, tx,
                    "SELECT i.id, i.product_id, i.qty, i.cost_price, i.selling_price, i.line_cost, i.expected_profit, p.unit, " +
                    "i.qty_over, i.qty_damaged, i.qty_wrong, i.cost_mode, i.weight_kg " +
                    "FROM delivery_items i INNER JOIN products p ON p.id = i.product_id WHERE i.delivery_id = @b ORDER BY i.id",
                    new (string, object?)[] { ("@b", batchId) }))
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        items.Add((
                            Convert.ToInt32(r["id"]),
                            Convert.ToInt32(r["product_id"]),
                            Convert.ToDecimal(r["qty"]),
                            Convert.ToDecimal(r["cost_price"]),
                            Convert.ToDecimal(r["selling_price"]),
                            Convert.ToDecimal(r["line_cost"]),
                            Convert.ToDecimal(r["expected_profit"]),
                            Units.Normalize(r["unit"]),
                            Convert.ToDecimal(r["qty_over"]),
                            Convert.ToDecimal(r["qty_damaged"]),
                            Convert.ToDecimal(r["qty_wrong"]),
                            // a line bought by weight with no weight: its cost cannot be worked out
                            r["cost_mode"]?.ToString() == "kilo" && (r["weight_kg"] is DBNull || Convert.ToDecimal(r["weight_kg"]) <= 0m)));
                    }
                }

                if (items.Count == 0)
                {
                    tx.Rollback();
                    return BatchResult.Empty;
                }
                foreach (var it in items)
                {
                    if (it.Price <= 0m)
                    {
                        tx.Rollback();
                        return BatchResult.NoPrice;
                    }
                    if (it.Over + it.Damaged + it.Wrong > it.Qty || it.NoWeight)
                    {
                        tx.Rollback();
                        return BatchResult.Invalid;
                    }
                }

                foreach (var it in items)
                {
                    Exec(c, tx,
                        "UPDATE products SET qty_on_hand = qty_on_hand + @q, cost_price = @c, " +
                        "selling_price = @s WHERE id = @p",
                        ("@q", it.Qty), ("@c", it.Cost), ("@s", it.Price), ("@p", it.ProductId));

                    decimal balance = Convert.ToDecimal(Scal(c, tx,
                        "SELECT qty_on_hand FROM products WHERE id = @p", ("@p", it.ProductId)));

                    Exec(c, tx, """
                        INSERT INTO inventory_movements
                            (product_id, movement_type, qty_change, balance_after,
                             reference_type, reference_id, user_id)
                        VALUES (@p, 'delivery_in', @q, @bal, 'delivery', @b, @u)
                        """,
                        ("@p", it.ProductId), ("@q", it.Qty), ("@bal", balance),
                        ("@b", batchId), ("@u", user));

                    // over, damaged and wrong items leave the shelf now (the goods go back to the supplier);
                    // they are no longer tracked as supplier returns on the phone
                    decimal back = 0m;
                    foreach (var (q, reason) in new[] { (it.Over, "over"), (it.Damaged, "damaged"), (it.Wrong, "wrong_item") })
                    {
                        if (q <= 0m) continue;
                        back += q;
                        Exec(c, tx, "UPDATE products SET qty_on_hand = qty_on_hand - @q WHERE id = @p", ("@q", q), ("@p", it.ProductId));
                        balance = Convert.ToDecimal(Scal(c, tx, "SELECT qty_on_hand FROM products WHERE id = @p", ("@p", it.ProductId)));
                        Exec(c, tx, """
                            INSERT INTO inventory_movements
                                (product_id, movement_type, qty_change, balance_after, reference_type, reference_id, user_id)
                            VALUES (@p, 'damaged_out', @q, @bal, 'delivery', @b, @u)
                            """,
                            ("@p", it.ProductId), ("@q", -q), ("@bal", balance), ("@b", batchId), ("@u", user));
                    }

                    Exec(c, tx, "UPDATE delivery_items SET qty_remaining = qty - @back WHERE id = @i", ("@back", back), ("@i", it.Id));

                    lines++;
                    if (Units.IsKilo(it.Unit)) kilos += it.Qty; else pieces += it.Qty;
                    // the stored line cost is kept as it is: for a by-weight line it is already the whole weight
                    // (kilos x price per kilo), never pieces x price per kilo. Lines saved here have no over /
                    // damaged / wrong counts to take off, so nothing is re-costed.
                    totalCost += it.LineCost;
                    totalProfit += it.Profit;
                }

                RecalcTotals(c, tx, batchId);
                Exec(c, tx,
                    "UPDATE deliveries SET status = 'sent', sent_by = @u, sent_at = NOW() WHERE id = @b",
                    ("@u", user), ("@b", batchId));
                tx.Commit();
            }
            catch (MySqlException)
            {
                tx.Rollback();
                return BatchResult.Failed;
            }
        }

        AuditDelivery(userId, "SEND",
            "Sent batch " + batchNo + " to inventory from the mobile app: " + lines + " items (" +
            (kilos > 0m && pieces > 0m ? Units.Format(pieces, Units.Piece) + " + " + Units.Format(kilos, Units.Kilo)
             : kilos > 0m ? Units.Format(kilos, Units.Kilo) : Units.Format(pieces, Units.Piece)) +
            "), total cost " + totalCost.ToString("N2") +
            ", expected profit " + totalProfit.ToString("N2"));
        return BatchResult.Ok;
    }
}
