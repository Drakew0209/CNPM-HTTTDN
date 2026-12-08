namespace InternetCafe.Backend.Data;

public static class MaterialReceiptSql
{
    public static readonly string[] Statements =
    [
        """
        IF OBJECT_ID('dbo.Material_Receipts','U') IS NULL
        CREATE TABLE dbo.Material_Receipts (
            Receipt_ID INT IDENTITY PRIMARY KEY,
            Supplier_ID INT NOT NULL REFERENCES dbo.Suppliers(Supplier_ID),
            Note NVARCHAR(500) NULL,
            Performed_By_Account_ID INT NOT NULL REFERENCES dbo.App_Accounts(Account_ID),
            Created_At DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
        );
        """,
        """
        IF OBJECT_ID('dbo.Material_Receipt_Items','U') IS NULL
        CREATE TABLE dbo.Material_Receipt_Items (
            Receipt_ID INT NOT NULL REFERENCES dbo.Material_Receipts(Receipt_ID),
            Material_ID INT NOT NULL REFERENCES dbo.Materials(Material_ID),
            Quantity DECIMAL(12,2) NOT NULL CHECK (Quantity > 0),
            Unit_Cost DECIMAL(12,2) NOT NULL CHECK (Unit_Cost >= 0),
            PRIMARY KEY (Receipt_ID,Material_ID)
        );
        """
    ];
}
