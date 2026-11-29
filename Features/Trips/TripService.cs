using Microsoft.EntityFrameworkCore;
using PersonalFinance.Api.Common.Exceptions;
using PersonalFinance.Api.Common.Interfaces;
using PersonalFinance.Api.Data;
using PersonalFinance.Api.Models.Entities;
using PersonalFinance.Domain.Ledger.Entities;
using PersonalFinance.Domain.Ledger.Enums;

namespace PersonalFinance.Api.Features.Trips
{
    public sealed class TripService(AppDbContext db, IClock clock)
    {
        private const int MaxCandidateDays = 731;
        private const int MaxCandidates = 500;

        public async Task<IReadOnlyList<TripDto>> ListAsync(
            Guid userId, DateOnly? from, DateOnly? to, CancellationToken ct)
        {
            if (from.HasValue && to.HasValue && to.Value < from.Value)
                throw new BusinessRuleException("La fecha final no puede ser anterior a la inicial.");
            var query = db.Trips.AsNoTracking().Where(trip => trip.UserId == userId);
            if (from.HasValue) query = query.Where(trip => trip.EndDate >= from.Value);
            if (to.HasValue) query = query.Where(trip => trip.StartDate <= to.Value);
            var trips = await query.OrderBy(trip => trip.StartDate).ThenBy(trip => trip.Name).ToListAsync(ct);
            return await MapAsync(userId, trips, ct);
        }

        public async Task<TripDto> GetAsync(Guid userId, Guid id, CancellationToken ct)
        {
            var trip = await db.Trips.AsNoTracking().FirstOrDefaultAsync(trip => trip.Id == id && trip.UserId == userId, ct)
                ?? throw new NotFoundException("No encuentro ese viaje.");
            return (await MapAsync(userId, [trip], ct))[0];
        }

        public async Task<TripDto> CreateAsync(Guid userId, CreateTripDto dto, CancellationToken ct)
        {
            var trip = new Trip { UserId = userId, CreatedAt = clock.UtcNow };
            Apply(trip, dto);
            db.Trips.Add(trip);
            if (dto.EntryIds is { Count: > 0 })
                await LinkEntriesAsync(userId, trip, dto.EntryIds, ct);
            await db.SaveChangesAsync(ct);
            return await GetAsync(userId, trip.Id, ct);
        }

        public async Task<TripDto> UpdateAsync(Guid userId, Guid id, SaveTripDto dto, CancellationToken ct)
        {
            var trip = await FindAsync(userId, id, ct);
            Apply(trip, dto);
            await db.SaveChangesAsync(ct);
            return await GetAsync(userId, trip.Id, ct);
        }

        public async Task DeleteAsync(Guid userId, Guid id, CancellationToken ct)
        {
            var trip = await FindAsync(userId, id, ct);
            var links = await db.TripEntries.Where(link => link.TripId == trip.Id).ToListAsync(ct);
            db.TripEntries.RemoveRange(links);
            db.Trips.Remove(trip);
            await db.SaveChangesAsync(ct);
        }

        public async Task<TripDto> AddEntriesAsync(Guid userId, Guid id, LinkTripEntriesDto dto, CancellationToken ct)
        {
            var trip = await FindAsync(userId, id, ct);
            if (dto.EntryIds.Count == 0)
                throw new BusinessRuleException("Elige al menos un gasto para vincular.");
            await LinkEntriesAsync(userId, trip, dto.EntryIds, ct);
            await db.SaveChangesAsync(ct);
            return await GetAsync(userId, trip.Id, ct);
        }

        public async Task<TripDto> RemoveEntryAsync(Guid userId, Guid id, Guid entryId, CancellationToken ct)
        {
            var trip = await FindAsync(userId, id, ct);
            var link = await db.TripEntries.FirstOrDefaultAsync(
                    link => link.TripId == trip.Id && link.LedgerEntryId == entryId, ct)
                ?? throw new NotFoundException("Ese gasto no está vinculado a este viaje.");
            db.TripEntries.Remove(link);
            await db.SaveChangesAsync(ct);
            return await GetAsync(userId, trip.Id, ct);
        }

        public async Task<IReadOnlyList<TripCandidateEntryDto>> CandidatesAsync(
            Guid userId, DateOnly? from, DateOnly? to, string? search, CancellationToken ct)
        {
            var start = from ?? clock.Today.AddMonths(-1);
            var end = to ?? start.AddMonths(2);
            if (end < start)
                throw new BusinessRuleException("La fecha final no puede ser anterior a la inicial.");
            if (end.DayNumber - start.DayNumber > MaxCandidateDays)
                throw new BusinessRuleException("Elige un rango de fechas de dos años como máximo.");
            var text = search?.Trim();
            var query = db.LedgerEntries.AsNoTracking()
                .Where(entry => entry.UserId == userId && entry.Direction == EntryDirection.Out
                    && !entry.IsTransfer && entry.Status != EntryStatus.Skipped
                    && (entry.ValueDate ?? entry.DueDate) >= start
                    && (entry.ValueDate ?? entry.DueDate) <= end);
            if (!string.IsNullOrEmpty(text))
                query = query.Where(entry => (entry.Description != null && entry.Description.Contains(text))
                    || entry.Concept!.Name.Contains(text));
            var entries = await query
                .Include(entry => entry.Concept)
                .OrderBy(entry => entry.ValueDate ?? entry.DueDate).ThenBy(entry => entry.Description)
                .Take(MaxCandidates)
                .ToListAsync(ct);
            var ids = entries.Select(entry => entry.Id).ToList();
            var links = await db.TripEntries.AsNoTracking()
                .Where(link => ids.Contains(link.LedgerEntryId))
                .Select(link => new { link.LedgerEntryId, link.TripId, TripName = link.Trip!.Name })
                .ToDictionaryAsync(link => link.LedgerEntryId, ct);
            return entries.Select(entry =>
            {
                var link = links.GetValueOrDefault(entry.Id);
                return new TripCandidateEntryDto(
                    entry.Id, EntryDate(entry), Description(entry), entry.Concept?.Name ?? "",
                    Amount(entry), entry.Status, link?.TripId, link?.TripName);
            }).ToList();
        }

        private async Task<Trip> FindAsync(Guid userId, Guid id, CancellationToken ct) =>
            await db.Trips.FirstOrDefaultAsync(trip => trip.Id == id && trip.UserId == userId, ct)
                ?? throw new NotFoundException("No encuentro ese viaje.");

        private async Task LinkEntriesAsync(Guid userId, Trip trip, IEnumerable<Guid> entryIds, CancellationToken ct)
        {
            var ids = entryIds.Distinct().ToList();
            var validCount = await db.LedgerEntries.CountAsync(entry => ids.Contains(entry.Id)
                && entry.UserId == userId && entry.Direction == EntryDirection.Out && !entry.IsTransfer, ct);
            if (validCount != ids.Count)
                throw new BusinessRuleException("Algún gasto no existe o no se puede vincular a un viaje. Actualiza la página.");
            var existing = await db.TripEntries
                .Where(link => ids.Contains(link.LedgerEntryId))
                .ToDictionaryAsync(link => link.LedgerEntryId, ct);
            foreach (var entryId in ids)
            {
                if (existing.TryGetValue(entryId, out var link))
                    link.TripId = trip.Id;
                else
                    db.TripEntries.Add(new TripEntry { LedgerEntryId = entryId, TripId = trip.Id, CreatedAt = clock.UtcNow });
            }
        }

        private static void Apply(Trip trip, SaveTripDto dto)
        {
            var name = dto.Name?.Trim();
            if (string.IsNullOrEmpty(name))
                throw new BusinessRuleException("Indica el nombre del viaje.");
            if (name.Length > 150)
                throw new BusinessRuleException("El nombre no puede superar 150 caracteres.");
            var destination = string.IsNullOrWhiteSpace(dto.Destination) ? null : dto.Destination.Trim();
            if (destination?.Length > 150)
                throw new BusinessRuleException("El destino no puede superar 150 caracteres.");
            var notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim();
            if (notes?.Length > 500)
                throw new BusinessRuleException("Las notas no pueden superar 500 caracteres.");
            if (dto.StartDate == default || dto.EndDate == default)
                throw new BusinessRuleException("Indica las fechas de inicio y fin del viaje.");
            if (dto.EndDate < dto.StartDate)
                throw new BusinessRuleException("La fecha de regreso no puede ser anterior a la de salida.");
            trip.Name = name;
            trip.Destination = destination;
            trip.StartDate = dto.StartDate;
            trip.EndDate = dto.EndDate;
            trip.Notes = notes;
        }

        private async Task<List<TripDto>> MapAsync(Guid userId, IReadOnlyList<Trip> trips, CancellationToken ct)
        {
            var tripIds = trips.Select(trip => trip.Id).ToList();
            var links = await db.TripEntries.AsNoTracking()
                .Where(link => tripIds.Contains(link.TripId) && link.LedgerEntry!.UserId == userId)
                .Include(link => link.LedgerEntry!).ThenInclude(entry => entry.Concept)
                .ToListAsync(ct);
            var entriesByTrip = links.ToLookup(link => link.TripId, link => link.LedgerEntry!);
            return trips.Select(trip => Map(trip, entriesByTrip[trip.Id])).ToList();
        }

        private static TripDto Map(Trip trip, IEnumerable<LedgerEntry> linked)
        {
            var entries = linked.OrderBy(EntryDate).ThenBy(Description).ToList();
            var counted = entries.Where(entry => entry.Status != EntryStatus.Skipped).ToList();
            var total = counted.Sum(Amount);
            var paid = counted.Where(entry => entry.Status == EntryStatus.Paid).Sum(Amount);
            return new TripDto(
                trip.Id, trip.Name, trip.Destination, trip.StartDate, trip.EndDate, trip.Notes,
                total, paid, total - paid, entries.Count,
                entries.Select(entry => new TripEntryDto(
                    entry.Id, EntryDate(entry), Description(entry), entry.Concept?.Name ?? "",
                    Amount(entry), entry.Status)).ToList());
        }

        private static DateOnly EntryDate(LedgerEntry entry) => entry.ValueDate ?? entry.DueDate;

        private static string Description(LedgerEntry entry) =>
            string.IsNullOrWhiteSpace(entry.Description) ? entry.Concept?.Name ?? "" : entry.Description;

        private static decimal Amount(LedgerEntry entry) =>
            EntryAmount(entry.Status, entry.ActualAmount, entry.ForecastAmount);

        public static decimal EntryAmount(EntryStatus status, decimal? actualAmount, decimal forecastAmount) =>
            status == EntryStatus.Paid ? actualAmount ?? forecastAmount : forecastAmount;
    }
}
