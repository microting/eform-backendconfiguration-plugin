#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <summary>
/// The Danish copy of the control report. Constants, not localization lookups: the monthly updater runs with no
/// request culture, and the report is an external document.
/// </summary>
internal static class ControlReportTexts
{
    public const string Report = "Kontrolrapport";
    public const string Reports = "Kontrolrapporter";
    public const string Chr = "CHR";
    public const string Period = "Periode";
    public const string KeyFigures = "Nøgletal";
    public const string KeyFigure = "Nøgletal";
    public const string Value = "Værdi";
    public const string DoneOfDue = "Udført";
    public const string DonePercent = "Udført %";
    public const string NotDone = "Ikke udført";
    public const string OpenFollowUps = "Åbne opfølgninger";
    public const string ControlPoints = "Kontrolpunkter";
    public const string Control = "Kontrol";
    public const string Area = "Område";
    public const string Date = "Dato";
    public const string SubControl = "Delkontrol";
    public const string Done = "Udført";
    public const string DoneBy = "Udført af";
    public const string Continued = "fortsat";
    public const string NoRounds = "Ingen runder i perioden";
    public const string Deviations = "Afvigelser og opfølgninger";
    public const string Field = "Felt";
    public const string Text = "Tekst";
    public const string FollowUp = "Opfølgning";
    public const string Status = "Status";
    public const string Open = "Åben";
    public const string Closed = "Lukket";
    public const string Notes = "Kommentarer og påmindelser";
    public const string Number = "Nr.";
    public const string Comment = "Kommentar";
    public const string Reminder = "Påmindelse";
    public const string ReminderOn = "påmindelse";
    public const string Images = "Billeder";
    public const string DeviationMark = "(!)";

    public const string YearToDate = "År til dato";
    public const string Stopped = "Opdateres ikke længere: filen er slettet";

    public static string Title(string setName) => $"{Report} · {setName}";

    public static string CalendarYear(int year) => $"Kalenderår {year}";
}
