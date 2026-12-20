namespace Identity.Application.Abstractions;

public sealed class RefreshSessionConcurrencyException(Exception inner)
    : Exception("The refresh session was already changed.", inner);
