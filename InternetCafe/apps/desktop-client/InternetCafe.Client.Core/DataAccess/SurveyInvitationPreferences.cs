using System.Text.Json;

namespace InternetCafe.Client.Core;

internal static class SurveyInvitationPreferences
{
    private static readonly string PathName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InternetCafe", "survey-snoozes.json");

    public static Dictionary<string, DateOnly> Load()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, DateOnly>>(File.ReadAllText(PathName)) ?? []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    public static void Save(Dictionary<string, DateOnly> values)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
            File.WriteAllText(PathName, JsonSerializer.Serialize(values));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Survey reminder preference could not be saved: {ex.Message}");
        }
    }
}
