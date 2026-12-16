namespace OpsPilot.Infrastructure.Llm;

public sealed class ReplayFixtureMissingException : Exception
{
    public ReplayFixtureMissingException(string message) : base(message) { }
}
