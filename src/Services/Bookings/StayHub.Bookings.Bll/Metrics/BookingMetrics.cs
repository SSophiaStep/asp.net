using System.Diagnostics;
using System.Diagnostics.Metrics;
using StayHub.Bookings.Bll.Abstractions;
using StayHub.Bookings.Bll.Dtos;
using StayHub.Bookings.Bll.Services;

namespace StayHub.Bookings.Bll.Metrics;

/// <summary>
/// Лаб. 07: бізнес-метрики сервісу бронювань (Meter "StayHub.Bookings.Api", Singleton через IMeterFactory).
/// <list type="bullet">
/// <item>bookings.created / bookings.status_changed / payments.registered — Counter, зростають лише після успіху;</item>
/// <item>bookings.operation.duration — Histogram (мс) для ВСІХ виконань, тег status = success | failure;</item>
/// <item>bookings.operations.in_flight — ObservableGauge: знімок поточного стану.</item>
/// </list>
/// Теги з низькою кардинальністю (статус, спосіб оплати, операція, результат) — без id бронювань і гостей.
/// </summary>
public sealed class BookingMetrics
{
    public const string MeterName = "StayHub.Bookings.Api";

    private readonly Counter<long> _created;
    private readonly Counter<long> _statusChanged;
    private readonly Counter<long> _payments;
    private readonly Counter<decimal> _paidAmount;
    private readonly Histogram<double> _duration;
    private long _inFlight;

    public BookingMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _created = meter.CreateCounter<long>("bookings.created", "{booking}", "Created bookings");
        _statusChanged = meter.CreateCounter<long>("bookings.status_changed", "{booking}", "Booking status transitions");
        _payments = meter.CreateCounter<long>("payments.registered", "{payment}", "Registered payments");
        _paidAmount = meter.CreateCounter<decimal>("payments.amount", "UAH", "Sum of registered payments");
        _duration = meter.CreateHistogram<double>("bookings.operation.duration", "ms", "Duration of booking operations");
        meter.CreateObservableGauge("bookings.operations.in_flight", () => Interlocked.Read(ref _inFlight),
            "{operation}", "Booking write operations in progress");
    }

    public void BookingCreated(string status, int rooms)
        => _created.Add(1, new TagList { { "booking.status", status }, { "booking.rooms", rooms > 1 ? "multi" : "single" } });

    public void StatusChanged(string status) => _statusChanged.Add(1, new TagList { { "booking.status", status } });

    public void PaymentRegistered(string method, decimal amount, bool replay)
    {
        var tags = new TagList { { "payment.method", method }, { "payment.replay", replay } };
        _payments.Add(1, tags);
        if (!replay) _paidAmount.Add(amount, tags);
    }

    /// <summary>Тривалість записується і для успішних, і для невдалих операцій (тег status).</summary>
    public async Task<T> MeasureAsync<T>(string operation, Func<Task<T>> action)
    {
        Interlocked.Increment(ref _inFlight);
        var started = Stopwatch.GetTimestamp();
        var status = "failure";
        try
        {
            var result = await action();
            status = "success";
            return result;
        }
        finally
        {
            _duration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                new TagList { { "operation", operation }, { "status", status } });
            Interlocked.Decrement(ref _inFlight);
        }
    }
}

/// <summary>Декоратор: метрики навколо BookingService (бізнес-логіка Лаб. 02 не змінюється).</summary>
public sealed class MeteredBookingService(BookingService inner, BookingMetrics metrics) : IBookingService
{
    public Task<BookingDto> GetByIdAsync(long id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);
    public Task<PagedResultDto<BookingSummaryDto>> GetPagedAsync(BookingListQuery query, CancellationToken ct = default) => inner.GetPagedAsync(query, ct);
    public Task<IReadOnlyList<BookingStatusChangeDto>> GetHistoryAsync(long id, CancellationToken ct = default) => inner.GetHistoryAsync(id, ct);

    public async Task<BookingDto> CreateAsync(CreateBookingDto input, CancellationToken ct = default)
    {
        var booking = await metrics.MeasureAsync("create", () => inner.CreateAsync(input, ct));
        metrics.BookingCreated(booking.Status, booking.Rooms.Count);
        return booking;
    }

    public Task<BookingDto> UpdateAsync(long id, UpdateBookingDto input, string? expectedRowVersion, CancellationToken ct = default)
        => ChangeAsync("update", () => inner.UpdateAsync(id, input, expectedRowVersion, ct));

    public Task<BookingDto> ConfirmAsync(long id, string? expectedRowVersion, CancellationToken ct = default)
        => ChangeAsync("confirm", () => inner.ConfirmAsync(id, expectedRowVersion, ct));

    public Task<BookingDto> CancelAsync(long id, string? reason, string? expectedRowVersion, CancellationToken ct = default)
        => ChangeAsync("cancel", () => inner.CancelAsync(id, reason, expectedRowVersion, ct));

    public Task<BookingDto> CheckInAsync(long id, string? expectedRowVersion, CancellationToken ct = default)
        => ChangeAsync("check_in", () => inner.CheckInAsync(id, expectedRowVersion, ct));

    public Task<BookingDto> CheckOutAsync(long id, string? expectedRowVersion, CancellationToken ct = default)
        => ChangeAsync("check_out", () => inner.CheckOutAsync(id, expectedRowVersion, ct));

    public Task DeleteAsync(long id, CancellationToken ct = default)
        => metrics.MeasureAsync("delete", async () => { await inner.DeleteAsync(id, ct); return true; });

    private async Task<BookingDto> ChangeAsync(string operation, Func<Task<BookingDto>> action)
    {
        var booking = await metrics.MeasureAsync(operation, action);
        metrics.StatusChanged(booking.Status);
        return booking;
    }
}

/// <summary>Декоратор: метрики платежів навколо PaymentService.</summary>
public sealed class MeteredPaymentService(PaymentService inner, BookingMetrics metrics) : IPaymentService
{
    public Task<IReadOnlyList<PaymentDto>> GetByBookingAsync(long bookingId, CancellationToken ct = default)
        => inner.GetByBookingAsync(bookingId, ct);

    public async Task<PaymentResultDto> PayAsync(long bookingId, CreatePaymentDto input, string? idempotencyKey, CancellationToken ct = default)
    {
        var result = await metrics.MeasureAsync("pay", () => inner.PayAsync(bookingId, input, idempotencyKey, ct));
        metrics.PaymentRegistered(input.Method, input.Amount, result.IsReplay);
        if (!result.IsReplay) metrics.StatusChanged(result.BookingStatus);
        return result;
    }
}
