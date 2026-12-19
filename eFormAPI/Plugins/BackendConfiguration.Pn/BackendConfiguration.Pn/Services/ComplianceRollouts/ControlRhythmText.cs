namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>Danish display text for a control's rhythm.</summary>
internal static class ControlRhythmText
{
    internal static string Danish(ControlRhythm rhythm, string? drivingFieldLabel = null)
    {
        var every = rhythm.RepeatEvery;
        var text = rhythm.RepeatType switch
        {
            1 => every <= 1 ? "Hver dag" : $"Hver {every}. dag",
            2 => every <= 1 ? "Hver uge" : $"Hver {every}. uge",
            3 => every <= 1 ? "Hver måned" : $"Hver {every}. måned",
            4 => every <= 1 ? "Hvert år" : $"Hvert {every}. år",
            _ => $"Hver {every}. periode",
        };
        return string.IsNullOrWhiteSpace(drivingFieldLabel) ? text : $"{text} ({drivingFieldLabel})";
    }
}
