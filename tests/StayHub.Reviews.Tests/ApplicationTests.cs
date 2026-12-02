using AutoMapper;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StayHub.Reviews.Application;
using StayHub.Reviews.Application.Common.Interfaces;
using StayHub.Reviews.Application.Reviews.Commands;
using StayHub.Reviews.Application.Reviews.Queries;
using StayHub.Reviews.Domain.Exceptions;
using StayHub.Reviews.Domain.Interfaces;

namespace StayHub.Reviews.Tests;

/// <summary>Application: MediatR pipeline (behaviors) з in-memory репозиторіями — без MongoDB.</summary>
public class ApplicationTests
{
    private static (IServiceProvider Provider, InMemoryReviewRepository Repo) Build()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMetrics();                                            // IMeterFactory для ReviewMetrics (Лаб. 07)
        services.AddApplication(new ConfigurationBuilder().Build());
        var repo = new InMemoryReviewRepository();
        services.AddSingleton<IReviewRepository>(repo);
        services.AddSingleton(repo);
        services.AddScoped<IReviewQueries, InMemoryReviewQueries>();
        return (services.BuildServiceProvider(), repo);
    }

    private static CreateReviewCommand Valid(int rating = 5, long guestId = 7)
        => new(1, "Готель «Буковина»", guestId, "Олена", rating, "Чудово");

    [Fact]
    public async Task Invalid_command_is_rejected_by_ValidationBehavior_before_handler()
    {
        var (sp, repo) = Build();
        var mediator = sp.GetRequiredService<ISender>();

        var ex = await Assert.ThrowsAsync<ValidationException>(() => mediator.Send(Valid(rating: 10)));

        Assert.Contains(ex.Errors, e => e.PropertyName == "Rating");
        Assert.Equal(0, repo.AddCalls);                                   // обробник не викликався
    }

    [Fact]
    public async Task All_validation_errors_are_collected_together()
    {
        var (sp, _) = Build();
        var cmd = new CreateReviewCommand(0, "", 0, "", 0, "", Country: "Ukraine", TripType: "space");

        var ex = await Assert.ThrowsAsync<ValidationException>(() => sp.GetRequiredService<ISender>().Send(cmd));

        var fields = ex.Errors.Select(e => e.PropertyName).ToHashSet();
        Assert.Superset(new HashSet<string> { "HotelId", "HotelName", "GuestId", "AuthorName", "Rating", "Text", "Country", "TripType" }, fields);
        Assert.True(fields.Count >= 8);
    }

    [Fact]
    public async Task Create_then_duplicate_is_rejected_by_async_validator()
    {
        var (sp, repo) = Build();
        var mediator = sp.GetRequiredService<ISender>();

        var id = await mediator.Send(Valid());
        Assert.True(MongoDB.Bson.ObjectId.TryParse(id, out _));
        Assert.Equal(1, repo.AddCalls);

        var ex = await Assert.ThrowsAsync<ValidationException>(() => mediator.Send(Valid()));
        Assert.Contains(ex.Errors, e => e.ErrorMessage.Contains("already reviewed"));
        Assert.Equal(1, repo.AddCalls);
    }

    [Fact]
    public async Task Update_with_stale_version_throws_Conflict()
    {
        var (sp, _) = Build();
        var mediator = sp.GetRequiredService<ISender>();
        var id = await mediator.Send(Valid());

        var updated = await mediator.Send(new UpdateReviewCommand(id, 0, 4, "Оновлено"));
        Assert.Equal(1, updated.Version);

        await Assert.ThrowsAsync<ConflictException>(() => mediator.Send(new UpdateReviewCommand(id, 0, 3, "Ще раз")));
    }

    [Fact]
    public async Task Query_with_invalid_ObjectId_fails_validation_and_unknown_id_is_NotFound()
    {
        var (sp, _) = Build();
        var mediator = sp.GetRequiredService<ISender>();

        await Assert.ThrowsAsync<ValidationException>(() => mediator.Send(new GetReviewByIdQuery("not-an-id")));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            mediator.Send(new GetReviewByIdQuery(MongoDB.Bson.ObjectId.GenerateNewId().ToString())));
    }

    [Fact]
    public void AutoMapper_configuration_is_valid()
    {
        var (sp, _) = Build();
        sp.GetRequiredService<IMapper>().ConfigurationProvider.AssertConfigurationIsValid();
    }

    [Fact]
    public void Domain_project_has_no_references_to_other_layers()
    {
        var referenced = typeof(Domain.Entities.Review).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToList();
        Assert.DoesNotContain(referenced, n => n!.StartsWith("StayHub.Reviews.Application")
                                               || n.StartsWith("StayHub.Reviews.Infrastructure")
                                               || n.StartsWith("StayHub.Reviews.WebApi")
                                               || n.StartsWith("MongoDB.Driver"));
    }

    [Fact]
    public void Application_does_not_reference_Infrastructure_or_MongoDB_Driver()
    {
        var referenced = typeof(DependencyInjection).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToList();
        Assert.DoesNotContain(referenced, n => n!.StartsWith("StayHub.Reviews.Infrastructure") || n.StartsWith("MongoDB.Driver"));
    }
}
