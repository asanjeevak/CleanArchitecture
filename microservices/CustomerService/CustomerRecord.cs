namespace Microservices.CustomerService;

public sealed class CustomerRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = null!;
    public string Email { get; set; } = null!;
    public string NormalizedEmail { get; set; } = null!;
    public string Phone { get; set; } = null!;
    public bool EmailNotificationsConsented { get; set; }
    public bool SmsNotificationsConsented { get; set; }
    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
}