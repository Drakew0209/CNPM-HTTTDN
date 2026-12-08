using System.Text.Json;
using InternetCafe.Backend;
using InternetCafe.Backend.Data;
using InternetCafe.Backend.Services;
using Microsoft.Extensions.Configuration;

int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL: " + name);
    checks++;
}
var today = new DateOnly(2026, 11, 2);
var promotions = new Promotion[]
{
    new(1, "Topup 10%", "Topup", 10, [], today.ToDateTime(TimeOnly.MinValue), null),
    new(2, "Category 20%", "Category", 20, ["cat-001"], today.ToDateTime(TimeOnly.MinValue), null),
    new(3, "Free product", "Product", 100, ["p-001"], today.ToDateTime(TimeOnly.MinValue), null)
};
Check(Promotion.BestForTopup(promotions)?.Apply(50000m) == 5000m, "Regular top-up applies published bonus");
Check(Promotion.BestForProduct(promotions, "p-001", "cat-001")?.Apply(20000.50m) == 20000.50m, "100% product promotion overrides category and makes the line free");
Check(Promotion.BestForProduct(promotions, "p-002", "cat-001")?.Apply(20000m) == 4000m, "Category promotion applies to another item in the category");
Check(Promotion.BestForProduct(promotions, "p-003", "cat-002") is null, "Unrelated categories and products keep their price");
var mixedPromotion = promotions[1] with { Scope = "Food", TargetIds = ["cat-001", "p-003"] };
Check(mixedPromotion.Code == "KM-000002", "Existing promotion ID provides a stable code");
Check(mixedPromotion.AppliesTo("p-002", "cat-001"), "Mixed offer applies to products in the selected category");
Check(mixedPromotion.AppliesTo("p-003", "cat-002"), "Mixed offer also applies to an individually selected product");
Check(!mixedPromotion.AppliesTo("p-004", "cat-002"), "Mixed offer skips unselected products outside selected categories");
foreach (var invalid in new[] { "0123-01-01", "2027-01-01", "2026-11-03", "2023-02-29", "2001-02-30", "01/02/2000", "", "1906-11-01" })
    Check(CustomerValidation.Validate(invalid, null, null, today: today) is not null, "Invalid birthday " + invalid);
foreach (var valid in new[] { "2000-02-29", "1906-11-02", "2026-11-02" })
    Check(CustomerValidation.Validate(valid, null, null, today: today) is null, "Valid birthday " + valid);
Check(CustomerValidation.Validate(null, null, null, requireBirth: true) is not null, "Birthday required on create");
Check(CustomerValidation.Validate(null, null, null) is null, "Omitted fields on PATCH");
foreach (var invalid in new[] { "abc", "a@b", "a@@b.com", "a b@c.com", "Name <a@b.com>", "a@b..com", new string('x', 95) + "@abc.com" })
    Check(CustomerValidation.Validate(null, invalid, null) is not null, "Invalid email " + invalid);
foreach (var valid in new[] { "", " user+tag@example.com ", "user@example.com.vn" })
    Check(CustomerValidation.Validate(null, valid, null) is null, "Valid email");
foreach (var invalid in new[] { "123", "1234567890", "12345678901a", "１２３４５６７８９", "123 456789" })
    Check(CustomerValidation.Validate(null, null, invalid) is not null, "Invalid citizen ID");
foreach (var valid in new[] { "", "001234567890", "012345678", " 001234567890 " })
    Check(CustomerValidation.Validate(null, null, valid) is null, "Valid citizen ID with leading zero");
foreach (var body in new[] { "{\"email\":123}", "{\"citizenId\":[]}", "{\"dateOfBirth\":null}", "{\"dateOfBirth\":\"\"}" })
    Check(CustomerValidation.Validate(JsonDocument.Parse(body).RootElement) is not null, "Reject wrong field type or empty DOB");

var start = new DateTime(2026, 11, 2, 15, 0, 0, DateTimeKind.Unspecified);
var dto = new SessionDto("session-1", "c-1", "pc-1", start, null, 100000, 0, "Active", 8000);
var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var json = JsonSerializer.Serialize(dto, options);
using var document = JsonDocument.Parse(json);
Check(document.RootElement.GetProperty("startTime").GetString() == "2026-11-02T15:00:00Z", "Start timestamp has UTC Z without shifting");
var parsedStart = document.RootElement.GetProperty("startTime").GetDateTimeOffset();
var localNow = new DateTimeOffset(2026, 11, 2, 22, 0, 0, TimeSpan.FromHours(7));
Check((localNow - parsedStart).TotalSeconds == 0, "New session at UTC+7 starts at zero, not seven hours");
Check(decimal.Ceiling((decimal)(localNow.AddSeconds(60) - parsedStart).TotalSeconds * 8000 / 3600) == 134, "One-minute fee is 134, not 56134");
var completed = new SessionDto("session-1", "c-1", "pc-1", start, start.AddMinutes(1), 100000, 134, "Completed", 8000);
using var endDoc = JsonDocument.Parse(JsonSerializer.Serialize(completed, options));
Check(endDoc.RootElement.GetProperty("endTime").GetString()!.EndsWith("Z"), "Completed end timestamp is also UTC");
Check(JsonSerializer.Deserialize<SessionDto>(json, options)!.StartTime.Kind == DateTimeKind.Utc, "DTO round trip UTC");

// A bad connection proves these invalid requests are rejected before any DB access.
var connections = new SqlConnectionFactory(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:InternetCafe"] = "invalid" }).Build());
var auth = new AuthService(connections);
var management = new ManagementService(connections);
var repository = new CafeRepository(connections, new ManagementRepository(connections));
var actor = new IdentityContext(1, Roles.Owner, null, 1, "owner");
foreach (var field in new[] { ("dateOfBirth", "0123-01-01"), ("email", "invalid-email"), ("citizenId", "123") })
{
    var body = JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["username"]="test-valid", ["password"]="Test@12345", ["fullName"]="Test", ["phone"]="0901234567", ["dateOfBirth"]="2000-01-01", [field.Item1]=field.Item2 });
    Check((await management.CreateAsync(actor, "customers", body, default)).Error?.Code == "VALIDATION_ERROR", "Admin create rejects " + field.Item1);
    Check((await management.UpdateAsync(actor, "customers", "c-1", body, default)).Error?.Code == "VALIDATION_ERROR", "Admin update rejects " + field.Item1);
    Check((await repository.UpdateMeAsync(new IdentityContext(2, Roles.Customer, 1, null, "test"), body, default)).Error?.Code == "VALIDATION_ERROR", "Self profile rejects " + field.Item1);
    var request = new RegisterRequest("test-valid", "Test@12345", "Test", "0901234567", field.Item1 == "email" ? field.Item2 : null, field.Item1 == "dateOfBirth" ? field.Item2 : "2000-01-01", null, field.Item1 == "citizenId" ? field.Item2 : null);
    Check((await auth.RegisterAsync(request, default)).Error?.Code == "VALIDATION_ERROR", "Registration rejects " + field.Item1);
}
Check((await auth.RegisterAsync(new RegisterRequest(null!, null!, "Test", "0901234567", null, "2000-01-01", null), default)).Error?.Code == "VALIDATION_ERROR", "Null credentials do not throw");
Console.WriteLine($"PASS: {checks} regression checks. No database changes.");
