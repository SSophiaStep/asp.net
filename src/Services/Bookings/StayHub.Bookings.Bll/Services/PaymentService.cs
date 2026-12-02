using System.Data;
using AutoMapper;
using Microsoft.Extensions.Logging;
using StayHub.Bookings.Bll.Abstractions;
using StayHub.Bookings.Bll.Dtos;
using StayHub.Bookings.Dal.Abstractions;
using StayHub.Bookings.Domain.Exceptions;
using StayHub.Bookings.Domain.Models;

namespace StayHub.Bookings.Bll.Services;

public sealed class PaymentService(IUnitOfWork uow, IMapper mapper, ILogger<PaymentService> logger) : IPaymentService
{
    public async Task<IReadOnlyList<PaymentDto>> GetByBookingAsync(long bookingId, CancellationToken ct = default)
    {
        _ = await uow.Bookings.GetByIdAsync(bookingId, ct) ?? throw new NotFoundException($"Booking {bookingId} not found");
        return mapper.Map<List<PaymentDto>>(await uow.Payments.GetByBookingAsync(bookingId, ct));
    }

    /// <summary>
    /// ТРАНЗАКЦІЯ через 2 репозиторії: Payments (INSERT) → Bookings (usp_Booking_ChangeStatus → Paid).
    /// <list type="bullet">
    /// <item>Песимістичне блокування: рядок бронювання береться з UPDLOCK — дві паралельні оплати
    /// одного бронювання виконуються послідовно, переплата неможлива.</item>
    /// <item>Ідемпотентність: Idempotency-Key зберігається як ExternalTransactionId (UNIQUE) —
    /// повторний запит повертає вже створений платіж, а не списує вдруге.</item>
    /// </list>
    /// </summary>
    public async Task<PaymentResultDto> PayAsync(long bookingId, CreatePaymentDto input, string? idempotencyKey,
        CancellationToken ct = default)
    {
        using var activity = Telemetry.Source.StartActivity("Payment.Register");
        activity?.SetTag("booking.id", bookingId);
        activity?.SetTag("payment.idempotent", idempotencyKey is not null);

        if (idempotencyKey is { Length: > 100 })
            throw new ValidationException("Idempotency-Key", "Idempotency-Key must be at most 100 characters");

        if (!string.IsNullOrWhiteSpace(idempotencyKey)
            && await uow.Payments.GetByExternalIdAsync(idempotencyKey, ct) is { } replay)
        {
            if (replay.BookingId != bookingId)
                throw new BusinessConflictException("Idempotency-Key was already used for another booking");

            logger.LogInformation("Payment {PaymentId} replayed by idempotency key", replay.Id);
            return await BuildResultAsync(replay, isReplay: true, ct);
        }

        Payment payment;
        await uow.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            var booking = await uow.Bookings.GetForUpdateAsync(bookingId, ct)
                          ?? throw new NotFoundException($"Booking {bookingId} not found");

            if (booking.Status != BookingStatus.Confirmed)
                throw new BusinessConflictException(
                    $"Payment is allowed only for Confirmed booking (current: {booking.Status})");

            var paid = await uow.Payments.GetPaidAmountAsync(bookingId, ct);
            var due = booking.TotalAmount - paid;
            if (input.Amount > due)
                throw new BusinessConflictException($"Payment exceeds amount due ({due:0.00} {booking.Currency})");

            // (1) перший репозиторій — платіж
            payment = new Payment
            {
                BookingId = bookingId,
                Amount = input.Amount,
                Method = input.Method,
                ExternalTransactionId = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey,
                CreatedBy = "api"
            };
            payment.Id = await uow.Payments.AddAsync(payment, ct);

            // (2) другий репозиторій — статус. Помилка тут відкотить і платіж.
            if (paid + input.Amount == booking.TotalAmount)
                await uow.Bookings.ChangeStatusAsync(bookingId, BookingStatus.Paid, "payment", "Fully paid", null, ct);

            await uow.CommitAsync(ct);
        }
        catch
        {
            await uow.RollbackAsync(ct);
            throw;
        }

        logger.LogInformation("Payment {PaymentId} of {Amount} registered for booking {BookingId}",
            payment.Id, input.Amount, bookingId);

        var saved = (await uow.Payments.GetByBookingAsync(bookingId, ct)).First(p => p.Id == payment.Id);
        return await BuildResultAsync(saved, isReplay: false, ct);
    }

    private async Task<PaymentResultDto> BuildResultAsync(Payment payment, bool isReplay, CancellationToken ct)
    {
        var booking = await uow.Bookings.GetByIdAsync(payment.BookingId, ct)
                      ?? throw new NotFoundException($"Booking {payment.BookingId} not found");
        var paid = await uow.Payments.GetPaidAmountAsync(payment.BookingId, ct);

        return new PaymentResultDto
        {
            Payment = mapper.Map<PaymentDto>(payment),
            BookingStatus = booking.Status,
            PaidAmount = paid,
            AmountDue = booking.TotalAmount - paid,
            IsReplay = isReplay
        };
    }
}
