using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using StayHub.Security;

namespace StayHub.Payments.Api.Controllers;

public enum PaymentStatus { Processed, Refunded }

public sealed record Payment(Guid Id, int BookingId, decimal Amount, string Currency, PaymentStatus Status,
    DateTime ProcessedAt, string ProcessedBy, DateTime? RefundedAt = null, string? RefundReason = null);

public sealed record ProcessPaymentRequest([Range(1, int.MaxValue)] int BookingId, [Range(0.01, 1_000_000)] decimal Amount,
    [StringLength(3, MinimumLength = 3)] string Currency = "UAH");

public sealed record RefundPaymentRequest([Required] Guid PaymentId, [StringLength(200)] string? Reason);

/// <summary>Сховище-заглушка (in-memory) замість платіжного провайдера.</summary>
public sealed class PaymentStore
{
    public ConcurrentDictionary<Guid, Payment> Payments { get; } = new();
}

/// <summary>
/// Payments Service (таблиця 3.3.3): GET /payments, POST /payments/process, POST /payments/refund.
/// Permissions payments:* є лише в ролі admin — manager / user / guest отримують 403.
/// </summary>
[ApiController]
[Route("api/payments")]
[Produces("application/json")]
public sealed class PaymentsController(PaymentStore store, ILogger<PaymentsController> logger) : ControllerBase
{
    /// <summary>Список платежів.</summary>
    [HttpGet]
    [RequirePermission(Permissions.PaymentsRead)]
    [ProducesResponseType<IEnumerable<Payment>>(StatusCodes.Status200OK)]
    public IActionResult GetAll([FromQuery] int? bookingId) =>
        Ok(store.Payments.Values.Where(p => bookingId is null || p.BookingId == bookingId).OrderByDescending(p => p.ProcessedAt));

    /// <summary>Провести платіж за бронювання.</summary>
    [HttpPost("process")]
    [RequirePermission(Permissions.PaymentsProcess)]
    [ProducesResponseType<Payment>(StatusCodes.Status201Created)]
    public IActionResult Process(ProcessPaymentRequest request)
    {
        var payment = new Payment(Guid.NewGuid(), request.BookingId, request.Amount, request.Currency.ToUpperInvariant(),
            PaymentStatus.Processed, DateTime.UtcNow, CurrentUser);
        store.Payments[payment.Id] = payment;
        logger.LogInformation("Payment {PaymentId} for booking {BookingId} processed by {User}: {Amount} {Currency}",
            payment.Id, payment.BookingId, CurrentUser, payment.Amount, payment.Currency);
        return Created($"/api/payments?bookingId={payment.BookingId}", payment);
    }

    /// <summary>Повернути кошти за платежем.</summary>
    [HttpPost("refund")]
    [RequirePermission(Permissions.PaymentsRefund)]
    [ProducesResponseType<Payment>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public IActionResult Refund(RefundPaymentRequest request)
    {
        if (!store.Payments.TryGetValue(request.PaymentId, out var payment))
            return Problem(statusCode: 404, title: "Payment not found", detail: $"Payment '{request.PaymentId}' does not exist.");
        if (payment.Status == PaymentStatus.Refunded)
            return Problem(statusCode: 409, title: "Payment already refunded");

        var refunded = payment with { Status = PaymentStatus.Refunded, RefundedAt = DateTime.UtcNow, RefundReason = request.Reason };
        store.Payments[payment.Id] = refunded;
        logger.LogInformation("Payment {PaymentId} refunded by {User}", payment.Id, CurrentUser);
        return Ok(refunded);
    }

    private string CurrentUser =>
        User.FindFirstValue("preferred_username") ?? User.FindFirstValue("username") ?? User.FindFirstValue("sub")
        ?? User.FindFirstValue("client_id") ?? "unknown";
}
