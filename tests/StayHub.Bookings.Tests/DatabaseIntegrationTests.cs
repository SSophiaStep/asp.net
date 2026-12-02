using StayHub.Bookings.Bll.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using StayHub.Bookings.Bll.Dtos;
using StayHub.Bookings.Bll.Services;
using StayHub.Bookings.Dal;
using StayHub.Bookings.Domain.Exceptions;
using StayHub.Bookings.Domain.Models;

namespace StayHub.Bookings.Tests;

/// <summary>
/// Інтеграційні тести DAL/UoW проти справжньої БД з Лаб. 01 (після seed.sql).
/// Запускаються, лише якщо задано змінну оточення STAYHUB_TEST_DB, напр.:
///   $env:STAYHUB_TEST_DB="Server=localhost,1433;Database=StayHub_Booking;User Id=sa;Password=StayHub_Dev_Passw0rd!;TrustServerCertificate=True"
///   dotnet test
/// </summary>
public class DatabaseIntegrationTests
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("STAYHUB_TEST_DB");

    private static string UniqueEmail(string prefix) => $"{prefix}.{Guid.NewGuid():N}@example.com";

    [SkippableFact]
    public async Task Transaction_rolls_back_first_repository_when_second_fails()
    {
        Skip.If(ConnectionString is null, "STAYHUB_TEST_DB is not set");
        var email = UniqueEmail("rollback");

        await using (var uow = new UnitOfWork(ConnectionString!))
        {
            await uow.BeginTransactionAsync();
            try
            {
                // (1) перший репозиторій (ADO.NET) — вставка гостя
                await uow.Guests.CreateAsync(new Guest { Email = email, FullName = "Rollback Test", Country = "UA" });
                // (2) другий репозиторій (Dapper + процедура) — штучна помилка: бронювання не існує
                await uow.Bookings.ChangeStatusAsync(long.MaxValue, BookingStatus.Confirmed, "test", null, null);
                await uow.CommitAsync();
            }
            catch (NotFoundException)
            {
                await uow.RollbackAsync();
            }
        }

        await using var check = new UnitOfWork(ConnectionString!);
        Assert.Null(await check.Guests.GetByEmailAsync(email));
    }

    [SkippableFact]
    public async Task Booking_for_new_guest_on_occupied_room_is_rejected_and_guest_is_not_saved()
    {
        Skip.If(ConnectionString is null, "STAYHUB_TEST_DB is not set");
        var email = UniqueEmail("occupied");

        await using (var uow = new UnitOfWork(ConnectionString!))
        {
            var service = new BookingService(uow, TestMapper.Create(), NullLogger<BookingService>.Instance, new SystemCurrentUser());

            // номер 101 зайнятий BK-SEED-0001 з 20 по 23.12.2026
            await Assert.ThrowsAsync<BusinessConflictException>(() => service.CreateAsync(new CreateBookingDto
            {
                Guest = new CreateGuestDto { Email = email, FullName = "Occupied Test", Country = "UA" },
                CheckInDate = new DateTime(2026, 12, 21),
                CheckOutDate = new DateTime(2026, 12, 22),
                RoomIds = [101],
                AdultsCount = 1
            }));
        }

        await using var check = new UnitOfWork(ConnectionString!);
        Assert.Null(await check.Guests.GetByEmailAsync(email));
    }

    [SkippableFact]
    public async Task Special_characters_are_passed_as_parameters()
    {
        Skip.If(ConnectionString is null, "STAYHUB_TEST_DB is not set");
        var email = UniqueEmail("obrien");

        await using var uow = new UnitOfWork(ConnectionString!);
        var created = await uow.Guests.CreateAsync(new Guest { Email = email, FullName = "Sean O'Brien'; DROP TABLE dbo.Guests;--", Country = "IE" });

        var loaded = await uow.Guests.GetByIdAsync(created.Id);
        Assert.Equal("Sean O'Brien'; DROP TABLE dbo.Guests;--", loaded!.FullName);

        var search = await uow.Guests.SearchAsync("O'Brien", 1, 10);
        Assert.Contains(search.Items, g => g.Id == created.Id);

        await uow.Guests.SoftDeleteAsync(created.Id);
    }
}
