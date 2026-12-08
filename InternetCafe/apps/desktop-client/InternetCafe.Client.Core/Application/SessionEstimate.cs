namespace InternetCafe.Client.Core;

/// <summary>Display-only estimate: no balance mutation or local billing.</summary>
public sealed record SessionEstimate(TimeSpan Elapsed, TimeSpan? Remaining, decimal EstimatedRental)
{
    public static SessionEstimate Calculate(decimal balance, DateTimeOffset? start, decimal hourlyRate, DateTimeOffset now)
    {
        var elapsed = start is { } value ? TimeSpan.FromSeconds(Math.Max(0, (now - value).TotalSeconds)) : TimeSpan.Zero;
        var rental = decimal.Ceiling((decimal)elapsed.TotalSeconds * Math.Max(0, hourlyRate) / 3600m);
        var remaining = hourlyRate > 0 ? TimeSpan.FromSeconds((double)(Math.Max(0, balance - rental) / hourlyRate * 3600m)) : (TimeSpan?)null;
        return new(elapsed, remaining, rental);
    }
    public static string Duration(TimeSpan value) => $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}";
}

