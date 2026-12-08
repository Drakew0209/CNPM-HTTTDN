using System.Text.Json;

namespace InternetCafe.Client.Core;

public sealed class ClientOperations(ICafeApi api)
{
    public string? AccessToken { get => api.AccessToken; set => api.AccessToken = value; }
    public DateTimeOffset? ServerTime => api.ServerTime;
    public bool IsStandalone => api is SmartCafeApi { IsStandalone: true };
    public string? CustomBaseUrl => api switch
    {
        SmartCafeApi smart => smart.CustomBaseUrl,
        CafeApi remote => remote.CustomBaseUrl,
        _ => null,
    };

    public void ConfigureServer(string? baseUrl)
    {
        if (api is SmartCafeApi smart)
        {
            smart.CustomBaseUrl = baseUrl;
            smart.ResetMode();
        }
        else if (api is CafeApi remote) remote.CustomBaseUrl = baseUrl;
    }

    public void RetryServer()
    {
        if (api is SmartCafeApi smart) smart.ResetMode();
    }

    public Task<LoginResult> LoginAsync(string username, string password) =>
        api.SendAsync<LoginResult>(HttpMethod.Post, "auth/login", new { username = username.Trim(), password });

    public Task<Customer> RegisterAsync(string username, string password, string fullName, string phone, string email, string dateOfBirth, string hobbies) =>
        api.SendAsync<Customer>(HttpMethod.Post, "auth/register", new { username = username.Trim(), password, fullName = fullName.Trim(), phone, email, dateOfBirth, hobbies });

    public Task LogoutAsync() => api.SendAsync<JsonElement>(HttpMethod.Post, "auth/logout", new { });
    public Task<JsonElement> GetHealthAsync() => api.GetAsync<JsonElement>("health");
    public Task<Workspace> GetWorkspaceAsync() => api.GetAsync<Workspace>("workspace");
    public Task<List<Combo>> GetCombosAsync() => api.GetAsync<List<Combo>>("combos");
    public Task<JsonElement> HeartbeatAsync(string machineId) =>
        api.SendAsync<JsonElement>(HttpMethod.Post, $"machines/{Uri.EscapeDataString(machineId)}/heartbeat", new { });

    public Task<Session> StartSessionAsync(string computerId) =>
        api.SendAsync<Session>(HttpMethod.Post, "sessions/start", new { computerId });

    public Task<Session> EndSessionAsync(string sessionId) =>
        api.SendAsync<Session>(HttpMethod.Post, $"sessions/{Uri.EscapeDataString(sessionId)}/end", new { });

    public Task<Order> OrderAsync(string computerId, IReadOnlyList<ClientOrderLine> items, string note) =>
        api.SendAsync<Order>(HttpMethod.Post, "orders", new
        {
            computerId, items, expectedTotal = items.Sum(item => item.Quantity * item.ExpectedUnitPrice),
            note, idempotencyKey = Guid.NewGuid().ToString(),
        });

    public Task CancelOrderAsync(string orderId) =>
        api.SendAsync<Order>(HttpMethod.Post, $"orders/{Uri.EscapeDataString(orderId)}/transition", new { status = "Cancelled" });

    public static bool TryParseTopupAmount(string input, out int amount) =>
        int.TryParse(input, out amount) && amount is >= 1000 and <= 10000000;

    public static decimal EstimateTopupBonus(string input, Combo? combo, TopupPromotion? promotion) =>
        combo?.BonusBalance ?? (TryParseTopupAmount(input, out var amount)
            ? decimal.Floor(amount * (promotion?.Percent ?? 0) / 100m) : 0m);

    public Task RequestTopupAsync(int amount, string? comboId, decimal expectedBonus, string paymentMethod, string note)
    {
        var method = paymentMethod == "Transfer" ? "[Chuyển khoản VietQR]" : "[Tiền mặt tại quầy]";
        var fullNote = string.IsNullOrWhiteSpace(note) ? method : $"{method} {note.Trim()}";
        return api.SendAsync<Topup>(HttpMethod.Post, "topups", new
        {
            amount, comboId, expectedBonus, note = fullNote, idempotencyKey = Guid.NewGuid().ToString(),
        });
    }

    public Task<Customer> SaveProfileAsync(string fullName, string phone, string email, string dateOfBirth, string hobbies) =>
        api.SendAsync<Customer>(HttpMethod.Patch, "me", new { fullName = fullName.Trim(), phone, email, dateOfBirth, hobbies });

    public Task ChangePasswordAsync(string currentPassword, string newPassword) =>
        api.SendAsync<JsonElement>(HttpMethod.Post, "me/password", new { currentPassword, newPassword });

    public Task SendFeedbackAsync(string subject, string content) =>
        api.SendAsync<Feedback>(HttpMethod.Post, "feedback", new { subject = subject.Trim(), content = content.Trim() });

    public Task AnswerSurveyAsync(string surveyId, Dictionary<string, string?> answers) =>
        api.SendAsync<SurveyResponse>(HttpMethod.Post, $"surveys/{Uri.EscapeDataString(surveyId)}/responses", new { answers });

    public Dictionary<string, DateOnly> ReadSurveySnoozes() => SurveyInvitationPreferences.Load();
    public void SaveSurveySnoozes(Dictionary<string, DateOnly> values) => SurveyInvitationPreferences.Save(values);
}

public sealed record ClientOrderLine(string ProductId, int Quantity, decimal ExpectedUnitPrice);
