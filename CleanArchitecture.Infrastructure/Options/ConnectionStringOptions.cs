namespace CleanArchitecture.Infrastructure.Options;

public sealed class ConnectionStringOptions
{
    public const string SectionName = "ConnectionStrings";
    public string DefaultConnection { get; set; } = null!;
}