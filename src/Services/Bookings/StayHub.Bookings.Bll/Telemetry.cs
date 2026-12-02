using System.Diagnostics;

namespace StayHub.Bookings.Bll;

/// <summary>
/// Лаб. 05: власні spans бізнес-операцій. ServiceDefaults підписується на джерела "StayHub.*",
/// тож ці spans видно в trace поруч з HTTP- і SQL-spans. Теги — лише ідентифікатори й статуси, без персональних даних.
/// </summary>
internal static class Telemetry
{
    public static readonly ActivitySource Source = new("StayHub.Bookings");
}
