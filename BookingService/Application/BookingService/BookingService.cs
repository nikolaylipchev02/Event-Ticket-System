using BookingService.Domain.Entities;

namespace BookingService.Application;

public class BookingService : IBookingService {
    readonly IBookingRepository _bookingRepository;
    readonly IEventApiClient _eventApiClient;
    readonly ILogger<BookingService> _logger;

    public BookingService(
            IBookingRepository bookingRepository,
            IEventApiClient eventApiClient,
            ILogger<BookingService> logger
    ) {
        _bookingRepository = bookingRepository;
        _eventApiClient = eventApiClient;
        _logger = logger;
    }

    public async Task<Guid> Book(Guid userId, Guid eventId, string idempotencyKey,
            CancellationToken cancellationToken) {
        BookingIdempotencyRecord? existingBookingRecord =
                await _bookingRepository.GetSpecificBookingRecord(userId, idempotencyKey, cancellationToken);

        if (existingBookingRecord is not null) {
            if (existingBookingRecord.EventId == eventId) {
                return existingBookingRecord.BookingId;
            }

            _logger.LogWarning(
                    "Rejected booking because idempotency key was reused for a different event. UserId={UserId} IdempotencyKey={IdempotencyKey} ExistingEventId={ExistingEventId} RequestedEventId={RequestedEventId}",
                    userId,
                    idempotencyKey,
                    existingBookingRecord.EventId,
                    eventId
            );
            throw new InvalidOperationException("Idempotency key was already used for a different event");
        }

        try {
            if (!await _eventApiClient.EventExists(eventId, cancellationToken)) {
                throw new KeyNotFoundException("Event not found");
            }
        } catch (HttpRequestException e) {
            _logger.LogError(e,
                    "Failed to reach EventService while creating booking. UserId={UserId} EventId={EventId}",
                    userId,
                    eventId
            );

            throw;
        } catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested) {
            _logger.LogError(e,
                    "EventService request timed out while creating booking. UserId={UserId} EventId={EventId}",
                    userId,
                    eventId
            );

            throw;
        }

        Booking booking = new() {
                Id = Guid.NewGuid(),
                UserId = userId,
                EventId = eventId,
                Status = BookingStatus.Booked,
                BookedAt = DateTime.UtcNow
        };

        return await _bookingRepository.Book(booking, userId, idempotencyKey, cancellationToken);
    }
}