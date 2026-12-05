namespace CleanArchitecture.Domain.Exceptions;

public sealed class DomainValidationException(string message) : Exception(message);

public sealed class DomainNotFoundException(string message) : Exception(message);

public sealed class DomainConflictException(string message) : Exception(message);