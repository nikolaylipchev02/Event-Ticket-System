using System.Diagnostics.Metrics;

namespace BookingService.Infrastructure.Diagnostics;

public static class BookingServiceMetrics {
    public const string METER_NAME = "BookingService";

    static readonly Meter Meter = new(METER_NAME, "1.0");

    static readonly Counter<long> BookingChanges = Meter.CreateCounter<long>("booking_service_changes_total");

    static readonly Counter<long> BookingWriteFailures =
            Meter.CreateCounter<long>("booking_service_write_failures_total");

    static readonly Counter<long> BookingRejections = Meter.CreateCounter<long>("booking_service_rejections_total");
    static readonly Counter<long> OutboxPublishes = Meter.CreateCounter<long>("booking_service_outbox_publishes_total");

    static readonly Counter<long> OutboxPublishFailures =
            Meter.CreateCounter<long>("booking_service_outbox_publish_failures_total");

    static readonly Histogram<double> BookingWriteDurationMs =
            Meter.CreateHistogram<double>("booking_service_booking_write_duration_ms", "ms");

    static readonly Histogram<double> OutboxPublishDurationMs =
            Meter.CreateHistogram<double>("booking_service_outbox_publish_duration_ms", "ms");

    public static void RecordBookingChange(string operation, TimeSpan duration) {
        BookingChanges.Add(1, new KeyValuePair<string, object?>("operation", operation));
        BookingWriteDurationMs.Record(duration.TotalMilliseconds,
                new KeyValuePair<string, object?>("operation", operation));
    }

    public static void RecordBookingWriteFailures(string operation, TimeSpan duration) {
        BookingWriteFailures.Add(1, new KeyValuePair<string, object?>("operation", operation));
        BookingWriteDurationMs.Record(duration.TotalMilliseconds,
                new KeyValuePair<string, object?>("operation", operation));
    }

    public static void RecordBookingRejections(string operation, string reason) {
        BookingRejections.Add(
                1,
                new KeyValuePair<string, object?>("operation", operation),
                new KeyValuePair<string, object?>("reason", reason));
    }

    public static void RecordOutboxPublish(string result, TimeSpan duration) {
        if (result == "success") {
            OutboxPublishes.Add(1);
        } else {
            OutboxPublishFailures.Add(1);
        }

        OutboxPublishDurationMs.Record(duration.TotalMilliseconds, new KeyValuePair<string, object?>("result", result));
    }
}