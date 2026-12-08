using System.Globalization;
using System.Net.Mail;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace InternetCafe.Backend.Services;

public static class CustomerValidation
{
    // Optional contact fields may be cleared; a supplied birthday must always be valid.
    public static string? Validate(string? birth, string? email, string? citizenId, bool requireBirth = false, DateOnly? today = null)
    {
        var date = today ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        if (requireBirth || birth is not null)
        {
            if (!DateOnly.TryParseExact(birth?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var birthday))
                return "Ngày sinh phải là ngày hợp lệ theo định dạng yyyy-MM-dd.";
            if (birthday > date || birthday < date.AddYears(-120))
                return "Ngày sinh không được ở tương lai và tuổi không được quá 120.";
        }
        email = email?.Trim();
        if (!string.IsNullOrEmpty(email) && (email.Length > 100 || !MailAddress.TryCreate(email, out var address)
            || address.Address != email || !Regex.IsMatch(email, @"^[^\s@<>]+@[^\s@<>.]+(?:\.[^\s@<>.]+)+$")))
            return "Email không đúng định dạng hoặc vượt quá 100 ký tự.";
        citizenId = citizenId?.Trim();
        if (!string.IsNullOrEmpty(citizenId) && !Regex.IsMatch(citizenId, @"^(?:[0-9]{9}|[0-9]{12})$"))
            return "CCCD phải gồm 12 chữ số hoặc CMND gồm 9 chữ số.";
        return null;
    }

    public static string? Validate(JsonElement body, bool requireBirth = false)
    {
        if (body.ValueKind != JsonValueKind.Object) return "Thông tin khách hàng phải là một đối tượng JSON.";
        foreach (var field in new[] { "dateOfBirth", "email", "citizenId" })
            if (body.TryGetProperty(field, out var value) && value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                return $"Trường {field} phải là chuỗi ký tự.";
        string? Read(string name) => body.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return Validate(Read("dateOfBirth"), Read("email"), Read("citizenId"), requireBirth || body.TryGetProperty("dateOfBirth", out _));
    }

    // All customer writes hold this range lock until their serializable transaction commits.
    public static async Task<bool> CitizenIdTakenAsync(SqlConnection connection, SqlTransaction transaction, string? citizenId, int? exceptId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(citizenId)) return false;
        await using var command = new SqlCommand("SELECT COUNT(*) FROM dbo.Customers WITH (UPDLOCK,HOLDLOCK) WHERE Citizen_ID=@citizenId AND (@exceptId IS NULL OR Customer_ID<>@exceptId)", connection, transaction);
        command.Parameters.AddWithValue("@citizenId", citizenId.Trim());
        command.Parameters.AddWithValue("@exceptId", (object?)exceptId ?? DBNull.Value);
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct)) > 0;
    }
}
