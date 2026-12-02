using Microsoft.AspNetCore.Http;
using StayHub.ServiceDefaults;

namespace StayHub.Platform.Tests;

public class CorrelationIdTests
{
    [Fact]
    public async Task Handler_copies_CorrelationId_of_current_request_to_outgoing_call()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers[CorrelationIdMiddleware.HeaderName] = "abc-123";
        var fake = new FakeService((_, _) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)));
        var handler = new CorrelationIdHandler(new HttpContextAccessor { HttpContext = context }) { InnerHandler = fake };

        await new HttpClient(handler).GetAsync("http://catalog-api/api/hotels");

        Assert.True(fake.Requests.Single().Headers.TryGetValues(CorrelationIdMiddleware.HeaderName, out var values));
        Assert.Equal("abc-123", values.Single());
    }

    [Fact]
    public async Task Handler_without_incoming_request_adds_nothing()
    {
        var fake = new FakeService((_, _) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)));
        var handler = new CorrelationIdHandler(new HttpContextAccessor()) { InnerHandler = fake };

        await new HttpClient(handler).GetAsync("http://catalog-api/api/hotels");

        Assert.False(fake.Requests.Single().Headers.Contains(CorrelationIdMiddleware.HeaderName));
    }
}
