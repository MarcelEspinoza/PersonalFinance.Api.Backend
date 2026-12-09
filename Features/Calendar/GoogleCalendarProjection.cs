using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalFinance.Api.Data;
using PersonalFinance.Api.Features.Trips;
using PersonalFinance.Api.Models.Entities;
using PersonalFinance.Api.Services;
using PersonalFinance.Domain.Ledger.Enums;

namespace PersonalFinance.Api.Features.Calendar
{
    public sealed class GoogleCalendarProjection(AppDbContext db, GoogleCalendarSettings settings)
    {
        private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-ES");

        public async Task ReconcileAsync(GoogleCalendarConnection connection, DateTime now, CancellationToken ct)
        {
            var userId = connection.UserId;
            var desired = new Dictionary<string, string>(StringComparer.Ordinal);
            var usages = await db.ZeusHourUsages.AsNoTracking().Where(item => item.UserId == userId).ToListAsync(ct);
            foreach (var usage in usages)
            {
                var key = "zeus:" + usage.Id.ToString("N");
                var duration = $"{usage.Minutes / 60} h {usage.Minutes % 60:00} min";
                desired[key] = Event(userId, key, $"Zeus · Guardería · {duration}", usage.Date,
                    usage.StartTime, usage.EndTime, usage.Note, connection.ZeusColorId);
            }
            var stays = await db.ZeusCareStays.AsNoTracking()
                .Where(item => item.UserId == userId && (item.Kind == "day" || item.Kind == "night"))
                .ToListAsync(ct);
            foreach (var stay in stays)
            {
                var key = "zeus-care:" + stay.Id.ToString("N");
                if (stay.Provider == "daycare" && stay.Kind == "night")
                {
                    desired[key] = Event(userId, key, "Zeus · Guardería · Noches", stay.Date,
                        stay.StartTime ?? new TimeOnly(21, 0), stay.EndTime ?? new TimeOnly(9, 0), stay.Note,
                        connection.ZeusColorId, stay.Date.AddDays(stay.Nights));
                }
                else if (stay.Provider == "alessia" && stay.Kind == "night")
                {
                    desired[key] = Event(userId, key, "Zeus · Alessia · Noches", stay.Date,
                        null, null, null, connection.ZeusColorId, stay.Date.AddDays(stay.Nights));
                }
                else if (stay.Provider == "alessia" && stay.Kind == "day")
                {
                    desired[key] = Event(userId, key, "Zeus · Alessia · Cuidado", stay.Date,
                        stay.StartTime, stay.EndTime, null, connection.ZeusColorId);
                }
            }
            var pasanacos = await db.Pasanacos.AsNoTracking().Include(item => item.Participants)
                .Where(item => item.UserId == userId).ToListAsync(ct);
            foreach (var pasanaco in pasanacos)
            {
                foreach (var participant in pasanaco.Participants.Where(item =>
                    item.AssignedNumber >= 1 && item.AssignedNumber <= pasanaco.TotalParticipants
                    && (!pasanaco.IsCompleted || item.AssignedNumber <= pasanaco.CurrentRound)))
                {
                    var date = new DateOnly(pasanaco.StartYear, pasanaco.StartMonth, 5)
                        .AddMonths(participant.AssignedNumber - 1);
                    var key = "pasanaco:" + participant.Id;
                    desired[key] = Event(userId, key, $"Entregar pasanaco a {participant.Name}", date,
                        null, null, $"Pasanaco: {pasanaco.Name}. Este evento no confirma que se haya pagado.",
                        connection.PasanacoColorId);
                }
            }
            var trips = await db.Trips.AsNoTracking().Where(item => item.UserId == userId).ToListAsync(ct);
            var tripEntries = await db.TripEntries.AsNoTracking()
                .Where(link => link.Trip!.UserId == userId && link.LedgerEntry!.UserId == userId
                    && link.LedgerEntry.Status != EntryStatus.Skipped)
                .Select(link => new
                {
                    link.TripId, link.LedgerEntry!.Status, link.LedgerEntry.ActualAmount, link.LedgerEntry.ForecastAmount
                })
                .ToListAsync(ct);
            var tripAmounts = tripEntries.ToLookup(entry => entry.TripId,
                entry => (entry.Status, Amount: TripService.EntryAmount(entry.Status, entry.ActualAmount, entry.ForecastAmount)));
            foreach (var trip in trips)
            {
                var key = "trip:" + trip.Id.ToString("N");
                var amounts = tripAmounts[trip.Id].ToList();
                var total = amounts.Sum(item => item.Amount);
                var pending = total - amounts.Where(item => item.Status == EntryStatus.Paid).Sum(item => item.Amount);
                var title = string.IsNullOrWhiteSpace(trip.Destination)
                    ? $"Viaje · {trip.Name}" : $"Viaje · {trip.Name} · {trip.Destination}";
                var summary = $"Total: {Euros(total)} · Pendiente: {Euros(pending)}";
                var description = string.IsNullOrWhiteSpace(trip.Notes) ? summary : $"{trip.Notes}\n\n{summary}";
                desired[key] = Event(userId, key, title, trip.StartDate, null, null, description,
                    connection.TripColorId, trip.EndDate.AddDays(1));
            }
            var loans = await db.Loans.AsNoTracking().Where(loan => loan.UserId == userId).ToListAsync(ct);
            var pasanacoLoans = loans.Where(loan => loan.PasanacoId != null).Select(loan => loan.Id).ToHashSet();
            var today = DateOnly.FromDateTime(now);
            foreach (var debt in await LoanOverviewItems.LoadAsync(db, userId, loans, today, ct))
            {
                if (pasanacoLoans.Contains(debt.Id)) continue;
                if (debt.NextDate is not { } paymentDate || debt.NextAmount is not > 0m) continue;
                var key = "debt-payment:" + debt.Id.ToString("N");
                var incoming = debt.Direction == "in";
                var name = debt.CounterpartyName ?? debt.Title;
                var title = $"{(incoming ? "Cobro" : "Pago")} · {name} · {Euros(debt.NextAmount.Value)}";
                var pendingLine = incoming
                    ? $"Te quedan por cobrar {Euros(debt.RemainingAmount)} en total."
                    : $"Te quedan por pagar {Euros(debt.RemainingAmount)} en total.";
                var description = debt.CounterpartyName is null
                    ? $"{pendingLine}\nEste evento no confirma el pago."
                    : $"{debt.Title}\n{pendingLine}\nEste evento no confirma el pago.";
                desired[key] = Event(userId, key, title, paymentDate, null, null, description, connection.DebtColorId);
            }
            var reminders = await db.Reminders.AsNoTracking().Where(item => item.UserId == userId).ToListAsync(ct);
            foreach (var reminder in reminders)
            {
                var dueDate = reminder.SnoozedUntil > reminder.DueDate ? reminder.SnoozedUntil.Value : reminder.DueDate;
                desired["reminder:" + reminder.Id.ToString("N")] = JsonSerializer.Serialize(new
                {
                    title = reminder.Title,
                    notes = reminder.Notes ?? string.Empty,
                    due = dueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00Z",
                    status = reminder.IsDone ? "completed" : "needsAction",
                    completed = reminder.CompletedAt.HasValue
                        ? DateTime.SpecifyKind(reminder.CompletedAt.Value, DateTimeKind.Utc)
                            .ToString("O", CultureInfo.InvariantCulture)
                        : null
                });
            }
            var existing = await db.GoogleSyncItems.Where(item => item.UserId == userId).ToListAsync(ct);
            var bySource = existing.ToDictionary(item => item.SourceKey, StringComparer.Ordinal);
            foreach (var (key, payload) in desired)
            {
                if (!bySource.TryGetValue(key, out var item))
                {
                    var isTask = key.StartsWith("reminder:", StringComparison.Ordinal);
                    item = new GoogleSyncItem
                    {
                        UserId = userId,
                        SourceKey = key,
                        ResourceKind = isTask ? "task" : "event",
                        RemoteId = isTask ? null : Guid.NewGuid().ToString("N")
                    };
                    db.GoogleSyncItems.Add(item);
                }
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
                if (hash == item.DesiredHash) continue;
                item.Payload = payload;
                item.DesiredHash = hash;
                Reset(item, now);
            }
            foreach (var item in existing.Where(item => item.Payload is not null && !desired.ContainsKey(item.SourceKey)))
            {
                item.Payload = null;
                item.DesiredHash = string.Empty;
                Reset(item, now);
            }
            await db.SaveChangesAsync(ct);
        }

        private string Event(Guid userId, string source, string title, DateOnly date,
            TimeOnly? start, TimeOnly? end, string? note, int colorId, DateOnly? endDate = null)
        {
            object startValue;
            object endValue;
            if (start.HasValue && end.HasValue)
            {
                var timeZone = TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZone);
                var startsAt = LocalDateTime(date, start.Value, timeZone);
                var endsAt = LocalDateTime(endDate ?? date, end.Value, timeZone);
                if (endsAt <= startsAt)
                    throw new InvalidOperationException("Calendar event end must follow its start.");
                startValue = new { dateTime = startsAt, timeZone = settings.TimeZone };
                endValue = new { dateTime = endsAt, timeZone = settings.TimeZone };
            }
            else
            {
                startValue = new { date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
                endValue = new { date = (endDate ?? date.AddDays(1)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
            }
            return JsonSerializer.Serialize(new
            {
                summary = title,
                colorId = colorId.ToString(CultureInfo.InvariantCulture),
                description = note ?? "Sincronizado desde PersonalFinance.",
                start = startValue,
                end = endValue,
                visibility = "private",
                reminders = new { useDefault = false },
                extendedProperties = new
                {
                    @private = new { app = "personalfinance", user = userId.ToString("N"), source }
                }
            });
        }

        private static DateTimeOffset LocalDateTime(DateOnly date, TimeOnly time, TimeZoneInfo timeZone)
        {
            var local = date.ToDateTime(time, DateTimeKind.Unspecified);
            if (timeZone.IsInvalidTime(local))
                throw new GoogleCalendarRemoteException("Un horario de Zeus coincide con una hora inexistente por el cambio de hora. Corrige ese registro.");
            return new DateTimeOffset(local, timeZone.GetUtcOffset(local));
        }

        private static string Euros(decimal amount) =>
            amount.ToString("N2", Spanish) + " €";

        private static void Reset(GoogleSyncItem item, DateTime now)
        {
            item.NeedsSync = true;
            item.RetryAt = now;
            item.Attempts = 0;
            item.LastError = null;
        }
    }
}
