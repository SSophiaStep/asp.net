using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StayHub.Security;
using StayHub.Bookings.Bll.Abstractions;
using StayHub.Bookings.Bll.Dtos;

namespace StayHub.Bookings.Api.Controllers;

/// <summary>
/// Бронювання (orders-api, таблиця 3.3.1): кожен endpoint — [RequirePermission]. Контролер — тонкий адаптер: без SQL і без бізнес-правил;
/// помилки перетворює на ProblemDetails глобальний DomainExceptionHandler.
/// </summary>
[ApiController]
[Route("api/bookings")]
[Authorize]
[Produces("application/json")]
public class BookingsController(IBookingService bookings, IPaymentService payments) : ControllerBase
{
    /// <summary>Список бронювань з фільтрами та пагінацією.</summary>
    [HttpGet]
    [RequirePermission(Permissions.OrdersRead)]
    [ProducesResponseType<PagedResultDto<BookingSummaryDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResultDto<BookingSummaryDto>>> GetAll(
        [FromQuery] BookingListQuery query, CancellationToken ct)
        => Ok(await bookings.GetPagedAsync(query, ct));

    /// <summary>Бронювання з деталями (1:1), номерами (M:N, знімок цін) і сумою оплат.</summary>
    [HttpGet("{id:long}")]
    [RequirePermission(Permissions.OrdersRead)]
    [ProducesResponseType<BookingDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BookingDto>> GetById(long id, CancellationToken ct)
        => Ok(await bookings.GetByIdAsync(id, ct));

    /// <summary>Історія переходів статусів.</summary>
    [HttpGet("{id:long}/history")]
    [RequirePermission(Permissions.OrdersRead)]
    [ProducesResponseType<IReadOnlyList<BookingStatusChangeDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<BookingStatusChangeDto>>> GetHistory(long id, CancellationToken ct)
        => Ok(await bookings.GetHistoryAsync(id, ct));

    /// <summary>
    /// Створити бронювання. ТРАНЗАКЦІЯ: знайти/створити гостя + створити бронювання.
    /// Якщо номер зайнятий — 409, і новий гість теж не зберігається.
    /// </summary>
    [HttpPost]
    [RequirePermission(Permissions.OrdersCreate)]
    [ProducesResponseType<BookingDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BookingDto>> Create(CreateBookingDto input, CancellationToken ct)
    {
        var created = await bookings.CreateAsync(input, ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    /// <summary>Оновити деталі бронювання (Pending / Confirmed): кількість гостей, побажання, контакт. If-Match — RowVersion.</summary>
    [HttpPut("{id:long}")]
    [RequirePermission(Permissions.OrdersUpdate)]
    [ProducesResponseType<BookingDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BookingDto>> Update(long id, UpdateBookingDto input,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken ct)
        => Ok(await bookings.UpdateAsync(id, input, ifMatch, ct));

    /// <summary>
    /// Підтвердити (approve): Pending → Confirmed. Повторне підтвердження — 409.
    /// Необов'язковий заголовок If-Match: RowVersion з GET — захист від конкурентної зміни.
    /// </summary>
    [HttpPost("{id:long}/confirm")]
    [RequirePermission(Permissions.OrdersApprove)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Confirm(long id, [FromHeader(Name = "If-Match")] string? ifMatch,
        CancellationToken ct)
    {
        await bookings.ConfirmAsync(id, ifMatch, ct);
        return NoContent();
    }

    /// <summary>Скасувати (лише до оплати): Pending/Confirmed → Cancelled.</summary>
    [HttpPost("{id:long}/cancel")]
    [RequirePermission(Permissions.OrdersUpdate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Cancel(long id, [FromBody] ChangeStatusDto? input,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken ct)
    {
        await bookings.CancelAsync(id, input?.Reason, ifMatch, ct);
        return NoContent();
    }

    /// <summary>Заселити: Paid → CheckedIn. Неоплачене бронювання — 409.</summary>
    [HttpPost("{id:long}/check-in")]
    [RequirePermission(Permissions.OrdersUpdate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CheckIn(long id, [FromHeader(Name = "If-Match")] string? ifMatch,
        CancellationToken ct)
    {
        await bookings.CheckInAsync(id, ifMatch, ct);
        return NoContent();
    }

    /// <summary>Виселити: CheckedIn → CheckedOut.</summary>
    [HttpPost("{id:long}/check-out")]
    [RequirePermission(Permissions.OrdersUpdate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CheckOut(long id, [FromHeader(Name = "If-Match")] string? ifMatch,
        CancellationToken ct)
    {
        await bookings.CheckOutAsync(id, ifMatch, ct);
        return NoContent();
    }

    /// <summary>М'яке видалення (лише Cancelled або CheckedOut).</summary>
    [HttpDelete("{id:long}")]
    [RequirePermission(Permissions.OrdersDelete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await bookings.DeleteAsync(id, ct);
        return NoContent();
    }

    /// <summary>Платежі за бронюванням.</summary>
    [HttpGet("{id:long}/payments")]
    [RequirePermission(Permissions.OrdersRead)]
    [ProducesResponseType<IReadOnlyList<PaymentDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<PaymentDto>>> GetPayments(long id, CancellationToken ct)
        => Ok(await payments.GetByBookingAsync(id, ct));

    /// <summary>
    /// Оплатити (лише Confirmed). ТРАНЗАКЦІЯ: платіж + автоматичний перехід у Paid за повної оплати.
    /// Заголовок Idempotency-Key захищає від подвійного списання при повторі запиту.
    /// </summary>
    [HttpPost("{id:long}/payments")]
    [RequirePermission(Permissions.OrdersUpdate)]
    [ProducesResponseType<PaymentResultDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<PaymentResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<PaymentResultDto>> Pay(long id, CreatePaymentDto input,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken ct)
    {
        var result = await payments.PayAsync(id, input, idempotencyKey, ct);
        return result.IsReplay
            ? Ok(result)                                                   // повтор — нічого не створено
            : CreatedAtAction(nameof(GetPayments), new { id }, result);
    }
}
