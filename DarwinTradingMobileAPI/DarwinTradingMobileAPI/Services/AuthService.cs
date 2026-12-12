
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
    /// <summary>The line came from the purchase order: check it instead of adding it again.</summary>
    OnOrder,
    /// <summary>The purchase order was closed or cancelled, or is not sent yet.</summary>
    OrderClosed,
    /// <summary>A line has no selling price yet.</summary>
    NoPrice,
    /// <summary>A delivery from this order is already being checked.</summary>
    AlreadyChecking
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
    /// Checks an Admin's or the Superadmin's login to approve a supplier price change (it does NOT sign them in).
    /// The same as the desktop's SupervisorAuth.Verify: a wrong password counts toward the same growing wait
    /// as signing in, and the answer never tells whether a username exists.
    /// </summary>
    public ApprovalResult VerifySupervisor(string? username, string? password, int requestedBy)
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
            AuditApproval(c, requestedBy, "OVERRIDE_FAILED", "Unknown approver username: " + username);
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
            AuditApproval(c, requestedBy, "OVERRIDE_FAILED", "Approval tried during the wait after wrong passwords for '" + realUsername + "'");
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
            AuditApproval(c, requestedBy, "OVERRIDE_FAILED", "Wrong password while approving a supplier price change for '" + realUsername + "'");
            return new ApprovalResult(false, "Invalid username or password.");
        }

        if (!isActive) return new ApprovalResult(false, "This account is disabled.");
        if (!isSuper && isLocked) return new ApprovalResult(false, "This account is locked.");
        if (!PriceApproval.IsApproverRole(role))
            return new ApprovalResult(false, "Only an Admin or the Superadmin can approve a supplier price change.");

        Exec(c, null, "UPDATE users SET failed_attempts = 0, locked_until = NULL WHERE id = @id", ("@id", id));
        return new ApprovalResult(true, "", fullName);
    }

    private static void AuditApproval(MySqlConnection c, int requestedBy, string action, string description)
    {
        try
        {
            var who = Scal(c, null, "SELECT username FROM users WHERE id = @id", ("@id", requestedBy)) as string;
            Exec(c, null, """
                INSERT INTO audit_trail (user_id, username, action, module, description, device_name)
                VALUES (@uid, @un, @a, 'Delivery', @d, 'Mobile API')
                """,
                ("@uid", requestedBy > 0 ? (object)requestedBy : null), ("@un", who), ("@a", action), ("@d", description));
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
        string Unit);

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
               p.qty_on_hand, p.low_stock_threshold, p.unit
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
            Units.Normalize(reader["unit"]));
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
    public record DashboardSummary(
        int Products, int LowStock, int OutOfStock,
        int DeliveriesToday, int Drafts);

    public DashboardSummary GetDashboardSummary()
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
            Convert.ToInt32(reader[0]),
            Convert.ToInt32(reader[1]),
            Convert.ToInt32(reader[2]),
            Convert.ToInt32(reader[3]),
            Convert.ToInt32(reader[4]));
    }

    // ===============================================================
    // Deliveries (same rules as the desktop DeliveryRepository)
    // ===============================================================
    public record SupplierDto(int Id, string CompanyName, string CompanyAddress, string Name);

    // Status: 'draft', 'checking' (made from a purchase order, not sent yet) or 'sent'. PoNo is "" without an order.
    public record BatchDto(
        int Id, string BatchNo, string Status, DateTime DeliveryDate,
        decimal TotalCost, decimal ExpectedProfit,
        string CompanyName, string CompanyAddress, string Contact, int ItemCount, string PoNo = "");

    // For a batch made from a purchase order also: OnOrder (the line is on the order), Ordered (qty),
    // OrderedCost (per piece / kilo), OrderedEntered (per pack or piece, as ordered), OwedBefore (still owed on
    // the order line from the other deliveries) and what was found over, damaged or wrong.
    public record DeliveryItemDto(
        int Id, int ProductId, string Name, string Measurement, string Barcode,
        string Category, decimal Qty, decimal QtyRemaining, decimal CostPrice,
        string CostMode, decimal PackSize, decimal EnteredCost, decimal SellingPrice,
        decimal LineCost, decimal ExpectedProfit, string Unit,
        bool OnOrder = false, decimal Ordered = 0m, decimal OrderedCost = 0m, decimal OrderedEntered = 0m,
        decimal OwedBefore = 0m, decimal QtyOver = 0m, decimal QtyDamaged = 0m, decimal QtyWrong = 0m);

    public record BatchDetailDto(
        int Id, string BatchNo, string Status, DateTime DeliveryDate, int SupplierId,
        decimal TotalCost, decimal ExpectedProfit, DateTime? SentAt,
        string CompanyName, string CompanyAddress, string Contact,
        string? CreatedBy, string? SentBy, List<DeliveryItemDto> Items,
        int PurchaseOrderId = 0, string PoNo = "");

    public record LastPriceDto(
        decimal CostPrice, string CostMode, decimal PackSize, decimal EnteredCost,
        decimal SellingPrice, string BatchNo, DateTime DeliveryDate, string CompanyName);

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

    // A batch can still be changed while it is a 'draft', or 'checking' (made from a purchase order, not sent yet).
    private static bool IsDraft(MySqlConnection c, MySqlTransaction tx, int batchId)
    {
        var o = Scal(c, tx, "SELECT status FROM deliveries WHERE id = @b FOR UPDATE", ("@b", batchId));
        return OrderMath.IsOpenStatus(o?.ToString());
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
                   s.company_name, s.company_address, s.name AS contact, COALESCE(po.po_no, '') AS po_no,
                   (SELECT COUNT(*) FROM delivery_items i WHERE i.delivery_id = d.id) AS item_count
            FROM deliveries d
            INNER JOIN suppliers s ON s.id = d.supplier_id
            LEFT JOIN purchase_orders po ON po.id = d.purchase_order_id
            WHERE 1 = 1
            """;  // 'checking' = a delivery from a purchase order, not sent yet (the same list as the desktop)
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
                Convert.ToInt32(r["item_count"]),
                r["po_no"].ToString()!));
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
        int poId;
        string poNo;

        using (var cmd = new MySqlCommand("""
            SELECT d.id, d.batch_no, d.status, d.delivery_date, d.supplier_id,
                   d.total_cost, d.expected_profit, d.sent_at,
                   s.company_name, s.company_address, s.name AS contact,
                   COALESCE(d.purchase_order_id, 0) AS po_id,
                   COALESCE((SELECT po.po_no FROM purchase_orders po WHERE po.id = d.purchase_order_id), '') AS po_no,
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
            poId = Convert.ToInt32(r["po_id"]);
            poNo = r["po_no"].ToString()!;
        }

        // the same columns as the desktop's DeliveryRepository.GetItems (owed_raw: still owed on the order line)
        var items = new List<DeliveryItemDto>();
        using (var cmd = new MySqlCommand($"""
            SELECT di.id, di.product_id, p.name, p.measurement, p.barcode, p.unit, c.name AS category,
                   di.qty, di.qty_remaining, di.cost_price, di.cost_mode, di.pack_size,
                   di.entered_cost, di.selling_price, di.line_cost, di.expected_profit,
                   di.qty_over, di.qty_damaged, di.qty_wrong, (di.po_item_id IS NOT NULL) AS on_order,
                   COALESCE(i.qty, 0) AS ordered, COALESCE(i.cost_price, 0) AS ordered_cost,
                   COALESCE(i.entered_cost, 0) AS ordered_entered,
                   IF(i.id IS NULL, 0, i.qty - {ReceivedSql} - {WrittenOffSql}) AS owed_raw
            FROM delivery_items di
            INNER JOIN products p ON p.id = di.product_id
            INNER JOIN categories c ON c.id = p.category_id
            LEFT JOIN purchase_order_items i ON i.id = di.po_item_id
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
                    Convert.ToInt64(r["on_order"]) != 0,
                    Convert.ToDecimal(r["ordered"]),
                    Convert.ToDecimal(r["ordered_cost"]),
                    Convert.ToDecimal(r["ordered_entered"]),
                    Math.Max(0m, Convert.ToDecimal(r["owed_raw"])),
                    Convert.ToDecimal(r["qty_over"]),
                    Convert.ToDecimal(r["qty_damaged"]),
                    Convert.ToDecimal(r["qty_wrong"])));
            }
        }

        return new BatchDetailDto(
            id, batchNo, status, deliveryDate, supplierId, totalCost, expectedProfit, sentAt,
            company, address, contact, createdBy, sentBy, items, poId, poNo);
    }

    // What this supplier company charged the last time it delivered this item.
    private const string LastPriceSql = """
        SELECT di.cost_price, di.cost_mode, di.pack_size, di.entered_cost,
               di.selling_price, d.batch_no, d.delivery_date, s.company_name
        FROM delivery_items di
        INNER JOIN deliveries d ON d.id = di.delivery_id AND d.status = 'sent'
        INNER JOIN suppliers s ON s.id = d.supplier_id
        WHERE di.product_id = @p AND s.company_name =
              (SELECT s2.company_name FROM deliveries d2
               INNER JOIN suppliers s2 ON s2.id = d2.supplier_id WHERE d2.id = @b)
        ORDER BY d.sent_at DESC, d.id DESC
        LIMIT 1
        """;

    private static LastPriceDto? ReadLastPrice(
        MySqlConnection c, MySqlTransaction? tx, int batchId, int productId)
    {
        using var cmd = MakeCmd(c, tx, LastPriceSql, new (string, object?)[] { ("@p", productId), ("@b", batchId) });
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
            r["company_name"].ToString()!);
    }

    public LastPriceDto? GetLastSupplierPrice(int batchId, int productId)
    {
        using var c = OpenDb();
        return ReadLastPrice(c, null, batchId, productId);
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
            // a batch made from a purchase order keeps the order's supplier: only its date can change
            int rows = Exec(c, null,
                "UPDATE deliveries SET supplier_id = @s, delivery_date = @d " +
                "WHERE id = @id AND (status = 'draft' OR (status = 'checking' AND supplier_id = @s))",
                ("@s", supplierId), ("@d", deliveryDate.Date), ("@id", batchId));

            var status = Scal(c, null, "SELECT status FROM deliveries WHERE id = @id", ("@id", batchId))?.ToString();
            if (status == null) return BatchResult.NotFound;
            if (rows == 0 && !OrderMath.IsOpenStatus(status)) return BatchResult.NotDraft;
            if (rows == 0 && status == "checking")
            {
                var same = Scal(c, null, "SELECT id FROM deliveries WHERE id = @id AND supplier_id = @s", ("@id", batchId), ("@s", supplierId));
                if (same == null) return BatchResult.NotDraft;
            }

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
            // a batch made from an order changes what the order shows as being checked
            try { Exec(c, null, "INSERT INTO change_log (module) VALUES ('purchase_orders')"); } catch (MySqlException) { }
            return BatchResult.Ok;
        }
        return BatchExists(c, batchId) ? BatchResult.NotDraft : BatchResult.NotFound;
    }

    // ---------------- lines ----------------
    // costMode "piece": quantity is pieces (or kilos, for an item sold per kilo), enteredCost is the cost of ONE piece / kilo.
    // costMode "pack":  quantity is whole packs, packSize is the pieces (or kilos) in one pack, enteredCost is the cost of ONE pack.
    // Same rules as the desktop DeliveryRepository.SaveItem.
    public BatchResult SaveDeliveryItem(
        int batchId, int productId, decimal quantity, string costMode, decimal packSize,
        decimal enteredCost, decimal price, bool costChangeConfirmed, int userId, string? approverName = null)
    {
        // approverName: the Admin or Superadmin who approved a supplier price change (null when nobody did)
        bool byPack = costMode == "pack";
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
        if (byPack)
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
        decimal unitCost = byPack
            ? Math.Round(enteredCost / packSize, 4, MidpointRounding.AwayFromZero)
            : enteredCost;
        if (unitCost < 0.0001m) return BatchResult.Invalid;

        decimal lineCost = Math.Round(
            byPack ? quantity * enteredCost : pieces * enteredCost,
            2, MidpointRounding.AwayFromZero);
        decimal profit = Units.LineTotal(pieces, price) - lineCost;
        string modeText = byPack ? "pack" : "piece";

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

                // the cost is locked to what this supplier charged last time (per piece). A different cost
                // needs the change confirmed AND approved by an Admin or the Superadmin, unless it is the cost
                // this line already has (approved when it was saved).
                last = ReadLastPrice(c, tx, batchId, productId);

                object? existing = null;
                decimal? keptCost = null;
                bool onOrder = false;
                using (var ecmd = MakeCmd(c, tx,
                    "SELECT id, cost_price, po_item_id FROM delivery_items WHERE delivery_id = @b AND product_id = @p LIMIT 1",
                    new (string, object?)[] { ("@b", batchId), ("@p", productId) }))
                using (var er = ecmd.ExecuteReader())
                {
                    if (er.Read())
                    {
                        existing = er["id"];
                        keptCost = Convert.ToDecimal(er["cost_price"]);
                        onOrder = er["po_item_id"] is not DBNull;
                    }
                }
                if (onOrder)
                {
                    // a line of the purchase order is checked, not typed again (its over / damaged counts would not fit)
                    tx.Rollback();
                    return BatchResult.OnOrder;
                }
                // an item of the order added by hand (its line was removed earlier) still counts for the order
                var poItem = Scal(c, tx,
                    "SELECT i.id FROM deliveries d INNER JOIN purchase_order_items i ON i.po_id = d.purchase_order_id " +
                    "WHERE d.id = @b AND i.product_id = @p", ("@b", batchId), ("@p", productId));

                if (PriceApproval.NeedsApproval(unitCost, last?.CostPrice, keptCost))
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
                               line_cost = @lc, expected_profit = @ep
                        WHERE id = @id
                        """,
                        ("@q", pieces), ("@c", unitCost), ("@m", modeText), ("@k", packSize),
                        ("@e", enteredCost), ("@s", price), ("@lc", lineCost), ("@ep", profit),
                        ("@id", Convert.ToInt32(existing)));
                }
                else
                {
                    Exec(c, tx, """
                        INSERT INTO delivery_items
                            (delivery_id, product_id, po_item_id, qty, qty_remaining, cost_price, cost_mode,
                             pack_size, entered_cost, selling_price, line_cost, expected_profit)
                        VALUES (@b, @p, @poi, @q, 0, @c, @m, @k, @e, @s, @lc, @ep)
                        """,
                        ("@b", batchId), ("@p", productId), ("@poi", poItem), ("@q", pieces), ("@c", unitCost),
                        ("@m", modeText), ("@k", packSize), ("@e", enteredCost), ("@s", price),
                        ("@lc", lineCost), ("@ep", profit));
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
        if (approved && last != null)
        {
            AuditDelivery(userId, "PRICE_CHANGE",
                "Supplier price changed from " + last.CompanyName + " for product id " + productId +
                ": " + last.CostPrice.ToString("0.####") + " to " + unitCost.ToString("0.####") +
                (kilo ? " per kg" : " per piece") + ", approved by " + approverName + " (batch " + batchNo + ", mobile app)");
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
    // A batch made from a purchase order also sends what was found over, damaged or wrong straight back out
    // to Supplier Returns (waiting for a letter), so the stock and its history always add up. The order must
    // still be sent. The same as the desktop's DeliveryRepository.SendToInventory.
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

                int supplierId, poId;
                string poNo;
                using (var hcmd = MakeCmd(c, tx,
                    "SELECT d.batch_no, d.supplier_id, COALESCE(d.purchase_order_id, 0) AS po_id, COALESCE(po.po_no, '') AS po_no " +
                    "FROM deliveries d LEFT JOIN purchase_orders po ON po.id = d.purchase_order_id WHERE d.id = @b",
                    new (string, object?)[] { ("@b", batchId) }))
                using (var hr = hcmd.ExecuteReader())
                {
                    hr.Read();
                    batchNo = hr["batch_no"].ToString()!;
                    supplierId = Convert.ToInt32(hr["supplier_id"]);
                    poId = Convert.ToInt32(hr["po_id"]);
                    poNo = hr["po_no"].ToString()!;
                }
                if (poId > 0)
                {
                    var poStatus = Scal(c, tx, "SELECT status FROM purchase_orders WHERE id = @p FOR UPDATE", ("@p", poId))?.ToString();
                    if (poStatus != "sent")
                    {
                        tx.Rollback();
                        return BatchResult.OrderClosed;
                    }
                }

                var items = new List<(int Id, int ProductId, int? PoItemId, decimal Qty, decimal Cost, decimal Price, decimal LineCost, decimal Profit, string Unit,
                                      decimal Over, decimal Damaged, decimal Wrong)>();
                using (var cmd = MakeCmd(c, tx,
                    "SELECT i.id, i.product_id, i.po_item_id, i.qty, i.cost_price, i.selling_price, i.line_cost, i.expected_profit, p.unit, " +
                    "i.qty_over, i.qty_damaged, i.qty_wrong " +
                    "FROM delivery_items i INNER JOIN products p ON p.id = i.product_id WHERE i.delivery_id = @b ORDER BY i.id",
                    new (string, object?)[] { ("@b", batchId) }))
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        items.Add((
                            Convert.ToInt32(r["id"]),
                            Convert.ToInt32(r["product_id"]),
                            r["po_item_id"] is DBNull ? null : Convert.ToInt32(r["po_item_id"]),
                            Convert.ToDecimal(r["qty"]),
                            Convert.ToDecimal(r["cost_price"]),
                            Convert.ToDecimal(r["selling_price"]),
                            Convert.ToDecimal(r["line_cost"]),
                            Convert.ToDecimal(r["expected_profit"]),
                            Units.Normalize(r["unit"]),
                            Convert.ToDecimal(r["qty_over"]),
                            Convert.ToDecimal(r["qty_damaged"]),
                            Convert.ToDecimal(r["qty_wrong"])));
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
                    if (it.Over + it.Damaged + it.Wrong > it.Qty)
                    {
                        tx.Rollback();
                        return BatchResult.Invalid;
                    }
                }

                bool anyReturn = false;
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

                    // over, damaged and wrong items go straight back out, to be returned to the supplier
                    decimal back = 0m;
                    foreach (var (q, reason) in new[] { (it.Over, "over"), (it.Damaged, "damaged"), (it.Wrong, "wrong_item") })
                    {
                        if (q <= 0m) continue;
                        back += q;
                        anyReturn = true;
                        string note = "Found when checking " + batchNo + (poNo.Length > 0 ? " (order " + poNo + ")" : "");
                        int returnId;
                        using (var rcmd = MakeCmd(c, tx, """
                            INSERT INTO supplier_returns
                                (product_id, supplier_id, delivery_id, delivery_item_id, po_item_id, po_treatment, qty, unit_cost, reason, note, status, created_by)
                            VALUES (@p, @s, @d, @i, @po, 'checking', @q, @c, @r, @n, 'pending', @u)
                            """,
                            new (string, object?)[] { ("@p", it.ProductId), ("@s", supplierId), ("@d", batchId), ("@i", it.Id), ("@po", it.PoItemId),
                                                      ("@q", q), ("@c", it.Cost), ("@r", reason), ("@n", note), ("@u", user) }))
                        {
                            rcmd.ExecuteNonQuery();
                            returnId = Convert.ToInt32(rcmd.LastInsertedId);
                        }
                        Exec(c, tx, "UPDATE products SET qty_on_hand = qty_on_hand - @q WHERE id = @p", ("@q", q), ("@p", it.ProductId));
                        balance = Convert.ToDecimal(Scal(c, tx, "SELECT qty_on_hand FROM products WHERE id = @p", ("@p", it.ProductId)));
                        Exec(c, tx, """
                            INSERT INTO inventory_movements
                                (product_id, movement_type, qty_change, balance_after, reference_type, reference_id, user_id)
                            VALUES (@p, 'damaged_out', @q, @bal, 'supplier_return', @r, @u)
                            """,
                            ("@p", it.ProductId), ("@q", -q), ("@bal", balance), ("@r", returnId), ("@u", user));
                    }

                    Exec(c, tx, "UPDATE delivery_items SET qty_remaining = qty - @back WHERE id = @i", ("@back", back), ("@i", it.Id));

                    lines++;
                    if (Units.IsKilo(it.Unit)) kilos += it.Qty; else pieces += it.Qty;
                    totalCost += it.LineCost;
                    totalProfit += it.Profit;
                }

                RecalcTotals(c, tx, batchId);
                Exec(c, tx,
                    "UPDATE deliveries SET status = 'sent', sent_by = @u, sent_at = NOW() WHERE id = @b",
                    ("@u", user), ("@b", batchId));
                // tables without a trigger signal the other laptops and phones by hand
                if (anyReturn) Exec(c, tx, "INSERT INTO change_log (module) VALUES ('supplier_returns')");
                if (poId > 0) Exec(c, tx, "INSERT INTO change_log (module) VALUES ('purchase_orders')");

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
