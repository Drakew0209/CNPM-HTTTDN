using InternetCafe.Backend.Data;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;

namespace InternetCafe.Backend.Services;

public sealed class CafeRepository(SqlConnectionFactory connections, ManagementRepository management)
{
    public async Task<object> WorkspaceAsync(IdentityContext identity, CancellationToken ct)
    {
        var customers = await CustomersAsync(identity, ct);
        var computers = await ComputersAsync(identity, ct);
        var categories = await CategoriesAsync(identity, ct);
        var products = await ProductsAsync(identity, ct);
        var orders = await OrdersAsync(identity, ct);
        var topups = await TopupsAsync(identity, ct);
        var sessions = await SessionsAsync(identity, ct);
        var transactions = await TransactionsAsync(identity, ct);
        var revenueTransactions = await RevenueTransactionsAsync(identity, ct);
        var games = await GamesAsync(ct);
        var combos = await CombosAsync(ct);
        Promotion? topupPromotion = null;
        if (identity.Role == Roles.Customer)
        {
            await using var connection = await connections.OpenAsync(ct);
            topupPromotion = Promotion.BestForTopup(await PromotionRepository.ReadAsync(connection, null, true, ct));
        }
        var managementWorkspace = await management.WorkspaceAsync(identity, ct);
        return new
        {
            computers, customers, products, categories, orders, topups, transactions, revenueTransactions, games, combos, topupPromotion,
            suppliers = managementWorkspace.Suppliers, inventory = managementWorkspace.Inventory, feedback = managementWorkspace.Feedback, surveys = managementWorkspace.Surveys,
            employees = managementWorkspace.Employees, shifts = managementWorkspace.Shifts, schedules = managementWorkspace.Schedules, leaves = managementWorkspace.Leaves,
            attendance = managementWorkspace.Attendance, payroll = managementWorkspace.Payroll, accounts = managementWorkspace.Accounts, sessions,
            materials = managementWorkspace.Materials, bom = managementWorkspace.Bom, materialRequests = managementWorkspace.MaterialRequests
        };
    }

    public async Task<object> MeAsync(IdentityContext identity, CancellationToken ct)
    {
        if (identity.CustomerId is not null)
        {
            var customer = (await CustomersAsync(identity, ct)).Single();
            return customer;
        }
        if (identity.EmployeeId is not null)
        {
            var employee = (await management.EmployeesAsync(identity, ct)).SingleOrDefault();
            if (employee is not null) return employee;
        }
        return new { id = $"a-{identity.AccountId:000}", username = identity.Username, role = identity.Role };
    }

    public async Task<OperationResult<object>> UpdateMeAsync(IdentityContext identity, JsonElement body, CancellationToken ct)
    {
        if (identity.CustomerId is null && identity.EmployeeId is null)
            return OperationResult<object>.Fail("FORBIDDEN", "Tài khoản này không có hồ sơ cá nhân để cập nhật.", StatusCodes.Status403Forbidden);
        if (identity.CustomerId is not null && CustomerValidation.Validate(body) is { } validation)
            return OperationResult<object>.Fail("VALIDATION_ERROR", validation);
        await using var connection = await connections.OpenAsync(ct);
        if (identity.EmployeeId is not null)
        {
            await using var employee = new SqlCommand("""
                UPDATE dbo.Employees SET Full_Name = COALESCE(@fullName, Full_Name), Phone_Number = COALESCE(@phone, Phone_Number),
                    Email = COALESCE(@email, Email), Qualification = COALESCE(@qualification, Qualification), Date_Of_Birth = COALESCE(@dateOfBirth, Date_Of_Birth)
                WHERE Employee_ID = @id
                """, connection);
            employee.Parameters.AddWithValue("@id", identity.EmployeeId.Value);
            employee.Parameters.AddWithValue("@fullName", ReadString(body, "fullName") ?? (object)DBNull.Value);
            employee.Parameters.AddWithValue("@phone", ReadString(body, "phone") ?? (object)DBNull.Value);
            employee.Parameters.AddWithValue("@email", ReadString(body, "email") ?? (object)DBNull.Value);
            employee.Parameters.AddWithValue("@qualification", ReadString(body, "qualification") ?? (object)DBNull.Value);
            employee.Parameters.AddWithValue("@dateOfBirth", DateOnly.TryParse(ReadString(body, "dateOfBirth"), out var empDob) ? empDob : (object)DBNull.Value);
            await employee.ExecuteNonQueryAsync(ct);
            return OperationResult<object>.Ok(await MeAsync(identity, ct));
        }
        var result = await new ManagementService(connections).UpdateAsync(identity, "customers", Id("c", identity.CustomerId!.Value), body, ct);
        return result.Error is not null ? result : OperationResult<object>.Ok(await MeAsync(identity, ct));
    }

    public Task<IReadOnlyList<ComputerDto>> ComputersAsync(IdentityContext identity, CancellationToken ct) => QueryAsync("""
        SELECT c.Computer_ID, c.Computer_Code, c.Zone_Type, c.Status, c.Hourly_Rate,
            CASE WHEN h.Last_Seen_At >= DATEADD(second, -30, SYSUTCDATETIME()) THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END AS IsOnline,
            s.Customer_ID, s.Session_ID
        FROM dbo.Computers c
        LEFT JOIN dbo.Machine_Heartbeats h ON h.Computer_ID = c.Computer_ID
        OUTER APPLY (SELECT TOP 1 Customer_ID, Session_ID FROM dbo.Usage_Sessions WHERE Computer_ID = c.Computer_ID AND Status = 'Active' ORDER BY Session_ID DESC) s
        ORDER BY c.Computer_Code
        """, reader => new ComputerDto(Id("pc", reader.GetInt32(0)), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetBoolean(5), reader.GetDecimal(4), NullableId("c", reader, 6), NullableId("session", reader, 7)), ct);

    public Task<IReadOnlyList<CategoryDto>> CategoriesAsync(IdentityContext identity, CancellationToken ct) => QueryAsync("SELECT Category_ID, Category_Name FROM dbo.Product_Categories ORDER BY Category_Name", reader => new CategoryDto(Id("cat", reader.GetInt32(0)), reader.GetString(1)), ct);

    public Task<IReadOnlyList<GameDto>> GamesAsync(CancellationToken ct) => QueryAsync("""
        SELECT Game_ID, Code, Name, Category, Executable_Path, Banner_Url, Description, Is_Active
        FROM dbo.Games ORDER BY Name, Game_ID
        """, reader => new GameDto(Id("g", reader.GetInt32(0)), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), StringValue(reader, 6), reader.GetBoolean(7)), ct);

    public async Task<IReadOnlyList<ProductDto>> ProductsAsync(IdentityContext identity, CancellationToken ct)
    {
        var products = await QueryAsync("""
        SELECT Product_ID, Product_Name, Category_ID, Price, Stock_Quantity, Status, Image_Url FROM dbo.Products
        WHERE (@customer = 0 OR Status = 'Active') ORDER BY Product_Name
        """, reader => new ProductDto(Id("p", reader.GetInt32(0)), reader.GetString(1), Id("cat", reader.GetInt32(2)), reader.GetDecimal(3), reader.GetInt32(4), reader.GetString(5) == "Active", reader.IsDBNull(6) ? null : reader.GetString(6)), ct, ("@customer", identity.Role == Roles.Customer ? 1 : 0));
        if (identity.Role != Roles.Customer) return products;

        await using var connection = await connections.OpenAsync(ct);
        var active = await PromotionRepository.ReadAsync(connection, null, true, ct);
        return products.Select(product =>
        {
            var promotion = Promotion.BestForProduct(active, product.Id, product.CategoryId);
            return promotion is null ? product : product with
            {
                OriginalPrice = product.Price,
                Price = product.Price - promotion.Apply(product.Price),
                PromotionName = promotion.Name
            };
        }).ToList();
    }

    public Task<IReadOnlyList<CustomerDto>> CustomersAsync(IdentityContext identity, CancellationToken ct)
    {
        var ownOnly = identity.Role is Roles.Customer or Roles.Staff;
        return QueryAsync("""
            SELECT c.Customer_ID, c.Username, c.Full_Name, c.Phone_Number, c.Email, c.Date_Of_Birth, c.Hobbies, t.Tier_Name, c.Balance, c.Status, c.Citizen_ID
            FROM dbo.Customers c JOIN dbo.Membership_Tier t ON t.Tier_ID = c.Tier_ID
            WHERE (@ownOnly = 0 OR c.Customer_ID = @customerId) ORDER BY c.Full_Name
            """, reader => new CustomerDto(Id("c", reader.GetInt32(0)), reader.GetString(1), reader.GetString(2), StringValue(reader, 3), StringValue(reader, 4), DateValue(reader, 5), StringValue(reader, 6), reader.GetString(7), reader.GetDecimal(8), reader.GetString(9), StringValue(reader, 10)), ct,
            ("@ownOnly", ownOnly ? 1 : 0), ("@customerId", (object?)identity.CustomerId ?? DBNull.Value));
    }

    public async Task<IReadOnlyList<OrderDto>> OrdersAsync(IdentityContext identity, CancellationToken ct)
    {
        await using var connection = await connections.OpenAsync(ct);
        await using var command = new SqlCommand("""
            SELECT Order_ID, Customer_ID, Computer_ID, Total_Amount, Status, Notes, COALESCE(Recorded_At_Utc, Order_Date)
            FROM dbo.Orders WHERE (@customer = 0 OR Customer_ID = @customerId) ORDER BY COALESCE(Recorded_At_Utc, Order_Date) DESC, Order_ID DESC
            """, connection);
        command.Parameters.AddWithValue("@customer", identity.Role == Roles.Customer ? 1 : 0);
        command.Parameters.AddWithValue("@customerId", (object?)identity.CustomerId ?? DBNull.Value);
        var orders = new List<OrderDto>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            orders.Add(new OrderDto(Id("order", reader.GetInt32(0)), Id("c", reader.GetInt32(1)), NullableId("pc", reader, 2), [], reader.GetDecimal(3), reader.GetString(4), StringValue(reader, 5), reader.GetDateTime(6)));
        await reader.CloseAsync();
        for (var index = 0; index < orders.Count; index++)
        {
            await using var details = new SqlCommand("SELECT d.Product_ID, p.Product_Name, d.Quantity, d.Unit_Price FROM dbo.Order_Details d JOIN dbo.Products p ON p.Product_ID = d.Product_ID WHERE d.Order_ID = @id", connection);
            details.Parameters.AddWithValue("@id", ParseId(orders[index].Id));
            await using var detailReader = await details.ExecuteReaderAsync(ct);
            var items = new List<OrderItemDto>();
            while (await detailReader.ReadAsync(ct)) items.Add(new OrderItemDto(Id("p", detailReader.GetInt32(0)), detailReader.GetString(1), detailReader.GetInt32(2), detailReader.GetDecimal(3)));
            orders[index] = orders[index] with { Items = items };
        }
        return orders;
    }

    public Task<IReadOnlyList<TopupDto>> TopupsAsync(IdentityContext identity, CancellationToken ct) => QueryAsync("""
        SELECT TopUp_ID, Customer_ID, Amount, Status, Note, Requested_At, Decided_At, Bonus_Amount, Promotion_Name FROM dbo.TopUp_Requests
        WHERE (@customer = 0 OR Customer_ID = @customerId) ORDER BY Requested_At DESC, TopUp_ID DESC
        """, reader => new TopupDto(Id("topup", reader.GetInt32(0)), Id("c", reader.GetInt32(1)), reader.GetDecimal(2), reader.GetString(3), StringValue(reader, 4), reader.GetDateTime(5), NullableDate(reader, 6), reader.GetDecimal(7), reader.IsDBNull(8) ? null : reader.GetString(8)), ct,
        ("@customer", identity.Role == Roles.Customer ? 1 : 0), ("@customerId", (object?)identity.CustomerId ?? DBNull.Value));

    public Task<IReadOnlyList<SessionDto>> SessionsAsync(IdentityContext identity, CancellationToken ct) => QueryAsync("""
        SELECT Session_ID, Customer_ID, Computer_ID, Start_Time, End_Time, Start_Balance, Amount, Status, Applied_Hourly_Rate
        FROM dbo.Usage_Sessions WHERE (@customer = 0 OR Customer_ID = @customerId) ORDER BY Start_Time DESC, Session_ID DESC
        """, reader => new SessionDto(Id("session", reader.GetInt32(0)), Id("c", reader.GetInt32(1)), Id("pc", reader.GetInt32(2)), reader.GetDateTime(3), NullableDate(reader, 4), DecimalValue(reader, 5), DecimalValue(reader, 6), reader.GetString(7), DecimalValue(reader, 8)), ct,
        ("@customer", identity.Role == Roles.Customer ? 1 : 0), ("@customerId", (object?)identity.CustomerId ?? DBNull.Value));

    public Task<IReadOnlyList<TransactionDto>> TransactionsAsync(IdentityContext identity, CancellationToken ct) => QueryAsync("""
        SELECT Transaction_ID, Customer_ID, Trans_Type, Amount, COALESCE(Order_ID, Session_ID, Transaction_ID), COALESCE(Recorded_At_Utc, Trans_Date)
        FROM dbo.Transactions WHERE (@customer = 0 OR Customer_ID = @customerId) ORDER BY COALESCE(Recorded_At_Utc, Trans_Date) DESC, Transaction_ID DESC
        """, reader => new TransactionDto(Id("tx", reader.GetInt32(0)), Id("c", reader.GetInt32(1)), reader.GetString(2), reader.GetDecimal(3), reader.GetInt32(4).ToString(), reader.GetDateTime(5)), ct,
        ("@customer", identity.Role == Roles.Customer ? 1 : 0), ("@customerId", (object?)identity.CustomerId ?? DBNull.Value));

    // Wallet charges reserve money when ordering; only fulfilled orders are earned sales.
    private const string RecognizedTransactionsSql = """
        SELECT t.Transaction_ID, t.Customer_ID, t.Trans_Type, t.Amount, t.Order_ID, t.Session_ID,
               CASE WHEN t.Trans_Type='FoodOrder' THEN COALESCE(o.Served_At, t.Recorded_At_Utc, o.Order_Date) ELSE COALESCE(t.Recorded_At_Utc, t.Trans_Date) END AS Trans_Date
        FROM dbo.Transactions t LEFT JOIN dbo.Orders o ON o.Order_ID=t.Order_ID
        WHERE t.Trans_Type NOT IN ('FoodOrder','Refund')
           OR (t.Trans_Type='FoodOrder' AND o.Status='Served')
           OR (t.Trans_Type='Refund' AND t.Order_ID IS NULL)
        """;

    public Task<IReadOnlyList<TransactionDto>> RevenueTransactionsAsync(IdentityContext identity, CancellationToken ct) => QueryAsync($"""
        SELECT Transaction_ID, Customer_ID, Trans_Type, Amount, COALESCE(Order_ID, Session_ID, Transaction_ID), Trans_Date
        FROM ({RecognizedTransactionsSql}) recognized
        WHERE (@customer = 0 OR Customer_ID = @customerId) ORDER BY Trans_Date DESC, Transaction_ID DESC
        """, reader => new TransactionDto(Id("tx", reader.GetInt32(0)), Id("c", reader.GetInt32(1)), reader.GetString(2), reader.GetDecimal(3), reader.GetInt32(4).ToString(), reader.GetDateTime(5)), ct,
        ("@customer", identity.Role == Roles.Customer ? 1 : 0), ("@customerId", (object?)identity.CustomerId ?? DBNull.Value));

    public async Task<object> ReportAsync(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        await using var connection = await connections.OpenAsync(ct);
        await using var command = new SqlCommand($"""
            SELECT Trans_Type, COALESCE(SUM(Amount), 0) FROM ({RecognizedTransactionsSql}) recognized
            WHERE (@from IS NULL OR Trans_Date >= DATEADD(hour, -7, CAST(@from AS datetime2))) AND (@to IS NULL OR Trans_Date < DATEADD(hour, -7, DATEADD(day, 1, CAST(@to AS datetime2)))) GROUP BY Trans_Type
            """, connection);
        command.Parameters.AddWithValue("@from", (object?)from ?? DBNull.Value);
        command.Parameters.AddWithValue("@to", (object?)to ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var totals = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync(ct)) totals[reader.GetString(0)] = reader.GetDecimal(1);
        totals.TryGetValue("Rental", out var rental); totals.TryGetValue("FoodOrder", out var food); totals.TryGetValue("Refund", out var refunds); totals.TryGetValue("TopUp", out var topups);
        return new { from = from?.ToString("yyyy-MM-dd"), to = to?.ToString("yyyy-MM-dd"), rentalRevenue = rental, foodRevenue = food, refunds, netRevenue = rental + food - refunds, topups, source = "sql-server" };
    }

    public Task<IReadOnlyList<ComboDto>> CombosAsync(CancellationToken ct) =>
        QueryAsync("""
            SELECT Combo_ID, Combo_Name, Price, Bonus_Balance, Total_Value, Description, Is_Active
            FROM dbo.Combos
            WHERE Is_Active = 1
            ORDER BY Price, Combo_ID
            """, r => new ComboDto(
                Id("combo", r.GetInt32(0)),
                r.GetString(1),
                DecimalValue(r, 2),
                DecimalValue(r, 3),
                DecimalValue(r, 4),
                StringValue(r, 5),
                !r.IsDBNull(6) && r.GetBoolean(6)), ct);

    public async Task<IReadOnlyList<InvoiceDto>> InvoicesAsync(CancellationToken ct)
    {
        var invoices = new List<InvoiceDto>();
        invoices.AddRange(await QueryAsync("""
            SELECT r.Transaction_ID, r.Receipt_Code, r.Customer_ID, c.Full_Name, r.Paid_Amount, r.Bonus_Amount,
                   cb.Combo_Name, e.Full_Name, COALESCE(t.Recorded_At_Utc, r.Trans_Date)
            FROM dbo.TopUp_Receipts r
            JOIN dbo.Transactions t ON t.Transaction_ID=r.Transaction_ID
            JOIN dbo.Customers c ON c.Customer_ID=r.Customer_ID
            LEFT JOIN dbo.Combos cb ON cb.Combo_ID=r.Combo_ID
            LEFT JOIN dbo.Employees e ON e.Employee_ID=r.Processed_By
            ORDER BY r.Trans_Date DESC, r.Transaction_ID DESC
            """, r =>
            {
                var paid = r.GetDecimal(4); var bonus = DecimalValue(r, 5);
                var itemName = StringValue(r, 6);
                var details = new List<InvoiceDetailDto> { new("Tiền nạp" + (itemName.Length > 0 ? $" · {itemName}" : ""), 1, paid, paid) };
                if (bonus > 0) details.Add(new InvoiceDetailDto($"Khuyến mãi ({FormatCurrencyForInvoice(bonus)})", 1, 0, 0));
                return new InvoiceDto(Id("invoice-topup", r.GetInt32(0)), r.GetString(1), "TopUp", Id("c", r.GetInt32(2)), r.GetString(3), null, paid, r.IsDBNull(7) ? null : r.GetString(7), r.GetDateTime(8), "Paid", details) { RecordedSequence = r.GetInt32(0) };
            }, ct));

        var orders = await QueryAsync("""
            SELECT o.Order_ID, o.Customer_ID, c.Full_Name, o.Computer_ID, pc.Computer_Code,
                   o.Total_Amount, e.Full_Name, COALESCE(o.Served_At, ft.Recorded_At_Utc, o.Order_Date), o.Status, ft.Transaction_ID
            FROM dbo.Orders o
            JOIN dbo.Customers c ON c.Customer_ID=o.Customer_ID
            LEFT JOIN dbo.Computers pc ON pc.Computer_ID=o.Computer_ID
            LEFT JOIN dbo.Employees e ON e.Employee_ID=o.Employee_ID
            LEFT JOIN dbo.Transactions ft ON ft.Order_ID=o.Order_ID AND ft.Trans_Type='FoodOrder'
            WHERE o.Status = 'Served'
            ORDER BY COALESCE(o.Served_At, o.Order_Date) DESC, o.Order_ID DESC
            """, r => new InvoiceDto(Id("invoice-order", r.GetInt32(0)), $"HD-FB-{r.GetInt32(0):000000}", "FoodOrder", Id("c", r.GetInt32(1)), r.GetString(2), r.IsDBNull(4) ? null : r.GetString(4), r.GetDecimal(5), r.IsDBNull(6) ? null : r.GetString(6), r.GetDateTime(7), r.GetString(8) == "Cancelled" ? "Refunded" : "Paid", []) { RecordedSequence = r.IsDBNull(9) ? 0 : r.GetInt32(9) }, ct);
        foreach (var order in orders)
        {
            var orderId = ParseId(order.Id);
            var details = await QueryAsync("""
                SELECT p.Product_Name, d.Quantity, d.Unit_Price, d.Line_Total
                FROM dbo.Order_Details d JOIN dbo.Products p ON p.Product_ID=d.Product_ID
                WHERE d.Order_ID=@id ORDER BY d.Order_Detail_ID
                """, r => new InvoiceDetailDto(r.GetString(0), r.GetInt32(1), r.GetDecimal(2), r.GetDecimal(3)), ct, ("@id", orderId));
            invoices.Add(order with { Details = details });
        }

        invoices.AddRange(await QueryAsync("""
            SELECT s.Session_ID, s.Customer_ID, c.Full_Name, pc.Computer_Code, s.Amount,
                   e.Full_Name, s.End_Time, s.Start_Time, rt.Recorded_At_Utc, rt.Transaction_ID
            FROM dbo.Usage_Sessions s
            JOIN dbo.Customers c ON c.Customer_ID=s.Customer_ID
            JOIN dbo.Computers pc ON pc.Computer_ID=s.Computer_ID
            LEFT JOIN dbo.Employees e ON e.Employee_ID=s.Employee_ID
            LEFT JOIN dbo.Transactions rt ON rt.Session_ID=s.Session_ID AND rt.Trans_Type='Rental'
            WHERE s.Status='Completed' AND COALESCE(s.Amount,0)>0
            ORDER BY s.End_Time DESC, s.Session_ID DESC
            """, r =>
            {
                var amount = r.GetDecimal(4);
                var duration = r.IsDBNull(6) ? "" : $" · {Math.Max(0, (r.GetDateTime(6) - r.GetDateTime(7)).TotalHours):0.0} giờ";
                return new InvoiceDto(Id("invoice-session", r.GetInt32(0)), $"HD-GIO-{r.GetInt32(0):000000}", "SessionRental", Id("c", r.GetInt32(1)), r.GetString(2), r.GetString(3), amount, r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(8) ? (r.IsDBNull(6) ? r.GetDateTime(7) : r.GetDateTime(6)) : r.GetDateTime(8), "Paid", [new InvoiceDetailDto("Giờ chơi" + duration, 1, amount, amount)]) { RecordedSequence = r.IsDBNull(9) ? 0 : r.GetInt32(9) };
            }, ct));
        return invoices.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.RecordedSequence).ThenByDescending(x => x.Id, StringComparer.Ordinal).ToList();
    }

    public async Task<InvoiceDto?> InvoiceAsync(string id, CancellationToken ct) =>
        (await InvoicesAsync(ct)).FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase) || string.Equals(x.InvoiceCode, id, StringComparison.OrdinalIgnoreCase));

    private static string FormatCurrencyForInvoice(decimal amount) => amount.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("vi-VN")) + " ₫";

    public async Task<object> AnalyticsReportAsync(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        await using var connection = await connections.OpenAsync(ct);

        await using var dailyCommand = new SqlCommand($"""
            SELECT 
                CAST(DATEADD(hour, 7, Trans_Date) AS DATE) AS DayDate,
                COALESCE(SUM(CASE WHEN Trans_Type = 'Rental' THEN Amount ELSE 0 END), 0) AS Rental,
                COALESCE(SUM(CASE WHEN Trans_Type = 'FoodOrder' THEN Amount ELSE 0 END), 0) AS Food,
                COALESCE(SUM(CASE WHEN Trans_Type = 'Refund' THEN Amount ELSE 0 END), 0) AS Refunds,
                COALESCE(SUM(CASE WHEN Trans_Type = 'TopUp' THEN Amount ELSE 0 END), 0) AS Topup,
                COALESCE(SUM(CASE WHEN Trans_Type = 'Withdraw' THEN Amount ELSE 0 END), 0) AS Withdraws
            FROM ({RecognizedTransactionsSql}) recognized
            WHERE (@from IS NULL OR Trans_Date >= DATEADD(hour, -7, CAST(@from AS datetime2))) AND (@to IS NULL OR Trans_Date < DATEADD(hour, -7, DATEADD(day, 1, CAST(@to AS datetime2))))
            GROUP BY CAST(DATEADD(hour, 7, Trans_Date) AS DATE)
            ORDER BY DayDate ASC
            """, connection);
        dailyCommand.Parameters.AddWithValue("@from", (object?)from ?? DBNull.Value);
        dailyCommand.Parameters.AddWithValue("@to", (object?)to ?? DBNull.Value);
        await using var dailyReader = await dailyCommand.ExecuteReaderAsync(ct);
        var dailyList = new List<object>();
        decimal sumRental = 0, sumFood = 0, sumRefund = 0, sumTopup = 0, sumWithdraw = 0;
        while (await dailyReader.ReadAsync(ct))
        {
            var day = dailyReader.GetDateTime(0).ToString("yyyy-MM-dd");
            var rental = dailyReader.GetDecimal(1);
            var food = dailyReader.GetDecimal(2);
            var refunds = dailyReader.GetDecimal(3);
            var topup = dailyReader.GetDecimal(4);
            var withdraw = dailyReader.GetDecimal(5);
            sumRental += rental; sumFood += food; sumRefund += refunds; sumTopup += topup; sumWithdraw += withdraw;
            dailyList.Add(new
            {
                date = day,
                rentalRevenue = rental,
                foodRevenue = food,
                refunds,
                topup,
                withdraw,
                netRevenue = rental + food - refunds
            });
        }
        await dailyReader.CloseAsync();

        await using var topProdCommand = new SqlCommand("""
            SELECT TOP 5 
                p.Product_ID,
                p.Product_Name,
                SUM(d.Quantity) AS QuantitySold,
                SUM(d.Quantity * d.Unit_Price) AS TotalRevenue
            FROM dbo.Order_Details d
            JOIN dbo.Orders o ON o.Order_ID = d.Order_ID
            JOIN dbo.Products p ON p.Product_ID = d.Product_ID
            WHERE o.Status = 'Served'
              AND (@from IS NULL OR COALESCE(o.Served_At, o.Order_Date) >= DATEADD(hour, -7, CAST(@from AS datetime2)))
              AND (@to IS NULL OR COALESCE(o.Served_At, o.Order_Date) < DATEADD(hour, -7, DATEADD(day, 1, CAST(@to AS datetime2))))
            GROUP BY p.Product_ID, p.Product_Name
            ORDER BY QuantitySold DESC, TotalRevenue DESC
            """, connection);
        topProdCommand.Parameters.AddWithValue("@from", (object?)from ?? DBNull.Value);
        topProdCommand.Parameters.AddWithValue("@to", (object?)to ?? DBNull.Value);
        await using var topReader = await topProdCommand.ExecuteReaderAsync(ct);
        var topProducts = new List<object>();
        while (await topReader.ReadAsync(ct))
        {
            topProducts.Add(new
            {
                productId = Id("p", topReader.GetInt32(0)),
                name = topReader.GetString(1),
                quantitySold = topReader.GetInt32(2),
                totalRevenue = topReader.GetDecimal(3)
            });
        }
        await topReader.CloseAsync();

        await using var compCountCommand = new SqlCommand("SELECT COUNT(*) FROM dbo.Computers WHERE Status <> 'Maintenance'", connection);
        var computerCount = Math.Max(1, Convert.ToInt32(await compCountCommand.ExecuteScalarAsync(ct)));
        var effectiveFrom = from ?? DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30));
        var effectiveTo = to ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var totalDays = Math.Max(1, (effectiveTo.ToDateTime(TimeOnly.MinValue) - effectiveFrom.ToDateTime(TimeOnly.MinValue)).Days + 1);

        await using var sessionHoursCommand = new SqlCommand("""
            SELECT COALESCE(SUM(DATEDIFF(second, Start_Time, COALESCE(End_Time, SYSUTCDATETIME()))), 0)
            FROM dbo.Usage_Sessions
            WHERE (@from IS NULL OR Start_Time >= @from)
              AND (@to IS NULL OR Start_Time < DATEADD(day, 1, @to))
            """, connection);
        sessionHoursCommand.Parameters.AddWithValue("@from", (object?)from ?? DBNull.Value);
        sessionHoursCommand.Parameters.AddWithValue("@to", (object?)to ?? DBNull.Value);
        var totalSessionSeconds = Convert.ToDouble(await sessionHoursCommand.ExecuteScalarAsync(ct));
        var totalCapacitySeconds = (double)computerCount * totalDays * 86400.0;
        var occupancyRate = Math.Round(Math.Clamp((totalSessionSeconds / totalCapacitySeconds) * 100.0, 0.0, 100.0), 1);

        await using var payrollCommand = new SqlCommand("""
            SELECT COALESCE(SUM(Net_Salary), 0)
            FROM dbo.Payroll
            WHERE Workflow_Status IN ('Approved', 'Paid')
              AND (@from IS NULL OR DATEFROMPARTS(Pay_Year, Pay_Month, 1) >= DATEFROMPARTS(YEAR(@from), MONTH(@from), 1))
              AND (@to IS NULL OR DATEFROMPARTS(Pay_Year, Pay_Month, 1) <= DATEFROMPARTS(YEAR(@to), MONTH(@to), 1))
            """, connection);
        payrollCommand.Parameters.AddWithValue("@from", (object?)from ?? DBNull.Value);
        payrollCommand.Parameters.AddWithValue("@to", (object?)to ?? DBNull.Value);
        var payrollExpense = Convert.ToDecimal(await payrollCommand.ExecuteScalarAsync(ct));

        var totalNetRevenue = sumRental + sumFood - sumRefund;

        return new
        {
            from = from?.ToString("yyyy-MM-dd"),
            to = to?.ToString("yyyy-MM-dd"),
            daily = dailyList,
            topProducts,
            occupancyRate,
            payrollExpense,
            totalRentalRevenue = sumRental,
            totalFoodRevenue = sumFood,
            totalRefunds = sumRefund,
            totalTopup = sumTopup,
            totalWithdraw = sumWithdraw,
            totalNetRevenue,
            estimatedProfit = totalNetRevenue - payrollExpense,
            activeComputers = computerCount
        };
    }

    private async Task<IReadOnlyList<T>> QueryAsync<T>(string sql, Func<SqlDataReader, T> map, CancellationToken ct, params (string Name, object Value)[] parameters)
    {
        await using var connection = await connections.OpenAsync(ct);
        await using var command = new SqlCommand(sql, connection);
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<T>();
        while (await reader.ReadAsync(ct)) rows.Add(map(reader));
        return rows;
    }

    public static int ParseId(string id) => int.Parse(id[(id.LastIndexOf('-') + 1)..]);
    public static string Id(string prefix, int value) => $"{prefix}-{value:000}";
    private static string? NullableId(string prefix, SqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : Id(prefix, reader.GetInt32(ordinal));
    private static string StringValue(SqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? "" : reader.GetString(ordinal);
    private static string DateValue(SqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? "" : reader.GetDateTime(ordinal).ToString("yyyy-MM-dd");
    private static DateTime? NullableDate(SqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetDateTime(ordinal);
    private static decimal DecimalValue(SqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? 0m : reader.GetDecimal(ordinal);
    private static string? ReadString(JsonElement element, string property) => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

public sealed record ComputerDto(string Id, string Name, string Zone, string Status, bool Online, decimal HourlyRate, string? CustomerId, string? SessionId);
public sealed record CustomerDto(string Id, string Username, string FullName, string Phone, string Email, string DateOfBirth, string Hobbies, string Tier, decimal Balance, string Status, string? CitizenId);
public sealed record CategoryDto(string Id, string Name);
public sealed record ProductDto(string Id, string Name, string CategoryId, decimal Price, int Stock, bool Active, string? ImageUrl,
    decimal? OriginalPrice = null, string? PromotionName = null);
public sealed record OrderItemDto(string ProductId, string Name, int Quantity, decimal UnitPrice);
public sealed record OrderDto(string Id, string CustomerId, string? ComputerId, IReadOnlyList<OrderItemDto> Items, decimal Total, string Status, string Note, DateTime CreatedAt)
{
    public DateTime CreatedAt { get; init; } = DateTime.SpecifyKind(CreatedAt, DateTimeKind.Utc);
}
public sealed record TopupDto(string Id, string CustomerId, decimal Amount, string Status, string Note, DateTime CreatedAt,
    DateTime? DecidedAt = null, decimal BonusAmount = 0, string? PromotionName = null)
{
    public DateTime CreatedAt { get; init; } = DateTime.SpecifyKind(CreatedAt, DateTimeKind.Utc);
    public DateTime? DecidedAt { get; init; } = DecidedAt is { } value ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : null;
}
public sealed record ComboDto(string Id, string Name, decimal Price, decimal BonusBalance, decimal TotalValue, string Description, bool IsActive);
public sealed record SessionDto(string Id, string CustomerId, string ComputerId, DateTime StartTime, DateTime? EndTime, decimal StartBalance, decimal Amount, string Status, decimal AppliedHourlyRate)
{
    // SQL datetime has no Kind; these columns are written using SYSUTCDATETIME.
    // Mark UTC without shifting the stored clock value so JSON includes the Z suffix.
    public DateTime StartTime { get; init; } = DateTime.SpecifyKind(StartTime, DateTimeKind.Utc);
    public DateTime? EndTime { get; init; } = EndTime is { } end ? DateTime.SpecifyKind(end, DateTimeKind.Utc) : null;
}
public sealed record TransactionDto(string Id, string CustomerId, string Type, decimal Amount, string ReferenceId, DateTime CreatedAt)
{
    public DateTime CreatedAt { get; init; } = DateTime.SpecifyKind(CreatedAt, DateTimeKind.Utc);
}
