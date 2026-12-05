namespace CleanArchitecture.Domain.Entities;

public sealed record OrderLineRequest(Guid ProductId, int Quantity);