using System.Data;
using System.Text.Json;
using InternetCafe.Backend.Data;
using Microsoft.Data.SqlClient;

namespace InternetCafe.Backend.Services;

public sealed record SavePromotion(string Name, string Scope, int Percent, string[]? TargetIds);

public sealed record Promotion(int Id, string Name, string Scope, int Percent, string[] TargetIds, DateTime CreatedAt, DateTime? StoppedAt)
{
    public string Code { get; init; } = $"KM-{Id:D6}";

    public bool AppliesTo(string productId, string categoryId) =>
        Scope != "Topup" && (TargetIds.Contains(productId) || TargetIds.Contains(categoryId));

    public static Promotion? BestForTopup(IEnumerable<Promotion> active) =>
        active.Where(p => p.Scope == "Topup").OrderByDescending(p => p.Percent).ThenByDescending(p => p.Id).FirstOrDefault();

    public static Promotion? BestForProduct(IEnumerable<Promotion> active, string productId, string categoryId) =>
        active.Where(p => p.AppliesTo(productId, categoryId))
            .OrderByDescending(p => p.Percent).ThenByDescending(p => p.Id).FirstOrDefault();

    public decimal Apply(decimal amount) => Percent == 100 ? amount : decimal.Floor(amount * Percent / 100);
}

public sealed class PromotionRepository(SqlConnectionFactory connections)
{
    public async Task<IReadOnlyList<Promotion>> ListAsync(CancellationToken ct)
    {
        await using var connection = await connections.OpenAsync(ct);
        return await ReadAsync(connection, null, false, ct);
    }

    public static async Task<IReadOnlyList<Promotion>> ReadAsync(SqlConnection connection, SqlTransaction? transaction, bool activeOnly,
        CancellationToken ct, bool forUpdate = false)
    {
        var lockHint = forUpdate ? "WITH (TABLOCKX, HOLDLOCK)" : "";
        await using var command = new SqlCommand($"""
            SELECT Promotion_ID, Name, Scope, Rate_Percent, Target_Ids, Created_At, Stopped_At, Promotion_Code
            FROM dbo.Promotions {lockHint} WHERE @activeOnly = 0 OR Stopped_At IS NULL ORDER BY Promotion_ID DESC
            """, connection, transaction);
        command.Parameters.AddWithValue("@activeOnly", activeOnly);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var result = new List<Promotion>();
        while (await reader.ReadAsync(ct))
            result.Add(new Promotion(reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3),
                JsonSerializer.Deserialize<string[]>(reader.GetString(4)) ?? [], DateTime.SpecifyKind(reader.GetDateTime(5), DateTimeKind.Utc),
                reader.IsDBNull(6) ? null : DateTime.SpecifyKind(reader.GetDateTime(6), DateTimeKind.Utc))
            {
                Code = reader.GetString(7)
            });
        return result;
    }

    public async Task<OperationResult<object>> SaveAsync(int? id, SavePromotion request, CancellationToken ct)
    {
        var name = request.Name?.Trim();
        var targets = (request.TargetIds ?? []).Distinct().ToArray();
        if (string.IsNullOrEmpty(name) || name.Length > 150 || request.Percent is < 1 or > 100 ||
            request.Scope is not ("Topup" or "Category" or "Product" or "Food") ||
            (request.Scope == "Topup" ? targets.Length != 0 : targets.Length == 0))
            return OperationResult<object>.Fail("VALIDATION_ERROR", "Kiểm tra tên, mức khuyến mãi và đối tượng áp dụng.");

        await using var connection = await connections.OpenAsync(ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var existing = await ReadAsync(connection, transaction, false, ct, forUpdate: true);
        var current = existing.FirstOrDefault(p => p.Id == id);
        if (id is not null && current is null)
            return OperationResult<object>.Fail("NOT_FOUND", "Không tìm thấy khuyến mãi.", StatusCodes.Status404NotFound);
        if (current?.StoppedAt is not null)
            return OperationResult<object>.Fail("PROMOTION_STOPPED", "Phiếu đã dừng phát hành.", StatusCodes.Status409Conflict);

        if (request.Scope != "Topup")
        {
            var categories = new Dictionary<string, string>();
            var products = new List<(string Id, string CategoryId, string Name, bool Active)>();
            await using var catalog = new SqlCommand("""
                SELECT Category_ID, Category_Name FROM dbo.Product_Categories;
                SELECT Product_ID, Category_ID, Product_Name, Status FROM dbo.Products;
                """, connection, transaction);
            await using (var reader = await catalog.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                    categories.Add(CafeRepository.Id("cat", reader.GetInt32(0)), reader.GetString(1));
                await reader.NextResultAsync(ct);
                while (await reader.ReadAsync(ct))
                    products.Add((CafeRepository.Id("p", reader.GetInt32(0)), CafeRepository.Id("cat", reader.GetInt32(1)),
                        reader.GetString(2), reader.GetString(3) == "Active"));
            }

            var selected = targets.ToHashSet();
            var validCategories = request.Scope == "Product" ? [] : categories.Keys.ToArray();
            var validProducts = request.Scope == "Category" ? [] : products
                .Where(p => p.Active || current?.TargetIds.Contains(p.Id) == true).Select(p => p.Id).ToArray();
            if (selected.Except(validCategories.Concat(validProducts)).Any())
                return OperationResult<object>.Fail("VALIDATION_ERROR", "Có danh mục hoặc sản phẩm không còn hợp lệ.");

            foreach (var other in existing.Where(p => p.Id != id && p.StoppedAt is null && p.Scope != "Topup"))
            {
                var overlappingProduct = products.FirstOrDefault(p =>
                    (selected.Contains(p.Id) || selected.Contains(p.CategoryId)) && other.AppliesTo(p.Id, p.CategoryId));
                var overlappingCategory = other.TargetIds.FirstOrDefault(target => selected.Contains(target) && categories.ContainsKey(target));
                var overlappingName = overlappingProduct.Name ?? (overlappingCategory is null ? null : categories[overlappingCategory]);
                if (overlappingName is not null)
                    return OperationResult<object>.Fail("PROMOTION_OVERLAP",
                        $"«{overlappingName}» đã nằm trong phiếu {other.Code} – {other.Name} đang phát hành.", StatusCodes.Status409Conflict);
            }
        }

        await using var command = new SqlCommand(id is null
            ? """
                INSERT dbo.Promotions (Name, Scope, Rate_Percent, Target_Ids)
                OUTPUT inserted.Promotion_ID VALUES (@name, @scope, @percent, @targets)
                """
            : """
                UPDATE dbo.Promotions SET Name = @name, Scope = @scope, Rate_Percent = @percent, Target_Ids = @targets
                OUTPUT inserted.Promotion_ID WHERE Promotion_ID = @id
                """, connection, transaction);
        command.Parameters.AddWithValue("@id", (object?)id ?? DBNull.Value);
        command.Parameters.AddWithValue("@name", name);
        command.Parameters.AddWithValue("@scope", request.Scope);
        command.Parameters.AddWithValue("@percent", request.Percent);
        command.Parameters.AddWithValue("@targets", JsonSerializer.Serialize(targets));
        var savedId = (int)(await command.ExecuteScalarAsync(ct))!;
        await transaction.CommitAsync(ct);
        return OperationResult<object>.Ok(new { id = savedId });
    }

    public async Task<bool> StopAsync(int id, CancellationToken ct)
    {
        await using var connection = await connections.OpenAsync(ct);
        await using var command = new SqlCommand("""
            UPDATE dbo.Promotions SET Stopped_At = COALESCE(Stopped_At, SYSUTCDATETIME()) WHERE Promotion_ID = @id
            """, connection);
        command.Parameters.AddWithValue("@id", id);
        return await command.ExecuteNonQueryAsync(ct) > 0;
    }
}
