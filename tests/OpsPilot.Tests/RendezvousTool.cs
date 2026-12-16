using System.Text.Json.Nodes;
using OpsPilot.Core.Tools;

namespace OpsPilot.Tests;

/// <summary>
/// A mutating tool that waits up to two seconds for a second concurrent call before it
/// runs. With a race in the caller, both calls get here and both execute.
/// </summary>
public sealed class RendezvousTool : IAgentTool
{
    private readonly TaskCompletionSource _bothArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _arrived;
    private int _executions;

    public RendezvousTool(string name) => Name = name;

    public string Name { get; }
    public string Description => "Test tool that waits for a second concurrent call.";
    public string ParametersSchemaJson => """{"type":"object"}""";
    public bool IsMutating => true;
    public int Executions => Volatile.Read(ref _executions);

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, ToolContext context, CancellationToken ct = default)
    {
        if (Interlocked.Increment(ref _arrived) == 2)
            _bothArrived.TrySetResult();
        await Task.WhenAny(_bothArrived.Task, Task.Delay(TimeSpan.FromSeconds(2), ct));
        Interlocked.Increment(ref _executions);
        return ToolResult.Ok("""{"status":"done"}""");
    }
}
