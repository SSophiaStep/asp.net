using AutoMapper;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StayHub.Bookings.Bll.Mapping;
using StayHub.Bookings.Dal.Abstractions;

namespace StayHub.Bookings.Tests;

internal static class TestMapper
{
    public static readonly MapperConfiguration Configuration =
        new(cfg => cfg.AddProfile<BookingProfile>(), NullLoggerFactory.Instance);

    public static IMapper Create() => Configuration.CreateMapper();
}

/// <summary>Мок Unit of Work з окремими моками репозиторіїв.</summary>
internal sealed class UowMock
{
    public Mock<IUnitOfWork> Uow { get; } = new(MockBehavior.Loose);
    public Mock<IGuestRepository> Guests { get; } = new();
    public Mock<IRoomRepository> Rooms { get; } = new();
    public Mock<IBookingRepository> Bookings { get; } = new();
    public Mock<IPaymentRepository> Payments { get; } = new();

    public UowMock()
    {
        Uow.SetupGet(u => u.Guests).Returns(Guests.Object);
        Uow.SetupGet(u => u.Rooms).Returns(Rooms.Object);
        Uow.SetupGet(u => u.Bookings).Returns(Bookings.Object);
        Uow.SetupGet(u => u.Payments).Returns(Payments.Object);
    }

    public IUnitOfWork Object => Uow.Object;
}
