using System.Diagnostics;
using MessagingContracts;
using System.Text.Json;
using BookingService.Application;
using BookingService.Domain.Entities;
using BookingService.Infrastructure.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using SharedContracts;

namespace BookingService.Infrastructure;

public class BookingRepository : IBookingRepository {
    readonly BookingServiceDbContext _bookingServiceDbContext;
    readonly ILogger<BookingRepository> _logger;

    public BookingRepository(
            BookingServiceDbContext bookingServiceDbContext,
            ILogger<BookingRepository> logger
    ) {
        _bookingServiceDbContext = bookingServiceDbContext;
        _logger = logger;
    }

    public async Task<List<Booking>> GetBookings(Guid userId, CancellationToken cancellationToken) {
        return await _bookingServiceDbContext.Bookings
                .AsNoTracking()
                .Where(b => b.UserId == userId)
                .ToListAsync(cancellationToken);
    }

    public async Task<BookingIdempotencyRecord?> GetSpecificBookingRecord(Guid userId, string idempotencyKey,
            CancellationToken cancellationToken) {
        return await _bookingServiceDbContext.BookingIdempotencyRecords
                .AsNoTracking()
                .Where(record => record.UserId == userId && record.IdempotencyKey == idempotencyKey)
                .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<Guid> Book(Booking booking, Guid userId, string idempotencyKey,
            CancellationToken cancellationToken) {
        await using IDbContextTransaction transaction =
                await _bookingServiceDbContext.Database.BeginTransactionAsync(cancellationToken);

        TicketInventory? ticketInventory;

        try {
            ticketInventory = await _bookingServiceDbContext.TicketsInventory
                    .FromSql($"""SELECT * FROM "tickets_inventory" WHERE "EventId" = {booking.EventId} FOR UPDATE""")
                    .SingleOrDefaultAsync(cancellationToken);
        } catch (Exception e) {
            _logger.LogError(
                    e,
                    "Failed to load ticket inventory for booking. UserId={UserId} EventId={EventId}",
                    userId,
                    booking.EventId
            );

            await transaction.RollbackAsync(cancellationToken);
            BookingServiceMetrics.RecordBookingRejections("book", "ticket_inventory_failed_to_load");
            throw;
        }

        if (ticketInventory is null) {
            _logger.LogError(
                    "Booking failed because ticket inventory was missing. UserId={UserId} EventId={EventId}",
                    userId,
                    booking.EventId
            );

            await transaction.RollbackAsync(cancellationToken);
            BookingServiceMetrics.RecordBookingRejections("book", "ticket_inventory_missing");
            throw new KeyNotFoundException("Event inventory not found");
        }

        if (ticketInventory.RemainingTickets <= 0) {
            _logger.LogWarning(
                    "Booking rejected because the event is sold out. UserId={UserId} EventId={EventId}",
                    userId,
                    booking.EventId
            );

            await transaction.RollbackAsync(cancellationToken);
            BookingServiceMetrics.RecordBookingRejections("book", "no_remaining_tickets");
            throw new InvalidOperationException("No tickets available");
        }

        ticketInventory.RemainingTickets--;

        _bookingServiceDbContext.Bookings.Add(booking);

        _bookingServiceDbContext.BookingIdempotencyRecords.Add(new BookingIdempotencyRecord {
                Id = Guid.NewGuid(),
                UserId = userId,
                IdempotencyKey = idempotencyKey,
                EventId = booking.EventId,
                BookingId = booking.Id,
                CreatedAt = DateTime.UtcNow
        });

        BookingCreatedIntegrationEvent integrationEvent = new(
                Guid.NewGuid(),
                booking.Id,
                userId,
                booking.EventId,
                DateTime.UtcNow
        );

        _bookingServiceDbContext.OutboxMessages.Add(new OutboxMessage {
                Id = integrationEvent.MessageId,
                Topic = KafkaTopics.BookingCreated,
                MessageType = nameof(BookingCreatedIntegrationEvent),
                Payload = JsonSerializer.Serialize(integrationEvent, SharedJsonOptions.Web),
                MessageKey = booking.Id.ToString(),
                OccurredAt = integrationEvent.OccurredAt,
                RetryCount = 0
        });

        Stopwatch stopwatch = Stopwatch.StartNew();

        try {
            await _bookingServiceDbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            BookingServiceMetrics.RecordBookingChange("book", stopwatch.Elapsed);

            return booking.Id;
        } catch (DbUpdateException e) when (IsUniqueViolation(e)) {
            await transaction.RollbackAsync(cancellationToken);

            BookingIdempotencyRecord? existingBookingRecord =
                    await GetSpecificBookingRecord(userId, idempotencyKey, cancellationToken);

            if (existingBookingRecord is null) {
                throw;
            }

            if (existingBookingRecord.EventId != booking.EventId) {
                BookingServiceMetrics.RecordBookingRejections("book", "idempotency_key_already_used");
                throw new InvalidOperationException("Idempotency key was already used for a different event");
            }

            return existingBookingRecord.BookingId;
        } catch (Exception e) {
            await transaction.RollbackAsync(cancellationToken);
            BookingServiceMetrics.RecordBookingWriteFailures("book", stopwatch.Elapsed);

            _logger.LogError(
                    e,
                    "Booking failed for UserId={UserId} BookingId={BookingId}",
                    userId,
                    booking.Id);

            throw;
        } finally {
            stopwatch.Stop();
        }
    }

    public async Task CancelBooking(Guid userId, Guid bookingId, CancellationToken cancellationToken) {
        await using IDbContextTransaction transaction =
                await _bookingServiceDbContext.Database.BeginTransactionAsync(cancellationToken);

        Booking? booking = await _bookingServiceDbContext.Bookings
                .FromSql($"""SELECT * FROM "bookings" WHERE "Id" = {bookingId} AND "UserId" = {userId} FOR UPDATE """)
                .SingleOrDefaultAsync(cancellationToken);

        if (booking is null) {
            BookingServiceMetrics.RecordBookingRejections("cancel", "booking_not_found");
            throw new KeyNotFoundException("Booking not found");
        }

        if (booking.Status == BookingStatus.Cancelled) {
            BookingServiceMetrics.RecordBookingRejections("cancel", "booking_already_cancelled");
            throw new InvalidOperationException("Booking is already cancelled");
        }

        TicketInventory? ticketInventory = await _bookingServiceDbContext.TicketsInventory
                .FromSql($"""SELECT * FROM "tickets_inventory" WHERE "EventId" = {booking.EventId} FOR UPDATE""")
                .SingleOrDefaultAsync(cancellationToken);

        if (ticketInventory is null) {
            BookingServiceMetrics.RecordBookingRejections("cancel", "event_inventory_not_found");
            throw new KeyNotFoundException("Event inventory not found");
        }

        booking.Status = BookingStatus.Cancelled;
        booking.CancelledAt = DateTime.UtcNow;

        ticketInventory.RemainingTickets++;

        BookingCancelledIntegrationEvent integrationEvent = new(
                Guid.NewGuid(),
                booking.Id,
                userId,
                booking.EventId,
                DateTime.UtcNow
        );

        _bookingServiceDbContext.OutboxMessages.Add(new OutboxMessage {
                Id = integrationEvent.MessageId,
                Topic = KafkaTopics.BookingCancelled,
                MessageType = nameof(BookingCancelledIntegrationEvent),
                Payload = JsonSerializer.Serialize(integrationEvent, SharedJsonOptions.Web),
                MessageKey = booking.Id.ToString(),
                OccurredAt = integrationEvent.OccurredAt,
                RetryCount = 0
        });

        Stopwatch stopwatch = Stopwatch.StartNew();

        try {
            await _bookingServiceDbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            BookingServiceMetrics.RecordBookingChange("cancel", stopwatch.Elapsed);
        } catch (Exception e) {
            await transaction.RollbackAsync(cancellationToken);
            BookingServiceMetrics.RecordBookingWriteFailures("cancel", stopwatch.Elapsed);

            _logger.LogError(
                    e,
                    "Cancel booking failed for UserId={UserId} BookingId={BookingId}",
                    userId,
                    bookingId);

            throw;
        } finally {
            stopwatch.Stop();
        }
    }

    static bool IsUniqueViolation(DbUpdateException e) {
        return e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
    }
}