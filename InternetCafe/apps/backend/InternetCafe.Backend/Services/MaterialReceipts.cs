using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;

namespace InternetCafe.Backend.Services;

public sealed partial class ManagementService
{
    private async Task<OperationResult<object>> CreateMaterialReceiptAsync(IdentityContext actor, JsonElement body, CancellationToken ct)
    {
        if (!actor.IsManagement) return Forbidden();
        if (body.ValueKind != JsonValueKind.Object) return Validation("Nội dung phiếu không hợp lệ.");
        var items = Array(body, "items").ToArray();
        var supplierId = ParseId(Value(body, "supplierId"), "supplier");
        var hasNewSupplier = body.TryGetProperty("newSupplier", out var supplier) && supplier.ValueKind == JsonValueKind.Object;
        var note = Value(body, "note") ?? "";
        if (items.Length is < 1 or > 100 || note.Length > 500)
            return Validation("Phiếu cần từ 1 đến 100 dòng; ghi chú tối đa 500 ký tự.");
        if ((supplierId is not null) == hasNewSupplier)
            return Validation("Chọn một nhà cung cấp có sẵn hoặc nhập nhà cung cấp mới.");
        if (hasNewSupplier && (Required(supplier, "name") is not { Length: <= 100 } ||
            Value(supplier, "phone") is not { Length: >= 9 and <= 15 } phone ||
            !System.Text.RegularExpressions.Regex.IsMatch(phone, @"^[0-9+ ()-]{9,15}$") ||
            (Value(supplier, "email")?.Length ?? 0) > 100 || (Value(supplier, "address")?.Length ?? 0) > 255))
            return Validation("Nhập tên nhà cung cấp (tối đa 100 ký tự), điện thoại hợp lệ, email và địa chỉ đúng độ dài.");
        if (hasNewSupplier && Value(supplier, "email") is { Length: > 0 } email && !System.Net.Mail.MailAddress.TryCreate(email, out _))
            return Validation("Email nhà cung cấp không hợp lệ.");
        var lines = new List<(int MaterialId, decimal Quantity, decimal Cost)>();
        foreach (var item in items)
        {
            if (item.ValueKind != JsonValueKind.Object) return Validation("Dòng nguyên vật liệu không hợp lệ.");
            if (!item.TryGetProperty("quantity", out var quantityJson) || quantityJson.ValueKind != JsonValueKind.Number ||
                !item.TryGetProperty("unitCost", out var costJson) || costJson.ValueKind != JsonValueKind.Number)
                return Validation("Số lượng và đơn giá phải là số.");
            var materialId = ParseId(Value(item, "materialId"), "mat");
            var quantity = Decimal(item, "quantity"); var cost = Decimal(item, "unitCost");
            if (materialId is null || quantity is null or <= 0 or > 9999999999.99m || cost is null or < 0 or > 9999999999.99m ||
                decimal.Round(quantity.Value, 2) != quantity || decimal.Round(cost.Value, 2) != cost || lines.Any(l => l.MaterialId == materialId))
                return Validation("Chọn mã NVL có sẵn, không trùng dòng; số lượng phải lớn hơn 0, đơn giá không âm và tối đa 2 số lẻ.");
            lines.Add((materialId.Value, quantity.Value, cost.Value));
        }
        await using var c = await connections.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        // Validate and lock in a stable order before inserting either supplier or receipt.
        foreach (var line in lines.OrderBy(l => l.MaterialId))
        {
            await using var check = new SqlCommand("SELECT Stock_Quantity FROM dbo.Materials WITH(UPDLOCK,HOLDLOCK) WHERE Material_ID=@id AND Status='Active'", c, tx);
            check.Parameters.AddWithValue("@id", line.MaterialId);
            var stock = await check.ExecuteScalarAsync(ct);
            if (stock is null || Convert.ToDecimal(stock) + line.Quantity > 9999999999.99m)
                return Validation("Nguyên vật liệu không tồn tại, đã ngừng hoạt động hoặc tồn kho vượt giới hạn.");
        }
        if (hasNewSupplier)
            supplierId = await ScalarIntAsync(c, "INSERT dbo.Suppliers(Name,Phone,Email,Address,Status) VALUES(@name,@phone,@email,@address,'Active'); SELECT CAST(SCOPE_IDENTITY() AS int);", ct, tx,
                ("@name", Required(supplier, "name")!), ("@phone", Value(supplier, "phone")!), ("@email", Db(Value(supplier, "email"))), ("@address", Db(Value(supplier, "address"))));
        else if (await ScalarIntAsync(c, "SELECT COUNT(*) FROM dbo.Suppliers WITH(UPDLOCK,HOLDLOCK) WHERE Supplier_ID=@id AND Status='Active'", ct, tx, ("@id", supplierId!.Value)) == 0)
            return Validation("Nhà cung cấp không tồn tại hoặc đã ngừng hoạt động.");
        var receiptId = await ScalarIntAsync(c, "INSERT dbo.Material_Receipts(Supplier_ID,Note,Performed_By_Account_ID) VALUES(@supplier,@note,@actor); SELECT CAST(SCOPE_IDENTITY() AS int);", ct, tx,
            ("@supplier", supplierId!.Value), ("@note", note), ("@actor", actor.AccountId));
        foreach (var line in lines)
        {
            await ExecuteNonQueryAsync(c, """
                INSERT dbo.Material_Receipt_Items(Receipt_ID,Material_ID,Quantity,Unit_Cost)
                VALUES(@receipt,@material,@quantity,@cost);
                UPDATE dbo.Materials SET Stock_Quantity=Stock_Quantity+@quantity, Unit_Cost=@cost,
                    Supplier_ID=@supplier, Updated_At=SYSUTCDATETIME() WHERE Material_ID=@material;
                """, ct, tx, ("@material", line.MaterialId), ("@quantity", line.Quantity), ("@cost", line.Cost),
                ("@supplier", supplierId.Value), ("@receipt", receiptId));
        }
        await tx.CommitAsync(ct);
        return OperationResult<object>.Ok(new { id = $"PN-NVL-{receiptId:D6}" });
    }
}

public sealed record MaterialReceiptLine(string MaterialId, string Code, string Name, string Unit, decimal Quantity, decimal UnitCost);
public sealed record MaterialReceipt(string Id, string SupplierName, string CreatedBy, string Note, DateTime CreatedAt, IReadOnlyList<MaterialReceiptLine> Items);

public sealed class MaterialReceiptRepository(InternetCafe.Backend.Data.SqlConnectionFactory connections)
{
    public async Task<IReadOnlyList<MaterialReceipt>> ListAsync(CancellationToken ct)
    {
        await using var c = await connections.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
            SELECT h.Receipt_ID,s.Name,a.Full_Name,COALESCE(h.Note,''),h.Created_At,
                   m.Material_ID,m.Material_Code,m.Material_Name,m.Unit,t.Quantity,t.Unit_Cost
            FROM dbo.Material_Receipts h JOIN dbo.Suppliers s ON s.Supplier_ID=h.Supplier_ID
            JOIN dbo.App_Accounts a ON a.Account_ID=h.Performed_By_Account_ID
            JOIN dbo.Material_Receipt_Items t ON t.Receipt_ID=h.Receipt_ID
            JOIN dbo.Materials m ON m.Material_ID=t.Material_ID
            ORDER BY h.Created_At DESC,h.Receipt_ID DESC,t.Material_ID
            """, c);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var receipts = new List<MaterialReceipt>(); var lines = new Dictionary<int, List<MaterialReceiptLine>>();
        while (await reader.ReadAsync(ct))
        {
            var key = reader.GetInt32(0);
            if (!lines.TryGetValue(key, out var details))
            {
                details = []; lines.Add(key, details);
                receipts.Add(new($"PN-NVL-{key:D6}", reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    DateTime.SpecifyKind(reader.GetDateTime(4), DateTimeKind.Utc), details));
            }
            details.Add(new($"mat-{reader.GetInt32(5):D3}", reader.GetString(6), reader.GetString(7), reader.GetString(8), reader.GetDecimal(9), reader.GetDecimal(10)));
        }
        return receipts;
    }
}
