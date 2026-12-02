using System.Collections.Concurrent;

namespace StayHub.AuthService.Services;

public sealed record EmailMessage(string To, string Subject, string Body, string? Link, DateTime SentAt);

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string body, string? link, CancellationToken ct = default);
}

/// <summary>
/// Mock email service (розробка): лист пишеться в лог і в «поштову скриньку» в пам'яті —
/// GET /dev/emails (лише Development) показує останні листи з посиланнями підтвердження / скидання пароля.
/// У production замінюється реалізацією SMTP / SendGrid через ту саму абстракцію IEmailSender.
/// </summary>
public sealed class MockEmailSender(ILogger<MockEmailSender> logger) : IEmailSender
{
    private readonly ConcurrentQueue<EmailMessage> _outbox = new();

    public IReadOnlyCollection<EmailMessage> Outbox => _outbox.ToArray();

    public Task SendAsync(string to, string subject, string body, string? link, CancellationToken ct = default)
    {
        _outbox.Enqueue(new EmailMessage(to, subject, body, link, DateTime.UtcNow));
        while (_outbox.Count > 100) _outbox.TryDequeue(out _);
        logger.LogInformation("[MOCK EMAIL] To: {To}; Subject: {Subject}; Link: {Link}", to, subject, link);
        return Task.CompletedTask;
    }
}
