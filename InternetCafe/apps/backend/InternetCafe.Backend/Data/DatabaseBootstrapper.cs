using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;

namespace InternetCafe.Backend.Data;

public sealed class DatabaseBootstrapper(SqlConnectionFactory connections)
{
    public async Task ApplyAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await EnsureGroupSchemaAsync(connection, cancellationToken);
        // SQL Server compiles a whole command before executing ALTER TABLE in it.
        // Add columns in a separate batch before MigrationSql references them.
        await using (var columns = new SqlCommand("""
            IF COL_LENGTH('dbo.Transactions', 'Recorded_At_Utc') IS NULL
                ALTER TABLE dbo.Transactions ADD Recorded_At_Utc DATETIME2 NULL
                    CONSTRAINT DF_Transactions_Recorded_At_Utc DEFAULT SYSUTCDATETIME();
            IF COL_LENGTH('dbo.Transactions', 'Topup_Bonus') IS NULL
                ALTER TABLE dbo.Transactions ADD Topup_Bonus DECIMAL(12,2) NULL;
            IF COL_LENGTH('dbo.Orders', 'Recorded_At_Utc') IS NULL
                ALTER TABLE dbo.Orders ADD Recorded_At_Utc DATETIME2 NULL
                    CONSTRAINT DF_Orders_Recorded_At_Utc DEFAULT SYSUTCDATETIME();
            IF COL_LENGTH('dbo.Orders', 'Served_At') IS NULL
                ALTER TABLE dbo.Orders ADD Served_At DATETIME2 NULL;
            IF COL_LENGTH('dbo.Products', 'Image_Url') IS NULL
                ALTER TABLE dbo.Products ADD Image_Url NVARCHAR(500) NULL;
            IF COL_LENGTH('dbo.Payroll', 'Workflow_Status') IS NULL
                ALTER TABLE dbo.Payroll ADD Workflow_Status VARCHAR(20) NOT NULL
                    CONSTRAINT DF_Payroll_Workflow_Status DEFAULT 'Draft';
            IF COL_LENGTH('dbo.Inventory_Transactions', 'Supplier_ID') IS NULL
                ALTER TABLE dbo.Inventory_Transactions ADD Supplier_ID INT NULL;
            """, connection))
            await columns.ExecuteNonQueryAsync(cancellationToken);
        // Imported seed SQL used GETDATE(), while API writes use UTC. Only repair
        // legacy stamps that are demonstrably ahead of UTC but within the local offset.
        // Preserve the original Trans_Date and receipt code; backfill once, not on reads.
        await using (var recordedDates = new SqlCommand("""
            DECLARE @utcNow DATETIME2 = SYSUTCDATETIME();
            DECLARE @localNow DATETIME2 = SYSDATETIME();
            DECLARE @offsetMinutes INT = DATEDIFF(minute, @utcNow, @localNow);
            UPDATE dbo.Transactions SET Recorded_At_Utc =
                CASE WHEN @offsetMinutes > 0 AND Trans_Date > @utcNow AND Trans_Date <= @localNow
                     THEN DATEADD(minute, -@offsetMinutes, Trans_Date)
                     ELSE Trans_Date END
            WHERE Recorded_At_Utc IS NULL;
            -- Existing order charges already carry the UTC timestamp repaired above.
            -- Keep Order_Date untouched, including imported seed/history timestamps.
            UPDATE o SET Recorded_At_Utc = COALESCE(
                (SELECT TOP(1) t.Recorded_At_Utc FROM dbo.Transactions t
                 WHERE t.Order_ID=o.Order_ID AND t.Trans_Type='FoodOrder' ORDER BY t.Transaction_ID),
                CASE WHEN @offsetMinutes > 0 AND o.Order_Date > @utcNow AND o.Order_Date <= @localNow
                     THEN DATEADD(minute, -@offsetMinutes, o.Order_Date)
                     ELSE o.Order_Date END)
            FROM dbo.Orders o WHERE o.Recorded_At_Utc IS NULL;

            """, connection))
            await recordedDates.ExecuteNonQueryAsync(cancellationToken);
        await using (var command = new SqlCommand(MigrationSql, connection))
            await command.ExecuteNonQueryAsync(cancellationToken);
        foreach (var statement in MaterialReceiptSql.Statements)
        {
            await using var receiptSchema = new SqlCommand(statement, connection);
            await receiptSchema.ExecuteNonQueryAsync(cancellationToken);
        }

        // The group schema deliberately owns its business data.  This seed only fills an
        // empty table, so starting the API never overwrites a classmate's existing data.
        await using (var command = new SqlCommand(SeedSql, connection))
            await command.ExecuteNonQueryAsync(cancellationToken);

        var hasher = new PasswordHasher<object>();
        foreach (var account in DemoAccounts)
        {
            await using var command = new SqlCommand("""
                IF NOT EXISTS (SELECT 1 FROM dbo.App_Accounts WHERE Username = @username)
                BEGIN
                    INSERT INTO dbo.App_Accounts (Username, Password_Hash, Role, Customer_ID, Employee_ID, Full_Name, Status)
                    VALUES (
                        @username,
                        @passwordHash,
                        @role,
                        (SELECT TOP 1 Customer_ID FROM dbo.Customers WHERE Username = @customerUsername),
                        (SELECT TOP 1 Employee_ID FROM dbo.Employees WHERE Username = @employeeUsername),
                        @fullName,
                        'Active'
                    );
                END
                """, connection);
            command.Parameters.AddWithValue("@username", account.Username);
            command.Parameters.AddWithValue("@passwordHash", hasher.HashPassword(new object(), "Demo@123"));
            command.Parameters.AddWithValue("@role", account.Role);
            command.Parameters.AddWithValue("@customerUsername", (object?)account.CustomerUsername ?? DBNull.Value);
            command.Parameters.AddWithValue("@employeeUsername", (object?)account.EmployeeUsername ?? DBNull.Value);
            command.Parameters.AddWithValue("@fullName", account.FullName);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        // HR: cấp tài khoản Staff (Demo@123) cho mọi nhân viên chưa có tài khoản.
        // Không thể hash mật khẩu trong T-SQL nên backfill bằng C# tại đây.
        var staffWithoutAccount = new List<(int EmployeeId, string Username, string FullName)>();
        await using (var command = new SqlCommand("""
            SELECT e.Employee_ID, e.Username, e.Full_Name FROM dbo.Employees e
            WHERE NOT EXISTS (SELECT 1 FROM dbo.App_Accounts a WHERE a.Employee_ID = e.Employee_ID)
            """, connection))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
                staffWithoutAccount.Add((reader.GetInt32(0), reader.GetString(1), reader.GetString(2)));
        }
        foreach (var staff in staffWithoutAccount)
        {
            await using var taken = new SqlCommand(
                "SELECT COUNT(*) FROM dbo.App_Accounts WHERE Username = @username UNION ALL SELECT COUNT(*) FROM dbo.Customers WHERE Username = @username",
                connection);
            taken.Parameters.AddWithValue("@username", staff.Username);
            var used = Convert.ToInt32(await taken.ExecuteScalarAsync(cancellationToken)) > 0;
            if (used) continue;
            await using var command = new SqlCommand("""
                INSERT INTO dbo.App_Accounts (Username, Password_Hash, Role, Employee_ID, Full_Name, Status)
                VALUES (@username, @passwordHash, 'Staff', @employeeId, @fullName, 'Active')
                """, connection);
            command.Parameters.AddWithValue("@username", staff.Username);
            command.Parameters.AddWithValue("@passwordHash", hasher.HashPassword(new object(), "Demo@123"));
            command.Parameters.AddWithValue("@employeeId", staff.EmployeeId);
            command.Parameters.AddWithValue("@fullName", staff.FullName);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        // Phòng máy: cấp tài khoản Customer (Demo@123) cho mọi khách hàng chưa có tài khoản.
        // Chỉ check trùng ở App_Accounts vì username nào cũng đã tồn tại trong Customers.
        var customersWithoutAccount = new List<(int CustomerId, string Username, string FullName)>();
        await using (var command = new SqlCommand("""
            SELECT c.Customer_ID, c.Username, c.Full_Name FROM dbo.Customers c
            WHERE NOT EXISTS (SELECT 1 FROM dbo.App_Accounts a WHERE a.Username = c.Username)
            """, connection))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
                customersWithoutAccount.Add((reader.GetInt32(0), reader.GetString(1), reader.GetString(2)));
        }
        foreach (var customer in customersWithoutAccount)
        {
            await using var taken = new SqlCommand(
                "SELECT COUNT(*) FROM dbo.App_Accounts WHERE Username = @username",
                connection);
            taken.Parameters.AddWithValue("@username", customer.Username);
            if (Convert.ToInt32(await taken.ExecuteScalarAsync(cancellationToken)) > 0) continue;
            await using var command = new SqlCommand("""
                INSERT INTO dbo.App_Accounts (Username, Password_Hash, Role, Customer_ID, Full_Name, Status)
                VALUES (@username, @passwordHash, 'Customer', @customerId, @fullName, 'Active')
                """, connection);
            command.Parameters.AddWithValue("@username", customer.Username);
            command.Parameters.AddWithValue("@passwordHash", hasher.HashPassword(new object(), "Demo@123"));
            command.Parameters.AddWithValue("@customerId", customer.CustomerId);
            command.Parameters.AddWithValue("@fullName", customer.FullName);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task EnsureGroupSchemaAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("""
            SELECT t.name
            FROM sys.tables t
            INNER JOIN sys.schemas s ON s.schema_id = t.schema_id
            WHERE s.name = 'dbo'
              AND t.name IN (
                  'Departments', 'Positions', 'Employees', 'Computers', 'Membership_Tier',
                  'Product_Categories', 'Work_Shifts', 'Customers', 'Combos', 'Surveys',
                  'Survey_Questions', 'Usage_Sessions', 'Orders', 'Products',
                  'Transactions', 'Order_Details'
              )
            """, connection);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) found.Add(reader.GetString(0));

        var missing = RequiredGroupTables.Where(table => !found.Contains(table)).ToArray();
        if (missing.Length > 0)
            throw new InvalidOperationException(
                $"InternetCafe group schema is incomplete. Missing: {string.Join(", ", missing)}. " +
                "Create the schema from Database/InternetCafe Final.sql in a new database before starting the API. " +
                "Do not rerun that reset script against a database that already contains data.");
    }

    private static readonly string[] RequiredGroupTables =
    [
        "Departments", "Positions", "Employees", "Computers", "Membership_Tier",
        "Product_Categories", "Work_Shifts", "Customers", "Combos", "Surveys",
        "Survey_Questions", "Usage_Sessions", "Orders", "Products", "Transactions", "Order_Details"
    ];

    private static readonly (string Username, string Role, string? CustomerUsername, string? EmployeeUsername, string FullName)[] DemoAccounts =
    [
        ("admin", Roles.Admin, null, null, "Quản trị hệ thống"),
        ("owner", Roles.Owner, null, "emp01", "Chủ quán"),
        ("manager", Roles.Manager, null, "emp01", "Quản lý quán"),
        ("cashier", Roles.Cashier, null, "emp02", "Thu ngân"),
        ("staff", Roles.Staff, null, "emp03", "Nhân viên"),
        ("gamer", Roles.Customer, "user01", null, "Nguyễn Văn An")
    ];

    private const string MigrationSql = """
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;

        -- An order has one wallet debit and at most one refund, not just one transaction.
        IF EXISTS (
            SELECT 1 FROM sys.indexes i
            WHERE i.object_id=OBJECT_ID('dbo.Transactions') AND i.name='UQ_Transactions_Order'
            AND NOT EXISTS (SELECT 1 FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=2)
        ) DROP INDEX UQ_Transactions_Order ON dbo.Transactions;
        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.Transactions') AND name='UQ_Transactions_Order')
            CREATE UNIQUE INDEX UQ_Transactions_Order ON dbo.Transactions(Order_ID, Trans_Type) WHERE Order_ID IS NOT NULL;


        IF COL_LENGTH('dbo.Customers', 'Email') IS NULL ALTER TABLE dbo.Customers ADD Email VARCHAR(100) NULL;
        IF COL_LENGTH('dbo.Products', 'Image_Url') IS NULL ALTER TABLE dbo.Products ADD Image_Url NVARCHAR(500) NULL;
        IF COL_LENGTH('dbo.Orders', 'Notes') IS NULL ALTER TABLE dbo.Orders ADD Notes NVARCHAR(500) NULL;
        IF COL_LENGTH('dbo.Employees', 'Qualification') IS NULL ALTER TABLE dbo.Employees ADD Qualification NVARCHAR(255) NULL;
        IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.Employees') AND name = 'Gender' AND TYPE_NAME(user_type_id) <> 'nvarchar')
            EXEC(N'ALTER TABLE dbo.Employees ALTER COLUMN Gender NVARCHAR(10) NULL;');
        UPDATE dbo.Employees SET Gender = N'Nữ' WHERE Username = 'emp02' AND Gender IN (N'?', N'N?');

        IF OBJECT_ID('dbo.App_Accounts', 'U') IS NULL
        CREATE TABLE dbo.App_Accounts (
            Account_ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_App_Accounts PRIMARY KEY,
            Username NVARCHAR(50) NOT NULL CONSTRAINT UQ_App_Accounts_Username UNIQUE,
            Password_Hash NVARCHAR(500) NOT NULL,
            Role VARCHAR(20) NOT NULL,
            Customer_ID INT NULL,
            Employee_ID INT NULL,
            Full_Name NVARCHAR(100) NOT NULL,
            Status VARCHAR(20) NOT NULL CONSTRAINT DF_App_Accounts_Status DEFAULT 'Active',
            Created_At DATETIME2 NOT NULL CONSTRAINT DF_App_Accounts_Created_At DEFAULT SYSUTCDATETIME(),
            Updated_At DATETIME2 NOT NULL CONSTRAINT DF_App_Accounts_Updated_At DEFAULT SYSUTCDATETIME(),
            CONSTRAINT CHK_App_Accounts_Role CHECK (Role IN ('Admin','Owner','Manager','Cashier','Staff','Customer')),
            CONSTRAINT CHK_App_Accounts_Status CHECK (Status IN ('Active','Banned','Inactive')),
            CONSTRAINT FK_App_Accounts_Customer FOREIGN KEY (Customer_ID) REFERENCES dbo.Customers(Customer_ID),
            CONSTRAINT FK_App_Accounts_Employee FOREIGN KEY (Employee_ID) REFERENCES dbo.Employees(Employee_ID)
        );

        IF OBJECT_ID('dbo.App_Tokens', 'U') IS NULL
        CREATE TABLE dbo.App_Tokens (
            Token_ID BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_App_Tokens PRIMARY KEY,
            Account_ID INT NOT NULL,
            Token_Hash CHAR(64) NOT NULL CONSTRAINT UQ_App_Tokens_Hash UNIQUE,
            Expires_At DATETIME2 NOT NULL,
            Revoked_At DATETIME2 NULL,
            Created_At DATETIME2 NOT NULL CONSTRAINT DF_App_Tokens_Created_At DEFAULT SYSUTCDATETIME(),
            CONSTRAINT FK_App_Tokens_Account FOREIGN KEY (Account_ID) REFERENCES dbo.App_Accounts(Account_ID)
        );
        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_App_Tokens_Active')
            CREATE INDEX IX_App_Tokens_Active ON dbo.App_Tokens(Token_Hash, Expires_At) INCLUDE (Account_ID, Revoked_At);

        IF OBJECT_ID('dbo.TopUp_Requests', 'U') IS NULL
        CREATE TABLE dbo.TopUp_Requests (
            TopUp_ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TopUp_Requests PRIMARY KEY,
            Customer_ID INT NOT NULL,
            Amount DECIMAL(12,2) NOT NULL,
            Note NVARCHAR(500) NULL,
            Status VARCHAR(20) NOT NULL CONSTRAINT DF_TopUp_Requests_Status DEFAULT 'Pending',
            Requested_At DATETIME2 NOT NULL CONSTRAINT DF_TopUp_Requests_Requested_At DEFAULT SYSUTCDATETIME(),
            Decided_At DATETIME2 NULL,
            Decided_By INT NULL,
            Transaction_ID INT NULL,
            Idempotency_Key NVARCHAR(100) NULL,
            CONSTRAINT CHK_TopUp_Requests_Amount CHECK (Amount >= 1000 AND Amount <= 10000000),
            CONSTRAINT CHK_TopUp_Requests_Status CHECK (Status IN ('Pending','Approved','Rejected')),
            CONSTRAINT FK_TopUp_Requests_Customer FOREIGN KEY (Customer_ID) REFERENCES dbo.Customers(Customer_ID),
            CONSTRAINT FK_TopUp_Requests_Decided_By FOREIGN KEY (Decided_By) REFERENCES dbo.Employees(Employee_ID),
            CONSTRAINT FK_TopUp_Requests_Transaction FOREIGN KEY (Transaction_ID) REFERENCES dbo.Transactions(Transaction_ID)
        );
        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UQ_TopUp_Requests_Customer_Key')
            CREATE UNIQUE INDEX UQ_TopUp_Requests_Customer_Key ON dbo.TopUp_Requests(Customer_ID, Idempotency_Key) WHERE Idempotency_Key IS NOT NULL;
        IF COL_LENGTH('dbo.TopUp_Requests', 'Bonus_Amount') IS NULL
            ALTER TABLE dbo.TopUp_Requests ADD Bonus_Amount DECIMAL(12,2) NOT NULL
                CONSTRAINT DF_TopUp_Requests_Bonus DEFAULT 0, Combo_ID INT NULL, Promotion_Name NVARCHAR(150) NULL;

        IF OBJECT_ID('dbo.Promotions', 'U') IS NULL
            CREATE TABLE dbo.Promotions (
                Promotion_ID INT IDENTITY PRIMARY KEY,
                Name NVARCHAR(150) NOT NULL,
                Scope VARCHAR(12) NOT NULL CONSTRAINT CK_Promotions_Scope CHECK (Scope IN ('Topup', 'Category', 'Product', 'Food')),
                Rate_Percent INT NOT NULL CHECK (Rate_Percent BETWEEN 1 AND 100),
                Target_Ids NVARCHAR(MAX) NOT NULL,
                Created_At DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
                Stopped_At DATETIME2 NULL
            );
        ELSE IF OBJECT_ID('dbo.CK_Promotions_Scope', 'C') IS NULL
        BEGIN
            DECLARE @oldScopeConstraint SYSNAME;
            SELECT @oldScopeConstraint = name FROM sys.check_constraints
            WHERE parent_object_id = OBJECT_ID('dbo.Promotions')
              AND COL_NAME(parent_object_id, parent_column_id) = 'Scope';
            DECLARE @replaceScopeCheck NVARCHAR(MAX) =
                COALESCE(N'ALTER TABLE dbo.Promotions DROP CONSTRAINT ' + QUOTENAME(@oldScopeConstraint) + N'; ', N'') +
                N'ALTER TABLE dbo.Promotions WITH CHECK ADD CONSTRAINT CK_Promotions_Scope CHECK (Scope IN (''Topup'', ''Category'', ''Product'', ''Food''));';
            EXEC sys.sp_executesql @replaceScopeCheck;
        END;

        IF COL_LENGTH('dbo.Promotions', 'Promotion_Code') IS NULL
            ALTER TABLE dbo.Promotions ADD Promotion_Code AS
                CONVERT(VARCHAR(13), 'KM-' + CASE
                    WHEN Promotion_ID < 1000000
                        THEN RIGHT('000000' + CONVERT(VARCHAR(10), Promotion_ID), 6)
                    ELSE CONVERT(VARCHAR(10), Promotion_ID)
                END) PERSISTED;

        IF OBJECT_ID('dbo.Machine_Heartbeats', 'U') IS NULL
        CREATE TABLE dbo.Machine_Heartbeats (
            Computer_ID INT NOT NULL CONSTRAINT PK_Machine_Heartbeats PRIMARY KEY,
            Last_Seen_At DATETIME2 NOT NULL,
            Last_Account_ID INT NULL,
            CONSTRAINT FK_Machine_Heartbeats_Computer FOREIGN KEY (Computer_ID) REFERENCES dbo.Computers(Computer_ID),
            CONSTRAINT FK_Machine_Heartbeats_Account FOREIGN KEY (Last_Account_ID) REFERENCES dbo.App_Accounts(Account_ID)
        );

        IF OBJECT_ID('dbo.Idempotency_Records', 'U') IS NULL
        CREATE TABLE dbo.Idempotency_Records (
            Idempotency_ID BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Idempotency_Records PRIMARY KEY,
            Account_ID INT NOT NULL,
            Route NVARCHAR(120) NOT NULL,
            Idempotency_Key NVARCHAR(100) NOT NULL,
            Response_Json NVARCHAR(MAX) NOT NULL,
            Created_At DATETIME2 NOT NULL CONSTRAINT DF_Idempotency_Records_Created_At DEFAULT SYSUTCDATETIME(),
            CONSTRAINT UQ_Idempotency_Records UNIQUE (Account_ID, Route, Idempotency_Key),
            CONSTRAINT FK_Idempotency_Records_Account FOREIGN KEY (Account_ID) REFERENCES dbo.App_Accounts(Account_ID)
        );

        IF OBJECT_ID('dbo.Outbox_Events', 'U') IS NULL
        CREATE TABLE dbo.Outbox_Events (
            Event_ID UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_Outbox_Events PRIMARY KEY,
            Event_Type NVARCHAR(80) NOT NULL,
            Entity_ID NVARCHAR(80) NOT NULL,
            Payload NVARCHAR(MAX) NOT NULL,
            Occurred_At DATETIME2 NOT NULL CONSTRAINT DF_Outbox_Events_Occurred_At DEFAULT SYSUTCDATETIME(),
            Published_At DATETIME2 NULL
        );

        IF OBJECT_ID('dbo.Suppliers', 'U') IS NULL
        CREATE TABLE dbo.Suppliers (
            Supplier_ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Suppliers PRIMARY KEY,
            Name NVARCHAR(150) NOT NULL,
            Phone VARCHAR(20) NULL,
            Email VARCHAR(100) NULL,
            Address NVARCHAR(255) NULL,
            Status VARCHAR(20) NOT NULL CONSTRAINT DF_Suppliers_Status DEFAULT 'Active',
            Created_At DATETIME2 NOT NULL CONSTRAINT DF_Suppliers_Created_At DEFAULT SYSUTCDATETIME(),
            Updated_At DATETIME2 NOT NULL CONSTRAINT DF_Suppliers_Updated_At DEFAULT SYSUTCDATETIME(),
            CONSTRAINT CHK_Suppliers_Status CHECK (Status IN ('Active', 'Inactive'))
        );

        -- These additions translate the group schema into the API contract without
        -- changing or deleting the tables maintained by the original SQL script.
        -- Each schema addition runs through dynamic SQL. SQL Server compiles an
        -- entire batch before executing it, so a later constraint in the same
        -- batch cannot reliably refer to a column added immediately above.
        IF COL_LENGTH('dbo.Inventory_Transactions', 'Supplier_ID') IS NULL
            EXEC(N'ALTER TABLE dbo.Inventory_Transactions ADD Supplier_ID INT NULL;');
        IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_Inventory_Transactions_Supplier')
            EXEC(N'ALTER TABLE dbo.Inventory_Transactions ADD CONSTRAINT FK_Inventory_Transactions_Supplier
                   FOREIGN KEY (Supplier_ID) REFERENCES dbo.Suppliers(Supplier_ID);');

        IF COL_LENGTH('dbo.Surveys', 'Lifecycle_Status') IS NULL
            EXEC(N'ALTER TABLE dbo.Surveys ADD Lifecycle_Status VARCHAR(20) NOT NULL
                   CONSTRAINT DF_Surveys_Lifecycle_Status DEFAULT ''Draft'';');
        IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CHK_Surveys_Lifecycle_Status')
            EXEC(N'ALTER TABLE dbo.Surveys ADD CONSTRAINT CHK_Surveys_Lifecycle_Status
                   CHECK (Lifecycle_Status IN (''Draft'', ''Published'', ''Closed''));');
        -- Existing group surveys predate Lifecycle_Status. Preserve their active
        -- state and make legacy published surveys visible to active customers.
        EXEC(N'UPDATE dbo.Surveys
               SET Lifecycle_Status = ''Published''
               WHERE Lifecycle_Status = ''Draft'' AND ISNULL(Is_Active, 0) = 1;');
        IF OBJECT_ID('dbo.Survey_Targets', 'U') IS NULL
        CREATE TABLE dbo.Survey_Targets (
            Survey_ID INT NOT NULL,
            Customer_ID INT NOT NULL,
            Created_At DATETIME2 NOT NULL CONSTRAINT DF_Survey_Targets_Created_At DEFAULT SYSUTCDATETIME(),
            CONSTRAINT PK_Survey_Targets PRIMARY KEY (Survey_ID, Customer_ID),
            CONSTRAINT FK_Survey_Targets_Survey FOREIGN KEY (Survey_ID) REFERENCES dbo.Surveys(Survey_ID),
            CONSTRAINT FK_Survey_Targets_Customer FOREIGN KEY (Customer_ID) REFERENCES dbo.Customers(Customer_ID)
        );
        EXEC(N'INSERT INTO dbo.Survey_Targets (Survey_ID, Customer_ID)
               SELECT s.Survey_ID, c.Customer_ID
               FROM dbo.Surveys s
               CROSS JOIN dbo.Customers c
               WHERE s.Lifecycle_Status = ''Published'' AND c.Status = ''Active''
                 AND NOT EXISTS (SELECT 1 FROM dbo.Survey_Targets st WHERE st.Survey_ID = s.Survey_ID);');

        IF COL_LENGTH('dbo.Payroll', 'Workflow_Status') IS NULL
            EXEC(N'ALTER TABLE dbo.Payroll ADD Workflow_Status VARCHAR(20) NOT NULL
                   CONSTRAINT DF_Payroll_Workflow_Status DEFAULT ''Draft'';');
        IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CHK_Payroll_Workflow_Status')
            EXEC(N'ALTER TABLE dbo.Payroll ADD CONSTRAINT CHK_Payroll_Workflow_Status
                   CHECK (Workflow_Status IN (''Draft'', ''Approved'', ''Paid''));');
        EXEC(N'UPDATE dbo.Payroll
               SET Workflow_Status = ''Paid''
               WHERE Workflow_Status = ''Draft'' AND Status = ''Paid'';');

        IF COL_LENGTH('dbo.Idempotency_Records', 'Request_Hash') IS NULL
            ALTER TABLE dbo.Idempotency_Records ADD Request_Hash CHAR(64) NULL;

        IF NOT EXISTS (SELECT 1 FROM dbo.Membership_Tier WHERE Tier_Name = 'Member')
            INSERT INTO dbo.Membership_Tier (Tier_Name, Discount_Rate) VALUES (N'Member', 0);
        IF NOT EXISTS (SELECT 1 FROM dbo.Membership_Tier WHERE Tier_Name = 'VIP')
            INSERT INTO dbo.Membership_Tier (Tier_Name, Discount_Rate) VALUES (N'VIP', 0);
        IF NOT EXISTS (SELECT 1 FROM dbo.Membership_Tier WHERE Tier_Name = 'Silver')
            INSERT INTO dbo.Membership_Tier (Tier_Name, Discount_Rate) VALUES (N'Silver', 5);
        IF NOT EXISTS (SELECT 1 FROM dbo.Membership_Tier WHERE Tier_Name = 'Gold')
            INSERT INTO dbo.Membership_Tier (Tier_Name, Discount_Rate) VALUES (N'Gold', 10);
        IF NOT EXISTS (SELECT 1 FROM dbo.Membership_Tier WHERE Tier_Name = 'Diamond')
            INSERT INTO dbo.Membership_Tier (Tier_Name, Discount_Rate) VALUES (N'Diamond', 15);

        IF COL_LENGTH('dbo.Customers', 'Citizen_ID') IS NULL
            ALTER TABLE dbo.Customers ADD Citizen_ID VARCHAR(20) NULL;

        -- Phòng máy: sửa font tiếng Việt cho khách hàng mẫu.
        UPDATE dbo.Customers SET Full_Name = N'Nguyễn Văn An' WHERE Username = 'user01' AND Full_Name <> N'Nguyễn Văn An';
        UPDATE dbo.Customers SET Full_Name = N'Trần Thị Bình' WHERE Username = 'user02' AND Full_Name <> N'Trần Thị Bình';
        UPDATE dbo.Customers SET Full_Name = N'Lê Minh Tuấn' WHERE Username = 'user03' AND Full_Name <> N'Lê Minh Tuấn';
        UPDATE dbo.Customers SET Full_Name = N'Trần Văn Dũng' WHERE Username = 'user05' AND Full_Name <> N'Trần Văn Dũng';

        -- HR: đảm bảo nhân viên mẫu emp03 (dùng dynamic SQL vì cột Qualification
        -- được ALTER ở đầu batch này; SQL Server biên dịch cả batch trước khi chạy).
        -- Guard EXISTS Positions vì MigrationSql chạy trước SeedSql trên DB mới.
        IF NOT EXISTS (SELECT 1 FROM dbo.Employees WHERE Username = 'emp03')
            AND EXISTS (SELECT 1 FROM dbo.Positions)
            EXEC(N'INSERT INTO dbo.Employees (Username, Password_Hash, Full_Name, Date_Of_Birth, Gender, Phone_Number, Email, Position_ID, Base_Salary, Status, Qualification)
                   VALUES (''emp03'', ''seeded-via-app-accounts'', N''Nguyễn Minh Khoa'', ''1998-11-03'', N''Nam'', ''0903333333'', ''khoa@internetcafe.local'',
                       COALESCE((SELECT TOP 1 Position_ID FROM dbo.Positions WHERE Position_Name = N''Kỹ thuật viên''), (SELECT MIN(Position_ID) FROM dbo.Positions)),
                       6500000, ''Active'', N''Cao đẳng'')');

        -- HR: gắn Employee_ID của emp03 cho tài khoản demo 'staff' nếu đang NULL.
        UPDATE dbo.App_Accounts SET Employee_ID = (SELECT TOP 1 Employee_ID FROM dbo.Employees WHERE Username = 'emp03')
        WHERE Username = 'staff' AND Employee_ID IS NULL AND EXISTS (SELECT 1 FROM dbo.Employees WHERE Username = 'emp03');

        -- HR: lịch làm hôm nay cho emp03 để test chấm công.
        IF EXISTS (SELECT 1 FROM dbo.Employees WHERE Username = 'emp03') AND EXISTS (SELECT 1 FROM dbo.Work_Shifts)
            AND NOT EXISTS (SELECT 1 FROM dbo.Work_Schedules s JOIN dbo.Employees e ON e.Employee_ID = s.Employee_ID
                            WHERE e.Username = 'emp03' AND s.Work_Date = CAST(SYSUTCDATETIME() AS DATE))
            INSERT INTO dbo.Work_Schedules (Employee_ID, Shift_ID, Work_Date, Status)
            SELECT (SELECT TOP 1 Employee_ID FROM dbo.Employees WHERE Username = 'emp03'),
                   (SELECT MIN(Shift_ID) FROM dbo.Work_Shifts), CAST(SYSUTCDATETIME() AS DATE), 'Scheduled';

        -- HR: phiếu lương mẫu tháng hiện tại cho emp03.
        IF EXISTS (SELECT 1 FROM dbo.Employees WHERE Username = 'emp03')
            AND NOT EXISTS (SELECT 1 FROM dbo.Payroll p JOIN dbo.Employees e ON e.Employee_ID = p.Employee_ID
                            WHERE e.Username = 'emp03' AND p.Pay_Month = MONTH(SYSUTCDATETIME()) AND p.Pay_Year = YEAR(SYSUTCDATETIME()))
            INSERT INTO dbo.Payroll (Employee_ID, Pay_Month, Pay_Year, Base_Salary, Bonus, Deduction, Status, Workflow_Status)
            SELECT TOP 1 Employee_ID, MONTH(SYSUTCDATETIME()), YEAR(SYSUTCDATETIME()), 6500000, 500000, 0, 'Unpaid', 'Draft'
            FROM dbo.Employees WHERE Username = 'emp03';

        -- F&B 1a: chuẩn hóa danh mục (giữ nguyên các danh mục custom lạ).
        UPDATE dbo.Product_Categories SET Category_Name = N'Đồ uống'
        WHERE Category_Name = N'Thức uống'
           OR (Category_ID = 1 AND Category_Name NOT IN (N'Đồ uống', N'Thức ăn', N'Đồ ăn nhanh', N'Combo & Món thêm'));
        UPDATE dbo.Product_Categories SET Category_Name = N'Thức ăn'
        WHERE Category_Name = N'Đồ ăn'
           OR (Category_ID = 2 AND Category_Name NOT IN (N'Đồ uống', N'Thức ăn', N'Đồ ăn nhanh', N'Combo & Món thêm'));
        IF NOT EXISTS (SELECT 1 FROM dbo.Product_Categories WHERE Category_Name = N'Đồ ăn nhanh')
            INSERT INTO dbo.Product_Categories (Category_Name) VALUES (N'Đồ ăn nhanh');
        IF NOT EXISTS (SELECT 1 FROM dbo.Product_Categories WHERE Category_Name = N'Combo & Món thêm')
            INSERT INTO dbo.Product_Categories (Category_Name) VALUES (N'Combo & Món thêm');

        -- F&B 1b: sửa font 2 món đầu + bổ sung món phổ biến quán Net.
        UPDATE dbo.Products SET Product_Name = N'Trà sữa trân châu' WHERE Product_ID = 1 AND Product_Name <> N'Trà sữa trân châu';
        UPDATE dbo.Products SET Product_Name = N'Mì xào hải sản' WHERE Product_ID = 2 AND Product_Name <> N'Mì xào hải sản';
        DECLARE @FBDrink INT = (SELECT TOP 1 Category_ID FROM dbo.Product_Categories WHERE Category_Name = N'Đồ uống');
        DECLARE @FBFood INT = (SELECT TOP 1 Category_ID FROM dbo.Product_Categories WHERE Category_Name = N'Thức ăn');
        DECLARE @FBSnack INT = (SELECT TOP 1 Category_ID FROM dbo.Product_Categories WHERE Category_Name = N'Đồ ăn nhanh');
        DECLARE @FBCombo INT = (SELECT TOP 1 Category_ID FROM dbo.Product_Categories WHERE Category_Name = N'Combo & Món thêm');
        IF @FBDrink IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Products WHERE Product_Name = N'Nước ngọt Sting dâu')
            INSERT INTO dbo.Products (Category_ID, Product_Name, Price, Stock_Quantity, Status, Image_Url) VALUES (@FBDrink, N'Nước ngọt Sting dâu', 15000, 50, 'Active', NULL);
        IF @FBDrink IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Products WHERE Product_Name = N'Nước tăng lực Redbull')
            INSERT INTO dbo.Products (Category_ID, Product_Name, Price, Stock_Quantity, Status, Image_Url) VALUES (@FBDrink, N'Nước tăng lực Redbull', 20000, 50, 'Active', NULL);
        IF @FBDrink IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Products WHERE Product_Name = N'Cà phê sữa đá')
            INSERT INTO dbo.Products (Category_ID, Product_Name, Price, Stock_Quantity, Status, Image_Url) VALUES (@FBDrink, N'Cà phê sữa đá', 20000, 50, 'Active', NULL);
        IF @FBDrink IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Products WHERE Product_Name = N'Nước ngọt Pepsi lon')
            INSERT INTO dbo.Products (Category_ID, Product_Name, Price, Stock_Quantity, Status, Image_Url) VALUES (@FBDrink, N'Nước ngọt Pepsi lon', 15000, 50, 'Active', NULL);
        IF @FBFood IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Products WHERE Product_Name = N'Mì tôm 2 trứng xúc xích')
            INSERT INTO dbo.Products (Category_ID, Product_Name, Price, Stock_Quantity, Status, Image_Url) VALUES (@FBFood, N'Mì tôm 2 trứng xúc xích', 25000, 30, 'Active', NULL);
        IF @FBFood IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Products WHERE Product_Name = N'Cơm rang dưa bò')
            INSERT INTO dbo.Products (Category_ID, Product_Name, Price, Stock_Quantity, Status, Image_Url) VALUES (@FBFood, N'Cơm rang dưa bò', 40000, 30, 'Active', NULL);
        IF @FBFood IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Products WHERE Product_Name = N'Bánh mì thập cẩm')
            INSERT INTO dbo.Products (Category_ID, Product_Name, Price, Stock_Quantity, Status, Image_Url) VALUES (@FBFood, N'Bánh mì thập cẩm', 25000, 30, 'Active', NULL);
        IF @FBSnack IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Products WHERE Product_Name = N'Xúc xích nướng tiêu')
            INSERT INTO dbo.Products (Category_ID, Product_Name, Price, Stock_Quantity, Status, Image_Url) VALUES (@FBSnack, N'Xúc xích nướng tiêu', 15000, 50, 'Active', NULL);
        IF @FBSnack IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Products WHERE Product_Name = N'Khô gà lá chanh')
            INSERT INTO dbo.Products (Category_ID, Product_Name, Price, Stock_Quantity, Status, Image_Url) VALUES (@FBSnack, N'Khô gà lá chanh', 25000, 50, 'Active', NULL);
        IF @FBSnack IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Products WHERE Product_Name = N'Snack khoai tây Lay''s')
            INSERT INTO dbo.Products (Category_ID, Product_Name, Price, Stock_Quantity, Status, Image_Url) VALUES (@FBSnack, N'Snack khoai tây Lay''s', 15000, 50, 'Active', NULL);
        IF @FBCombo IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Products WHERE Product_Name = N'Trứng ốp la thêm')
            INSERT INTO dbo.Products (Category_ID, Product_Name, Price, Stock_Quantity, Status, Image_Url) VALUES (@FBCombo, N'Trứng ốp la thêm', 7000, 50, 'Active', NULL);
        IF @FBCombo IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Products WHERE Product_Name = N'Xúc xích thêm')
            INSERT INTO dbo.Products (Category_ID, Product_Name, Price, Stock_Quantity, Status, Image_Url) VALUES (@FBCombo, N'Xúc xích thêm', 10000, 50, 'Active', NULL);
        IF @FBCombo IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Products WHERE Product_Name = N'Combo Bất Bại (Mì xào + Sting)')
            INSERT INTO dbo.Products (Category_ID, Product_Name, Price, Stock_Quantity, Status, Image_Url) VALUES (@FBCombo, N'Combo Bất Bại (Mì xào + Sting)', 45000, 30, 'Active', NULL);

        -- F&B Image URLs: Cập nhật hình ảnh món ăn đồ uống bắt mắt chuẩn quán Net
        UPDATE dbo.Products SET Image_Url = 'http://127.0.0.1:5055/images/food/pepsi.jpg' WHERE Product_Name LIKE N'%Pepsi%';
        UPDATE dbo.Products SET Image_Url = 'http://127.0.0.1:5055/images/food/redbull.jpg' WHERE Product_Name LIKE N'%Redbull%';
        UPDATE dbo.Products SET Image_Url = 'http://127.0.0.1:5055/images/food/sting_dau.jpg' WHERE Product_Name LIKE N'%Sting%' OR Product_Name LIKE N'%Tài Lộc%';
        UPDATE dbo.Products SET Image_Url = 'http://127.0.0.1:5055/images/food/ca_phe_sua.jpg' WHERE Product_Name LIKE N'%Cà phê%';
        UPDATE dbo.Products SET Image_Url = 'http://127.0.0.1:5055/images/food/tra_sua.jpg' WHERE Product_Name LIKE N'%Trà sữa%' OR Product_Name LIKE N'%Trà đào%';
        UPDATE dbo.Products SET Image_Url = 'http://127.0.0.1:5055/images/food/banh_mi.jpg' WHERE Product_Name LIKE N'%Bánh mì%';
        UPDATE dbo.Products SET Image_Url = 'http://127.0.0.1:5055/images/food/com_rang.jpg' WHERE Product_Name LIKE N'%Cơm%' OR Product_Name LIKE N'%Gà rán%';
        UPDATE dbo.Products SET Image_Url = 'http://127.0.0.1:5055/images/food/mi_xao_trung.jpg' WHERE Product_Name LIKE N'%Mì xào%' OR Product_Name LIKE N'%Combo Bất Bại%';
        UPDATE dbo.Products SET Image_Url = 'http://127.0.0.1:5055/images/food/mi_tom.jpg' WHERE Product_Name LIKE N'%Mì tôm%' OR Product_Name LIKE N'%Mì cay%';
        UPDATE dbo.Products SET Image_Url = 'http://127.0.0.1:5055/images/food/kho_ga.jpg' WHERE Product_Name LIKE N'%Khô gà%';
        UPDATE dbo.Products SET Image_Url = 'http://127.0.0.1:5055/images/food/xuc_xich.jpg' WHERE Product_Name LIKE N'%Xúc xích%' AND Product_Name NOT LIKE N'%Mì tôm%';
        UPDATE dbo.Products SET Image_Url = 'http://127.0.0.1:5055/images/food/trung_op_la.jpg' WHERE Product_Name LIKE N'%Trứng ốp la%';
        UPDATE dbo.Products SET Image_Url = 'http://127.0.0.1:5055/images/food/snack.jpg' WHERE Product_Name LIKE N'%Snack%' OR Product_Name LIKE N'%Khoai tây%';

        -- F&B 1c: chuẩn hóa nhà cung cấp thực tế.
        IF EXISTS (SELECT 1 FROM dbo.Suppliers WHERE Name = N'PepsiCo Việt Nam')
            UPDATE dbo.Suppliers SET Name = N'Suntory PepsiCo Việt Nam', Phone = '02838247555' WHERE Name = N'PepsiCo Việt Nam';
        IF NOT EXISTS (SELECT 1 FROM dbo.Suppliers WHERE Name = N'Suntory PepsiCo Việt Nam')
            INSERT INTO dbo.Suppliers (Name, Phone, Email, Address, Status) VALUES (N'Suntory PepsiCo Việt Nam', '02838247555', NULL, NULL, 'Active');
        IF NOT EXISTS (SELECT 1 FROM dbo.Suppliers WHERE Name = N'Công ty CP Acecook Việt Nam')
            INSERT INTO dbo.Suppliers (Name, Phone, Email, Address, Status) VALUES (N'Công ty CP Acecook Việt Nam', '02838154064', NULL, NULL, 'Active');
        IF NOT EXISTS (SELECT 1 FROM dbo.Suppliers WHERE Name = N'Công ty CP Việt Nam Kỹ Nghệ Súc Sản (VISSAN)')
            INSERT INTO dbo.Suppliers (Name, Phone, Email, Address, Status) VALUES (N'Công ty CP Việt Nam Kỹ Nghệ Súc Sản (VISSAN)', '02835533999', NULL, NULL, 'Active');
        IF EXISTS (SELECT 1 FROM dbo.Suppliers WHERE Name = N'Highlands Coffee Supply' AND Phone <> '02873006666')
            UPDATE dbo.Suppliers SET Phone = '02873006666' WHERE Name = N'Highlands Coffee Supply';
        IF NOT EXISTS (SELECT 1 FROM dbo.Suppliers WHERE Name = N'Highlands Coffee Supply')
            INSERT INTO dbo.Suppliers (Name, Phone, Email, Address, Status) VALUES (N'Highlands Coffee Supply', '02873006666', 'supply@highlandscoffee.com.vn', NULL, 'Active');

        -- F&B 1d: sửa font và gắn NCC cho phiếu nhập cũ (giữ Supplier_ID đã có).
        IF EXISTS (SELECT 1 FROM dbo.Inventory_Transactions WHERE Inv_Trans_ID = 1)
            UPDATE dbo.Inventory_Transactions
            SET Note = N'Nhập kho ban đầu',
                Supplier_ID = COALESCE(Supplier_ID, (SELECT TOP 1 Supplier_ID FROM dbo.Suppliers WHERE Name LIKE N'%Highlands%' OR Name LIKE N'%Pepsi%'))
            WHERE Inv_Trans_ID = 1;
        IF EXISTS (SELECT 1 FROM dbo.Inventory_Transactions WHERE Inv_Trans_ID = 2)
            UPDATE dbo.Inventory_Transactions
            SET Note = N'Nhập nguyên liệu mì xào',
                Supplier_ID = COALESCE(Supplier_ID, (SELECT TOP 1 Supplier_ID FROM dbo.Suppliers WHERE Name LIKE N'%VISSAN%' OR Name LIKE N'%Acecook%' OR Name LIKE N'%KFC%'))
            WHERE Inv_Trans_ID = 2;

        -- Production upgrade 1: Cho phép Withdraw trong Transactions
        IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CHK_Trans_Type')
        BEGIN
            ALTER TABLE dbo.Transactions DROP CONSTRAINT CHK_Trans_Type;
            ALTER TABLE dbo.Transactions ADD CONSTRAINT CHK_Trans_Type CHECK (Trans_Type IN ('TopUp', 'Refund', 'Rental', 'FoodOrder', 'Withdraw'));
        END

        -- Production upgrade 2: Trigger TR_Sync_Customer_Balance xử lý Withdraw (-i.Amount)
        EXEC(N'
        CREATE OR ALTER TRIGGER TR_Sync_Customer_Balance
        ON dbo.Transactions
        AFTER INSERT
        AS
        BEGIN
            SET NOCOUNT ON;
            DECLARE @OpeningBalances TABLE (
                Customer_ID INT PRIMARY KEY,
                Opening_Balance DECIMAL(12,2) NOT NULL
            );

            ;WITH Deltas AS (
                SELECT i.Customer_ID,
                       SUM(CASE i.Trans_Type
                            WHEN ''TopUp'' THEN i.Amount + COALESCE(i.Topup_Bonus, cb.Bonus_Balance, 0)
                            WHEN ''Refund'' THEN i.Amount
                            WHEN ''Rental'' THEN -i.Amount
                            WHEN ''FoodOrder'' THEN -i.Amount
                            WHEN ''Withdraw'' THEN -i.Amount
                            ELSE 0 END) AS Net_Change
                FROM inserted i
                LEFT JOIN dbo.Combos cb ON i.Combo_ID = cb.Combo_ID
                GROUP BY i.Customer_ID
            )
            UPDATE c
            SET c.Balance = c.Balance + d.Net_Change
            OUTPUT inserted.Customer_ID, deleted.Balance
                INTO @OpeningBalances (Customer_ID, Opening_Balance)
            FROM dbo.Customers c
            JOIN Deltas d ON d.Customer_ID = c.Customer_ID;

            ;WITH TransactionDeltas AS (
                SELECT i.Transaction_ID, i.Customer_ID, i.Trans_Type,
                       CASE i.Trans_Type
                            WHEN ''TopUp'' THEN i.Amount + COALESCE(i.Topup_Bonus, cb.Bonus_Balance, 0)
                            WHEN ''Refund'' THEN i.Amount
                            WHEN ''Rental'' THEN -i.Amount
                            WHEN ''FoodOrder'' THEN -i.Amount
                            WHEN ''Withdraw'' THEN -i.Amount
                            ELSE 0 END AS Balance_Delta
                FROM inserted i
                LEFT JOIN dbo.Combos cb ON i.Combo_ID = cb.Combo_ID
            ),
            RunningBalances AS (
                SELECT td.Transaction_ID, td.Customer_ID, td.Trans_Type,
                       ob.Opening_Balance + COALESCE(
                           SUM(td.Balance_Delta) OVER (
                               PARTITION BY td.Customer_ID
                               ORDER BY td.Transaction_ID
                               ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING
                           ), 0
                       ) AS Balance_Before
                FROM TransactionDeltas td
                JOIN @OpeningBalances ob ON ob.Customer_ID = td.Customer_ID
            )
            UPDATE t
            SET t.Balance_Before = rb.Balance_Before
            FROM dbo.Transactions t
            JOIN RunningBalances rb ON rb.Transaction_ID = t.Transaction_ID
            WHERE rb.Trans_Type = ''TopUp''
              AND t.Balance_Before IS NULL;
        END;');
        EXEC sys.sp_settriggerorder @triggername = 'dbo.TR_Sync_Customer_Balance',
            @order = 'First', @stmttype = 'INSERT';

        -- Production upgrade 3: Gói Combo nạp giờ thực tế
        EXEC(N'
        SET QUOTED_IDENTIFIER ON;
        IF NOT EXISTS (SELECT 1 FROM dbo.Combos WHERE Combo_Name = N''Combo Đêm (50k tặng 15k)'')
            INSERT INTO dbo.Combos (Combo_Name, Price, Bonus_Balance, Description, Is_Active)
            VALUES (N''Combo Đêm (50k tặng 15k)'', 50000, 15000, N''Khuyến mãi chơi đêm 22h - 6h'', 1);
        IF NOT EXISTS (SELECT 1 FROM dbo.Combos WHERE Combo_Name = N''Combo Sinh Viên (100k tặng 35k)'')
            INSERT INTO dbo.Combos (Combo_Name, Price, Bonus_Balance, Description, Is_Active)
            VALUES (N''Combo Sinh Viên (100k tặng 35k)'', 100000, 35000, N''Nạp 100k tặng 35k cho tài khoản Member'', 1);
        IF NOT EXISTS (SELECT 1 FROM dbo.Combos WHERE Combo_Name = N''Combo Chiến Thần (200k tặng 80k)'')
            INSERT INTO dbo.Combos (Combo_Name, Price, Bonus_Balance, Description, Is_Active)
            VALUES (N''Combo Chiến Thần (200k tặng 80k)'', 200000, 80000, N''Nạp 200k tặng 80k tài khoản chính'', 1);
        IF NOT EXISTS (SELECT 1 FROM dbo.Combos WHERE Combo_Name = N''Combo Đại Gia (500k tặng 250k)'')
            INSERT INTO dbo.Combos (Combo_Name, Price, Bonus_Balance, Description, Is_Active)
            VALUES (N''Combo Đại Gia (500k tặng 250k)'', 500000, 250000, N''Nạp 500k tặng 250k tài khoản chính'', 1);
        ');

        -- Games catalog is admin-managed. Ensure the initial VALORANT row exists
        -- without overwriting or removing games later added by administrators.
        IF OBJECT_ID('dbo.Games', 'U') IS NULL
            EXEC(N'CREATE TABLE dbo.Games (
                Game_ID INT IDENTITY(1,1) PRIMARY KEY,
                Code NVARCHAR(50) NOT NULL UNIQUE,
                Name NVARCHAR(150) NOT NULL,
                Category NVARCHAR(50) NOT NULL,
                Executable_Path NVARCHAR(500) NOT NULL,
                Banner_Url NVARCHAR(500) NOT NULL,
                Description NVARCHAR(500) NULL,
                Is_Active BIT NOT NULL DEFAULT 1,
                Created_At DATETIMEOFFSET NOT NULL DEFAULT SYSDATETIMEOFFSET()
            );');
        EXEC(N'
            IF NOT EXISTS (SELECT 1 FROM dbo.Games WHERE Code = N''valorant'')
                INSERT INTO dbo.Games (Code, Name, Category, Executable_Path, Banner_Url, Description)
                VALUES (N''valorant'', N''VALORANT'', N''Bắn súng (FPS)'', N''D:\Riot Games\VALORANT\live\VALORANT.exe'',
                    N''http://127.0.0.1:5055/images/games/valorant.jpg'',
                    N''Game bắn súng chiến thuật 5v5 của Riot Games.'');

            IF NOT EXISTS (SELECT 1 FROM dbo.Games WHERE Code = N''lol'')
                INSERT INTO dbo.Games (Code, Name, Category, Executable_Path, Banner_Url, Description)
                VALUES (N''lol'', N''Liên Minh Huyền Thoại'', N''Chiến thuật (MOBA)'', N''C:\Riot Games\League of Legends\LeagueClient.exe'',
                    N''http://127.0.0.1:5055/images/games/lol.jpg'',
                    N''Đấu trường trực tuyến nhiều người chơi hàng đầu thế giới.'');

            IF NOT EXISTS (SELECT 1 FROM dbo.Games WHERE Code = N''cs2'')
                INSERT INTO dbo.Games (Code, Name, Category, Executable_Path, Banner_Url, Description)
                VALUES (N''cs2'', N''Counter-Strike 2'', N''Bắn súng (FPS)'', N''C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe'',
                    N''http://127.0.0.1:5055/images/games/cs2.jpg'',
                    N''Tựa game bắn súng góc nhìn thứ nhất kinh điển của Valve.'');

            IF NOT EXISTS (SELECT 1 FROM dbo.Games WHERE Code = N''pubg'')
                INSERT INTO dbo.Games (Code, Name, Category, Executable_Path, Banner_Url, Description)
                VALUES (N''pubg'', N''PUBG: BATTLEGROUNDS'', N''Sinh tồn'', N''C:\Program Files (x86)\Steam\steamapps\common\PUBG\TslGame\Binaries\Win64\TslGame.exe'',
                    N''http://127.0.0.1:5055/images/games/pubg.jpg'',
                    N''Tựa game sinh tồn Battle Royale 100 người khốc liệt.'');

            UPDATE dbo.Games SET Category = N''Thể thao'' WHERE Category LIKE ''%thao%'';
            UPDATE dbo.Games SET Category = N''Sinh tồn'' WHERE Code = N''pubg'';
        ');

        EXEC(N'
            IF OBJECT_ID(''dbo.Materials'', ''U'') IS NULL
            CREATE TABLE dbo.Materials (
                Material_ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Materials PRIMARY KEY,
                Material_Code NVARCHAR(50) NOT NULL CONSTRAINT UQ_Materials_Code UNIQUE,
                Material_Name NVARCHAR(100) NOT NULL,
                Unit NVARCHAR(30) NOT NULL,
                Stock_Quantity DECIMAL(12,2) NOT NULL CONSTRAINT DF_Materials_Stock DEFAULT 0.00,
                Reorder_Level DECIMAL(12,2) NOT NULL CONSTRAINT DF_Materials_Reorder DEFAULT 10.00,
                Unit_Cost DECIMAL(12,2) NOT NULL CONSTRAINT DF_Materials_Cost DEFAULT 0.00,
                Supplier_ID INT NULL CONSTRAINT FK_Materials_Supplier REFERENCES dbo.Suppliers(Supplier_ID),
                Status VARCHAR(20) NOT NULL CONSTRAINT DF_Materials_Status DEFAULT ''Active'',
                Created_At DATETIME2 NOT NULL CONSTRAINT DF_Materials_Created_At DEFAULT SYSUTCDATETIME(),
                Updated_At DATETIME2 NOT NULL CONSTRAINT DF_Materials_Updated_At DEFAULT SYSUTCDATETIME()
            );

            IF OBJECT_ID(''dbo.Product_Materials'', ''U'') IS NULL
            CREATE TABLE dbo.Product_Materials (
                Product_ID INT NOT NULL CONSTRAINT FK_Product_Materials_Product REFERENCES dbo.Products(Product_ID) ON DELETE CASCADE,
                Material_ID INT NOT NULL CONSTRAINT FK_Product_Materials_Material REFERENCES dbo.Materials(Material_ID) ON DELETE CASCADE,
                Quantity DECIMAL(10,2) NOT NULL,
                CONSTRAINT PK_Product_Materials PRIMARY KEY (Product_ID, Material_ID)
            );

            IF OBJECT_ID(''dbo.Material_Requests'', ''U'') IS NULL
            CREATE TABLE dbo.Material_Requests (
                Request_ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Material_Requests PRIMARY KEY,
                Item_Type VARCHAR(20) NOT NULL,
                Material_ID INT NULL CONSTRAINT FK_Material_Requests_Material REFERENCES dbo.Materials(Material_ID),
                Product_ID INT NULL CONSTRAINT FK_Material_Requests_Product REFERENCES dbo.Products(Product_ID),
                Quantity DECIMAL(12,2) NOT NULL,
                Status VARCHAR(20) NOT NULL CONSTRAINT DF_Material_Requests_Status DEFAULT ''Pending'',
                Note NVARCHAR(500) NULL,
                Requested_By_Account_ID INT NOT NULL CONSTRAINT FK_Material_Requests_Requester REFERENCES dbo.App_Accounts(Account_ID),
                Decided_By_Account_ID INT NULL CONSTRAINT FK_Material_Requests_Decider REFERENCES dbo.App_Accounts(Account_ID),
                Decided_At DATETIME2 NULL,
                Created_At DATETIME2 NOT NULL CONSTRAINT DF_Material_Requests_Created_At DEFAULT SYSUTCDATETIME()
            );

            IF NOT EXISTS (SELECT 1 FROM dbo.Materials)
            BEGIN
                INSERT INTO dbo.Materials (Material_Code, Material_Name, Unit, Stock_Quantity, Reorder_Level, Unit_Cost, Status) VALUES
                (N''MAT-MIGOI'', N''Mì gói Hảo Hảo'', N''gói'', 120.00, 30.00, 4500.00, ''Active''),
                (N''MAT-TRUNG'', N''Trứng gà'', N''quả'', 85.00, 20.00, 3000.00, ''Active''),
                (N''MAT-XUCXICH'', N''Xúc xích Đức'', N''cây'', 60.00, 15.00, 5000.00, ''Active''),
                (N''MAT-CAPHE'', N''Bột cà phê Robusta'', N''g'', 2500.00, 500.00, 250.00, ''Active''),
                (N''MAT-SUADAC'', N''Sữa đặc Ngôi Sao'', N''g'', 1800.00, 400.00, 80.00, ''Active''),
                (N''MAT-TRADEN'', N''Trà đen Lộc Phát'', N''g'', 1500.00, 300.00, 150.00, ''Active''),
                (N''MAT-DAVEN'', N''Đá viên sạch'', N''kg'', 50.00, 10.00, 2000.00, ''Active''),
                (N''MAT-BANHMI'', N''Bánh mì ổ'', N''ổ'', 35.00, 10.00, 4000.00, ''Active''),
                (N''MAT-PEPSI'', N''Lon Pepsi 330ml (nhập thô)'', N''lon'', 96.00, 24.00, 8000.00, ''Active''),
                (N''MAT-STING'', N''Chai Sting dâu 330ml'', N''chai'', 120.00, 24.00, 8500.00, ''Active'');
            END;
        ');

        COMMIT TRANSACTION;
        """;

    // This is intentionally independent of Database/InternetCafe Final.sql. That file is
    // the schema/reset script supplied with the project; this startup seed must remain
    // harmless when the application is restarted against a database that contains work.
    private const string SeedSql = """
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;

        IF NOT EXISTS (SELECT 1 FROM dbo.Departments)
            INSERT INTO dbo.Departments (Department_Name)
            VALUES (N'Vận hành'), (N'Kỹ thuật'), (N'Thu ngân');

        DECLARE @OperationsDepartmentId INT = COALESCE(
            (SELECT TOP 1 Department_ID FROM dbo.Departments WHERE Department_Name = N'Vận hành'),
            (SELECT MIN(Department_ID) FROM dbo.Departments));
        DECLARE @TechnicalDepartmentId INT = COALESCE(
            (SELECT TOP 1 Department_ID FROM dbo.Departments WHERE Department_Name = N'Kỹ thuật'),
            @OperationsDepartmentId);
        DECLARE @CashierDepartmentId INT = COALESCE(
            (SELECT TOP 1 Department_ID FROM dbo.Departments WHERE Department_Name = N'Thu ngân'),
            @OperationsDepartmentId);

        IF NOT EXISTS (SELECT 1 FROM dbo.Positions)
            INSERT INTO dbo.Positions (Position_Name, Department_ID, Access_Level)
            VALUES
                (N'Quản lý ca', @OperationsDepartmentId, 'Manager'),
                (N'Kỹ thuật viên', @TechnicalDepartmentId, 'Staff'),
                (N'Nhân viên thu ngân', @CashierDepartmentId, 'Staff');

        DECLARE @ManagerPositionId INT = COALESCE(
            (SELECT TOP 1 Position_ID FROM dbo.Positions WHERE Position_Name = N'Quản lý ca'),
            (SELECT MIN(Position_ID) FROM dbo.Positions));
        DECLARE @TechnicianPositionId INT = COALESCE(
            (SELECT TOP 1 Position_ID FROM dbo.Positions WHERE Position_Name = N'Kỹ thuật viên'),
            @ManagerPositionId);
        DECLARE @CashierPositionId INT = COALESCE(
            (SELECT TOP 1 Position_ID FROM dbo.Positions WHERE Position_Name = N'Nhân viên thu ngân'),
            @ManagerPositionId);

        IF NOT EXISTS (SELECT 1 FROM dbo.Employees)
            INSERT INTO dbo.Employees
                (Username, Password_Hash, Full_Name, Date_Of_Birth, Gender, Phone_Number, Email, Position_ID, Base_Salary, Status)
            VALUES
                ('emp01', 'seeded-via-app-accounts', N'Lê Văn Quân', '1995-03-10', N'Nam', '0901111111', 'quan@internetcafe.local', @ManagerPositionId, 8000000, 'Active'),
                ('emp02', 'seeded-via-app-accounts', N'Phạm Thị Ngân', '1999-07-22', N'Nữ', '0902222222', 'ngan@internetcafe.local', @CashierPositionId, 6000000, 'Active'),
                ('emp03', 'seeded-via-app-accounts', N'Nguyễn Minh Khoa', '1998-11-03', N'Nam', '0903333333', 'khoa@internetcafe.local', @TechnicianPositionId, 6500000, 'Active');

        DECLARE @ManagerEmployeeId INT = COALESCE(
            (SELECT TOP 1 Employee_ID FROM dbo.Employees WHERE Username = 'emp01'),
            (SELECT MIN(Employee_ID) FROM dbo.Employees));
        DECLARE @CashierEmployeeId INT = COALESCE(
            (SELECT TOP 1 Employee_ID FROM dbo.Employees WHERE Username = 'emp02'),
            @ManagerEmployeeId);

        IF NOT EXISTS (SELECT 1 FROM dbo.Membership_Tier)
            INSERT INTO dbo.Membership_Tier (Tier_Name, Discount_Rate)
            VALUES (N'Member', 0), (N'VIP', 0), (N'Silver', 5), (N'Gold', 10);

        DECLARE @MemberTierId INT = COALESCE(
            (SELECT TOP 1 Tier_ID FROM dbo.Membership_Tier WHERE Tier_Name = N'Member'),
            (SELECT MIN(Tier_ID) FROM dbo.Membership_Tier));
        DECLARE @VipTierId INT = COALESCE(
            (SELECT TOP 1 Tier_ID FROM dbo.Membership_Tier WHERE Tier_Name = N'VIP'),
            @MemberTierId);

        IF NOT EXISTS (SELECT 1 FROM dbo.Product_Categories)
            INSERT INTO dbo.Product_Categories (Category_Name)
            VALUES (N'Thức uống'), (N'Đồ ăn');

        DECLARE @DrinkCategoryId INT = COALESCE(
            (SELECT TOP 1 Category_ID FROM dbo.Product_Categories WHERE Category_Name = N'Thức uống'),
            (SELECT MIN(Category_ID) FROM dbo.Product_Categories));
        DECLARE @FoodCategoryId INT = COALESCE(
            (SELECT TOP 1 Category_ID FROM dbo.Product_Categories WHERE Category_Name = N'Đồ ăn'),
            @DrinkCategoryId);

        IF NOT EXISTS (SELECT 1 FROM dbo.Work_Shifts)
            INSERT INTO dbo.Work_Shifts (Shift_Name, Start_Time, End_Time)
            VALUES
                (N'Ca sáng', '06:00', '14:00'),
                (N'Ca chiều', '14:00', '22:00'),
                (N'Ca tối', '22:00', '06:00');

        DECLARE @MorningShiftId INT = COALESCE(
            (SELECT TOP 1 Shift_ID FROM dbo.Work_Shifts WHERE Shift_Name = N'Ca sáng'),
            (SELECT MIN(Shift_ID) FROM dbo.Work_Shifts));
        DECLARE @AfternoonShiftId INT = COALESCE(
            (SELECT TOP 1 Shift_ID FROM dbo.Work_Shifts WHERE Shift_Name = N'Ca chiều'),
            @MorningShiftId);

        IF NOT EXISTS (SELECT 1 FROM dbo.Computers)
            INSERT INTO dbo.Computers (Computer_Code, Zone_Type, Hourly_Rate, Status)
            VALUES
                ('PC01', 'Standard', 8000, 'Available'),
                ('PC02', 'VIP', 15000, 'Available'),
                ('PC03', 'Standard', 8000, 'Available'),
                ('PC04', 'Standard', 8000, 'Available'),
                ('PC05', 'VIP', 15000, 'Available'),
                ('PC06', 'VIP', 15000, 'Available'),
                ('PC07', 'Standard', 8000, 'Available');

        IF NOT EXISTS (SELECT 1 FROM dbo.Customers)
            INSERT INTO dbo.Customers
                (Username, Password_Hash, Full_Name, Date_Of_Birth, Hobbies, Phone_Number, Email, Balance, Tier_ID, Status)
            VALUES
                ('user01', 'seeded-via-app-accounts', N'Nguyễn Văn An', '2000-05-15', N'Game FPS, nước ngọt', '0901000001', 'an@internetcafe.local', 180000, @MemberTierId, 'Active'),
                ('user02', 'seeded-via-app-accounts', N'Trần Thị Bình', '1998-10-20', N'Game MOBA, trà sữa', '0901000002', 'binh@internetcafe.local', 120000, @VipTierId, 'Active'),
                ('user03', 'seeded-via-app-accounts', N'Lê Minh Tuấn', '2001-03-22', N'Battle Royale, cà phê', '0901000003', 'tuan@internetcafe.local', 250000, @MemberTierId, 'Active'),
                ('user04', 'seeded-via-app-accounts', N'Nguyễn Thị Hoa', '1997-08-14', N'MMORPG, trà đào', '0901000004', 'hoa@internetcafe.local', 500000, @VipTierId, 'Active'),
                ('user05', 'seeded-via-app-accounts', N'Trần Văn Dũng', '2003-11-05', N'FPS, game đối kháng', '0901000005', 'dung@internetcafe.local', 150000, @MemberTierId, 'Active');

        IF NOT EXISTS (SELECT 1 FROM dbo.Combos)
            INSERT INTO dbo.Combos (Combo_Name, Price, Bonus_Balance, Description, Is_Active)
            VALUES
                (N'Nạp 50.000 tặng 20.000', 50000, 20000, N'Ưu đãi demo cho khách thành viên.', 1),
                (N'Nạp 100.000 tặng 50.000', 100000, 50000, N'Ưu đãi demo cho khách thường xuyên.', 1);

        IF NOT EXISTS (SELECT 1 FROM dbo.Products)
            INSERT INTO dbo.Products (Category_ID, Product_Name, Price, Stock_Quantity, Status, Image_Url)
            VALUES
                (@DrinkCategoryId, N'Trà sữa trân châu', 25000, 50, 'Active', NULL),
                (@DrinkCategoryId, N'Cà phê sữa đá', 20000, 100, 'Active', NULL),
                (@DrinkCategoryId, N'Trà đào cam sả', 30000, 80, 'Active', NULL),
                (@DrinkCategoryId, N'Nước ngọt Pepsi', 15000, 150, 'Active', NULL),
                (@FoodCategoryId, N'Mì xào hải sản', 45000, 30, 'Active', NULL),
                (@FoodCategoryId, N'Gà rán ba miếng', 45000, 40, 'Active', NULL),
                (@FoodCategoryId, N'Cơm rang dưa bò', 40000, 35, 'Active', NULL),
                (@FoodCategoryId, N'Bánh mì thịt nguội', 25000, 60, 'Active', NULL);

        IF NOT EXISTS (SELECT 1 FROM dbo.Suppliers)
            INSERT INTO dbo.Suppliers (Name, Phone, Email, Address, Status)
            VALUES
                (N'Highlands Coffee Supply', '02873006666', 'supply@highlandscoffee.com.vn', N'Quận 1, TP. Hồ Chí Minh', 'Active'),
                (N'PepsiCo Việt Nam', '02838247555', 'sales@pepsico.vn', N'Quận 3, TP. Hồ Chí Minh', 'Active'),
                (N'KFC Supply Việt Nam', '02873007575', 'supply@kfcvietnam.com.vn', N'Quận Bình Thạnh, TP. Hồ Chí Minh', 'Active');

        IF NOT EXISTS (SELECT 1 FROM dbo.Surveys)
            INSERT INTO dbo.Surveys (Title, Description, Created_By, Is_Active)
            VALUES (N'Khảo sát món ăn đêm', N'Giúp quán cải thiện thực đơn phục vụ khách chơi tối.', @ManagerEmployeeId, 1);

        DECLARE @SurveyId INT = (SELECT MIN(Survey_ID) FROM dbo.Surveys);
        IF NOT EXISTS (SELECT 1 FROM dbo.Survey_Questions) AND @SurveyId IS NOT NULL
            INSERT INTO dbo.Survey_Questions (Survey_ID, Question_Text, Question_Type, Options)
            VALUES
                (@SurveyId, N'Bạn thường ăn đêm tại quán không?', 'Choice', N'Có|Không|Thỉnh thoảng'),
                (@SurveyId, N'Bạn muốn bổ sung món nào?', 'Text', NULL);

        IF NOT EXISTS (SELECT 1 FROM dbo.Work_Schedules)
           AND @ManagerEmployeeId IS NOT NULL AND @CashierEmployeeId IS NOT NULL
            INSERT INTO dbo.Work_Schedules (Employee_ID, Shift_ID, Work_Date, Status)
            VALUES
                (@ManagerEmployeeId, @AfternoonShiftId, CAST(GETDATE() AS date), 'Scheduled'),
                (@CashierEmployeeId, @MorningShiftId, CAST(GETDATE() AS date), 'Scheduled');

        COMMIT TRANSACTION;
        """;
}
