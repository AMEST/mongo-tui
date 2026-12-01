namespace MongoTui.Domain.Exceptions;

public sealed class QueryResultFormatException(Exception innerException)
    : DomainException("The script completed, but its result could not be decoded as BSON.", innerException);
