-- Dữ liệu minh họa báo cáo. Chạy trên InternetCafeDB dùng để demo.
-- Mặc định thêm các tháng đã bắt đầu của năm hiện tại và năm trước.
USE [InternetCafeDB];
GO

SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Now datetime2 = SYSUTCDATETIME();
DECLARE @FinalYear int = YEAR(DATEADD(hour, 7, @Now));
DECLARE @FirstYear int = @FinalYear - 1;
DECLARE @DemoUsername nvarchar(50) = N'report_demo_seed';
DECLARE @DemoName nvarchar(100) = N'[DEMO] Khách thống kê';

BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock
        @Resource = 'InternetCafe.ReportDemoSeed',
        @LockMode = 'Exclusive',
        @LockOwner = 'Transaction',
        @LockTimeout = 5000;
    IF @LockResult < 0
        THROW 51100, N'Đang có một lượt nạp dữ liệu demo khác.', 1;

    IF COL_LENGTH('dbo.Orders', 'Served_At') IS NULL
        OR COL_LENGTH('dbo.Orders', 'Recorded_At_Utc') IS NULL
        OR COL_LENGTH('dbo.Orders', 'Notes') IS NULL
        OR COL_LENGTH('dbo.Transactions', 'Recorded_At_Utc') IS NULL
        THROW 51101, N'Hãy khởi động backend một lần để cập nhật cấu trúc database.', 1;

    IF (SELECT COUNT(*) FROM sys.triggers WHERE is_disabled = 0 AND name IN
        ('TR_Sync_Customer_Balance', 'TR_Sync_Inventory', 'TR_Sync_Order_Details_Inventory', 'TR_Create_TopUp_Receipt')) <> 4
        THROW 51102, N'Các trigger đồng bộ ví, kho và biên nhận phải hoạt động trước khi nạp dữ liệu demo.', 1;

    DECLARE @EmployeeId int = (SELECT MIN(Employee_ID) FROM dbo.Employees);
    DECLARE @ComputerId int = (
        SELECT TOP (1) Computer_ID FROM dbo.Computers WHERE Hourly_Rate > 0 ORDER BY Computer_ID
    );
    DECLARE @HourlyRate decimal(12,2) = (SELECT Hourly_Rate FROM dbo.Computers WHERE Computer_ID = @ComputerId);
    DECLARE @TierId int = (SELECT MIN(Tier_ID) FROM dbo.Membership_Tier);
    IF @EmployeeId IS NULL OR @ComputerId IS NULL OR @TierId IS NULL
        THROW 51103, N'Database demo cần có nhân viên, máy trạm có giá giờ và hạng thành viên.', 1;

    DECLARE @Products table (
        ProductId int PRIMARY KEY,
        Price decimal(12,2) NOT NULL,
        StockBefore int NOT NULL
    );
    INSERT @Products (ProductId, Price, StockBefore)
    SELECT Product_ID, Price, Stock_Quantity
    FROM (
        SELECT Product_ID, Price, Stock_Quantity,
               ROW_NUMBER() OVER (PARTITION BY Category_ID ORDER BY Product_ID) AS RankInCategory
        FROM dbo.Products WITH (UPDLOCK, HOLDLOCK)
        WHERE Status = 'Active' AND Price > 0
    ) AS Catalog
    WHERE RankInCategory <= 2;
    IF NOT EXISTS (SELECT 1 FROM @Products)
        THROW 51104, N'Database demo cần có ít nhất một món đang bán có giá lớn hơn 0.', 1;

    DECLARE @CustomerId int, @StoredName nvarchar(100);
    SELECT @CustomerId = Customer_ID, @StoredName = Full_Name
    FROM dbo.Customers WITH (UPDLOCK, HOLDLOCK) WHERE Username = @DemoUsername;
    IF @CustomerId IS NOT NULL AND @StoredName <> @DemoName
        THROW 51105, N'Tên tài khoản dành cho dữ liệu demo đã được sử dụng.', 1;
    IF @CustomerId IS NULL
    BEGIN
        INSERT dbo.Customers (Username, Password_Hash, Full_Name, Tier_ID, Status, Balance)
        VALUES (@DemoUsername, N'SEED-DEMO-NO-LOGIN', @DemoName, @TierId, 'Inactive', 0);
        SET @CustomerId = CONVERT(int, SCOPE_IDENTITY());
    END;

    DECLARE @MonthStart date = DATEFROMPARTS(@FirstYear, 1, 1);
    DECLARE @PeriodsAdded int = 0;
    DECLARE @Lines table (ProductId int PRIMARY KEY, Quantity int NOT NULL, Price decimal(12,2) NOT NULL);
    WHILE YEAR(@MonthStart) <= @FinalYear
    BEGIN
        -- 09:00 UTC = 16:00 giờ Việt Nam, cùng ngày với mốc báo cáo.
        DECLARE @RecordedAt datetime2 = DATEADD(hour, 9, CONVERT(datetime2, @MonthStart));
        DECLARE @Marker nvarchar(50) = N'[DEMO-REPORT] ' + CONVERT(char(7), @MonthStart, 120);
        IF @RecordedAt <= @Now AND NOT EXISTS (
            SELECT 1 FROM dbo.Orders WHERE Customer_ID = @CustomerId AND Notes = @Marker
        )
        BEGIN
            DELETE FROM @Lines;
            INSERT @Lines (ProductId, Quantity, Price)
            SELECT ProductId, 2 + (ProductId % 5 + MONTH(@MonthStart) * (1 + ProductId % 3) + YEAR(@MonthStart) % 5) % 12, Price
            FROM @Products;

            DECLARE @FoodTotal decimal(12,2) = (SELECT SUM(Quantity * Price) FROM @Lines);
            DECLARE @Hours int = 1 + MONTH(@MonthStart) % 5;
            DECLARE @RentalTotal decimal(12,2) = @Hours * @HourlyRate;
            DECLARE @Topup decimal(12,2) = @FoodTotal + @RentalTotal;
            DECLARE @StartAt datetime2 = DATEADD(hour, -@Hours, @RecordedAt);
            DECLARE @TopupAt datetime2 = DATEADD(minute, -15, @StartAt);
            DECLARE @OpeningBalance decimal(12,2) = (SELECT Balance FROM dbo.Customers WHERE Customer_ID = @CustomerId);
            INSERT dbo.Transactions (Customer_ID, Processed_By, Trans_Type, Amount, Trans_Date, Recorded_At_Utc)
            VALUES (@CustomerId, @EmployeeId, 'TopUp', @Topup, @TopupAt, @TopupAt);

            INSERT dbo.Orders (Customer_ID, Computer_ID, Employee_ID, Order_Date, Recorded_At_Utc, Served_At, Total_Amount, Status, Notes)
            VALUES (@CustomerId, @ComputerId, @EmployeeId, @RecordedAt, @RecordedAt, @RecordedAt, @FoodTotal, 'Served', @Marker);
            DECLARE @OrderId int = CONVERT(int, SCOPE_IDENTITY());

            -- Bù đúng số lượng demo trước khi trigger trừ kho theo dòng đơn.
            INSERT dbo.Inventory_Transactions (Product_ID, Employee_ID, Trans_Type, Quantity, Note, Created_Date)
            SELECT ProductId, @EmployeeId, 'Import', Quantity, @Marker, DATEADD(minute, -10, @RecordedAt) FROM @Lines;
            INSERT dbo.Order_Details (Order_ID, Product_ID, Quantity, Unit_Price)
            SELECT @OrderId, ProductId, Quantity, Price FROM @Lines;
            INSERT dbo.Transactions (Customer_ID, Processed_By, Order_ID, Trans_Type, Amount, Trans_Date, Recorded_At_Utc)
            VALUES (@CustomerId, @EmployeeId, @OrderId, 'FoodOrder', @FoodTotal, @RecordedAt, @RecordedAt);

            INSERT dbo.Usage_Sessions (Customer_ID, Computer_ID, Employee_ID, Start_Time, End_Time, Start_Balance, Applied_Hourly_Rate, Amount, Status)
            VALUES (@CustomerId, @ComputerId, @EmployeeId, @StartAt, @RecordedAt,
                    @OpeningBalance + @Topup, @HourlyRate, @RentalTotal, 'Completed');
            DECLARE @SessionId int = CONVERT(int, SCOPE_IDENTITY());
            INSERT dbo.Transactions (Customer_ID, Processed_By, Session_ID, Trans_Type, Amount, Trans_Date, Recorded_At_Utc)
            VALUES (@CustomerId, @EmployeeId, @SessionId, 'Rental', @RentalTotal, @RecordedAt, @RecordedAt);

            IF (SELECT Balance FROM dbo.Customers WHERE Customer_ID = @CustomerId) <> @OpeningBalance
                THROW 51106, N'Số dư tài khoản demo không cân bằng. Đã hoàn tác lượt nạp.', 1;
            SET @PeriodsAdded += 1;
        END;
        SET @MonthStart = DATEADD(month, 1, @MonthStart);
    END;

    IF EXISTS (
        SELECT 1 FROM @Products AS Seed JOIN dbo.Products AS Product ON Product.Product_ID = Seed.ProductId
        WHERE Product.Stock_Quantity <> Seed.StockBefore
    )
        THROW 51107, N'Tồn kho thay đổi ngoài dự kiến. Đã hoàn tác lượt nạp.', 1;

    COMMIT TRANSACTION;
    SELECT @PeriodsAdded AS Thang_Moi, @FirstYear AS Nam_Bat_Dau, @FinalYear AS Nam_Ket_Thuc;
    SELECT CONVERT(char(7), DATEADD(hour, 7, Recorded_At_Utc), 120) AS Thang,
           SUM(CASE WHEN Trans_Type = 'Rental' THEN Amount ELSE 0 END) AS Doanh_Thu_Gio_Choi,
           SUM(CASE WHEN Trans_Type = 'FoodOrder' THEN Amount ELSE 0 END) AS Doanh_Thu_FB,
           SUM(CASE WHEN Trans_Type = 'TopUp' THEN Amount ELSE 0 END) AS Nap_Vi
    FROM dbo.Transactions WHERE Customer_ID = @CustomerId
    GROUP BY CONVERT(char(7), DATEADD(hour, 7, Recorded_At_Utc), 120)
    ORDER BY Thang;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO
