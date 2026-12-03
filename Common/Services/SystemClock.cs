using PersonalFinance.Api.Common.Interfaces;
using PersonalFinance.Api.Features.Reminders;

namespace PersonalFinance.Api.Common.Services
{
    /// <summary>Reloj real. En las pruebas se sustituye por uno fijo.</summary>
    public class SystemClock : IClock
    {
        public DateOnly Today => ReminderRules.LocalToday(DateTime.UtcNow);

        public DateTime UtcNow => DateTime.UtcNow;
    }
}
