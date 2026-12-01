using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StayHub.Bookings.Bll.Dtos;
using StayHub.Bookings.Bll.Services;
using StayHub.Bookings.Domain.Exceptions;
using StayHub.Bookings.Domain.Models;

namespace StayHub.Bookings.Tests;

public class PaymentServiceTests
{
    private readonly UowMock _db = new();
    private readonly PaymentService _service;

    public PaymentServiceTests()
    {
        _service = new PaymentService(_db.Object, TestMapper.Create(), NullLogger<PaymentService>.Instance);

        var booking = new Booking { Id = 1, Status = BookingStatus.Confirmed, TotalAmount = 5400, Currency = "UAH" };
        _db.Bookings.Setup(r => r.GetForUpdateAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(booking);
        _db.Bookings.Setup(r => r.GetByIdAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(booking);
        _db.Payments.Setup(r => r.GetPaidAmountAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(2000m);
        _db.Payments.Setup(r => r.AddAsync(It.IsAny<Payment>(), It.IsAny<CancellationToken>())).ReturnsAsync(77);
        _db.Payments.Setup(r => r.GetByBookingAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Payment { Id = 77, BookingId = 1, Amount = 3400, Method = PaymentMethod.Card }]);
    }

    [Fact]
    public async Task Full_payment_sets_Paid_in_same_transaction()
    {
        await _service.PayAsync(1, new CreatePaymentDto { Amount = 3400, Method = "Card" }, "key-1");

        _db.Payments.Verify(r => r.AddAsync(It.Is<Payment>(p => p.ExternalTransactionId == "key-1"),
            It.IsAny<CancellationToken>()), Times.Once);
        _db.Bookings.Verify(r => r.ChangeStatusAsync(1, BookingStatus.Paid, "payment", "Fully paid", null,
            It.IsAny<CancellationToken>()), Times.Once);
        _db.Uow.Verify(u => u.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Partial_payment_keeps_status()
    {
        await _service.PayAsync(1, new CreatePaymentDto { Amount = 1000, Method = "Cash" }, null);

        _db.Bookings.Verify(r => r.ChangeStatusAsync(It.IsAny<long>(), It.IsAny<string>(), It.IsAny<string?>(),
            It.IsAny<string?>(), It.IsAny<byte[]?>(), It.IsAny<CancellationToken>()), Times.Never);
        _db.Uow.Verify(u => u.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Overpayment_throws_BusinessConflict_and_rolls_back()
    {
        await Assert.ThrowsAsync<BusinessConflictException>(() =>
            _service.PayAsync(1, new CreatePaymentDto { Amount = 9999, Method = "Card" }, null));

        _db.Payments.Verify(r => r.AddAsync(It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Never);
        _db.Uow.Verify(u => u.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Failure_in_second_repository_rolls_back_payment()
    {
        _db.Bookings.Setup(r => r.ChangeStatusAsync(1, BookingStatus.Paid, It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BusinessConflictException("Booking is not fully paid"));

        await Assert.ThrowsAsync<BusinessConflictException>(() =>
            _service.PayAsync(1, new CreatePaymentDto { Amount = 3400, Method = "Card" }, null));

        _db.Payments.Verify(r => r.AddAsync(It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Once);
        _db.Uow.Verify(u => u.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        _db.Uow.Verify(u => u.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Repeated_idempotency_key_returns_existing_payment_without_charging()
    {
        _db.Payments.Setup(r => r.GetByExternalIdAsync("key-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Payment { Id = 77, BookingId = 1, Amount = 3400, Method = "Card", ExternalTransactionId = "key-1" });

        var result = await _service.PayAsync(1, new CreatePaymentDto { Amount = 3400, Method = "Card" }, "key-1");

        Assert.True(result.IsReplay);
        Assert.Equal(77, result.Payment.Id);
        _db.Payments.Verify(r => r.AddAsync(It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Never);
        _db.Uow.Verify(u => u.BeginTransactionAsync(It.IsAny<System.Data.IsolationLevel>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Payment_for_pending_booking_throws_BusinessConflict()
    {
        _db.Bookings.Setup(r => r.GetForUpdateAsync(2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Booking { Id = 2, Status = BookingStatus.Pending, TotalAmount = 100 });

        await Assert.ThrowsAsync<BusinessConflictException>(() =>
            _service.PayAsync(2, new CreatePaymentDto { Amount = 50, Method = "Card" }, null));
    }
}
