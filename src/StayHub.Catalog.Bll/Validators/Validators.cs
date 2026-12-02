using FluentValidation;
using StayHub.Catalog.Bll.Dtos;
using StayHub.Catalog.Domain.Entities;

namespace StayHub.Catalog.Bll.Validators;

// FluentValidation — складніші правила (формати, діапазони, залежності між полями).
// Прості Required/StringLength — на DTO через DataAnnotations, тут не дублюються.
// Валідатори викликаються ЯВНО в контролерах (автоматична інтеграція FluentValidation.AspNetCore застаріла).

public class HotelDetailInputDtoValidator : AbstractValidator<HotelDetailInputDto>
{
    public HotelDetailInputDtoValidator()
    {
        RuleFor(x => x.CheckInTime).InclusiveBetween(TimeSpan.Zero, new TimeSpan(23, 59, 59))
            .WithMessage("CheckInTime must be a time of day (00:00–23:59)");
        RuleFor(x => x.CheckOutTime).InclusiveBetween(TimeSpan.Zero, new TimeSpan(23, 59, 59))
            .WithMessage("CheckOutTime must be a time of day (00:00–23:59)");
        RuleFor(x => x.Latitude).InclusiveBetween(-90m, 90m).When(x => x.Latitude is not null);
        RuleFor(x => x.Longitude).InclusiveBetween(-180m, 180m).When(x => x.Longitude is not null);
        RuleFor(x => x).Must(x => (x.Latitude is null) == (x.Longitude is null))
            .WithName("Coordinates").WithMessage("Latitude and Longitude must be specified together");
    }
}

public class CreateHotelDtoValidator : AbstractValidator<CreateHotelDto>
{
    public CreateHotelDtoValidator()
    {
        RuleFor(x => x.Name).Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("Name must not be blank");
        RuleFor(x => x.Slug).Matches("^[a-z0-9]+(-[a-z0-9]+)*$")
            .WithMessage("Slug must contain lowercase latin letters, digits and single hyphens, e.g. lviv-old-town-inn");
        RuleFor(x => x.Detail!).SetValidator(new HotelDetailInputDtoValidator()).When(x => x.Detail is not null);
    }
}

public class UpdateHotelDtoValidator : AbstractValidator<UpdateHotelDto>
{
    public UpdateHotelDtoValidator() => Include(new CreateHotelDtoValidator());
}

public class CreateRoomTypeDtoValidator : AbstractValidator<CreateRoomTypeDto>
{
    public CreateRoomTypeDtoValidator()
    {
        RuleFor(x => x.Name).Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("Name must not be blank");
        RuleFor(x => x.BasePrice).GreaterThan(0).LessThanOrEqualTo(1_000_000).PrecisionScale(18, 2, true);
        RuleFor(x => x.AreaSqm).GreaterThan(0).LessThan(10_000).When(x => x.AreaSqm is not null);
        RuleFor(x => x.BedType).Must(b => RoomType.BedTypes.Contains(b))
            .WithMessage($"BedType must be one of: {string.Join(", ", RoomType.BedTypes)}");
    }
}

public class ChangePriceDtoValidator : AbstractValidator<ChangePriceDto>
{
    public ChangePriceDtoValidator()
        => RuleFor(x => x.NewPrice).GreaterThan(0).LessThanOrEqualTo(1_000_000).PrecisionScale(18, 2, true);
}

public class AddAmenityDtoValidator : AbstractValidator<AddAmenityDto>
{
    public AddAmenityDtoValidator()
    {
        RuleFor(x => x.ExtraCharge).Null().When(x => x.IsComplimentary)
            .WithMessage("Complimentary amenity cannot have an ExtraCharge");
        RuleFor(x => x.ExtraCharge).NotNull().GreaterThan(0).When(x => !x.IsComplimentary)
            .WithMessage("Paid amenity requires a positive ExtraCharge");
    }
}

public class HotelQueryValidator : AbstractValidator<HotelQuery>
{
    public static readonly string[] SortFields = ["name", "stars", "rating", "city", "created"];

    public HotelQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
        RuleFor(x => x.MinStars).InclusiveBetween((byte)1, (byte)5).When(x => x.MinStars is not null);
        RuleFor(x => x.MinRating).InclusiveBetween(1m, 5m).When(x => x.MinRating is not null);
        RuleFor(x => x.SortBy).Must(s => SortFields.Contains(s.ToLowerInvariant()))
            .WithMessage($"SortBy must be one of: {string.Join(", ", SortFields)}");
        RuleFor(x => x.SortDir).Must(s => s.ToLowerInvariant() is "asc" or "desc").WithMessage("SortDir must be asc or desc");
    }
}

public class RoomTypeQueryValidator : AbstractValidator<RoomTypeQuery>
{
    public static readonly string[] SortFields = ["price", "capacity", "name", "area"];

    public RoomTypeQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
        RuleFor(x => x.MinPrice).GreaterThanOrEqualTo(0).When(x => x.MinPrice is not null);
        RuleFor(x => x.MaxPrice).GreaterThanOrEqualTo(x => x.MinPrice!.Value)
            .When(x => x.MinPrice is not null && x.MaxPrice is not null)
            .WithMessage("MaxPrice must be greater than or equal to MinPrice");
        RuleFor(x => x.Guests).InclusiveBetween((byte)1, (byte)10).When(x => x.Guests is not null);
        RuleFor(x => x.SortBy).Must(s => SortFields.Contains(s.ToLowerInvariant()))
            .WithMessage($"SortBy must be one of: {string.Join(", ", SortFields)}");
        RuleFor(x => x.SortDir).Must(s => s.ToLowerInvariant() is "asc" or "desc").WithMessage("SortDir must be asc or desc");
    }
}
